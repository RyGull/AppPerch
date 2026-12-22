using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AppPerch.Services;

public enum UpdateState { Idle, Checking, UpToDate, Available, Downloading, Installing, Failed }

/// <summary>How this copy of AppPerch was installed, which decides the release file that updates it.</summary>
public enum InstallKind { Installer, Portable, FrameworkDependent }

public sealed record UpdateRelease(Version Version, string Tag, string PageUrl, string Notes, IReadOnlyDictionary<string, (Uri Url, long Size)> Assets);

/// <summary>
/// Checks the GitHub releases of AppPerch and installs a newer one. Every release carries SHA256SUMS.txt and
/// SHA256SUMS.txt.sig, an ECDSA P-256 signature made in CI with the UPDATE_SIGNING_KEY secret. A download is
/// used only if the signature verifies against the public key embedded in AppPerch and the file's SHA-256
/// matches the signed list. Installed copies run the release's Setup.exe with /S /UPDATE (per-user, no admin
/// rights; it waits for AppPerch to exit, replaces the exe and starts it again). Portable copies swap the exe
/// in place: Windows allows renaming a running exe, so the old one becomes AppPerch.exe.old and is deleted on
/// the next start. Network and file work runs off the UI thread; <see cref="Changed"/> fires on the UI thread.
/// </summary>
public sealed class UpdateService
{
    public const string UpdatedArg = "--updated";
    public const string WaitPidArg = "--wait-pid";

    private const string LatestReleaseApi = "https://api.github.com/repos/RyGull/AppPerch/releases/latest";
    private const string AssetUrlPrefix = "https://github.com/RyGull/AppPerch/releases/download/";
    private const string SumsName = "SHA256SUMS.txt";
    private const string SignatureName = "SHA256SUMS.txt.sig";
    private const long MaxAssetBytes = 400L * 1024 * 1024;

    private static readonly HttpClient Http = CreateClient();

    private readonly System.Windows.Threading.Dispatcher _dispatcher;
    private int _busy;

    public UpdateService(System.Windows.Threading.Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public UpdateState State { get; private set; } = UpdateState.Idle;
    public UpdateRelease? Latest { get; private set; }
    public string? Error { get; private set; }
    public DateTime? LastChecked { get; private set; }
    /// <summary>Download progress, 0..1, while <see cref="State"/> is Downloading.</summary>
    public double Progress { get; private set; }

    /// <summary>Raised on the UI thread whenever the state changes.</summary>
    public event Action? Changed;

    public static Version CurrentVersion => Version.TryParse(App.VersionString, out var v) ? v : new Version(0, 0, 0);

    public bool IsBusy => Volatile.Read(ref _busy) != 0;

    // ---------------------------------------------------------------- install kind

    public static InstallKind Kind { get; } = DetectKind();

    /// <summary>
    /// Installed = the exe sits in the folder the installer recorded (HKCU uninstall key) next to Uninstall.exe.
    /// Otherwise it's a portable copy: self-contained (the portable exe) or framework-dependent (the zip),
    /// which the build records in the SelfContained assembly metadata.
    /// </summary>
    private static InstallKind DetectKind()
    {
        try
        {
            string? dir = Path.GetDirectoryName(Environment.ProcessPath);
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\AppPerch");
            if (dir != null && key?.GetValue("InstallLocation") is string loc
                && string.Equals(Path.GetFullPath(loc).TrimEnd('\\'), Path.GetFullPath(dir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(dir, "Uninstall.exe")))
                return InstallKind.Installer;
        }
        catch (Exception ex)
        {
            Log.Write("Couldn't read the install location: " + ex.Message);
        }

        bool selfContained = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .Any(a => a.Key == "SelfContained" && string.Equals(a.Value, "true", StringComparison.OrdinalIgnoreCase));
        return selfContained ? InstallKind.Portable : InstallKind.FrameworkDependent;
    }

    private static string AssetName(string tag) => Kind switch
    {
        InstallKind.Installer => $"AppPerch-{tag}-Setup.exe",
        InstallKind.Portable => $"AppPerch-{tag}-win-x64-portable.exe",
        _ => $"AppPerch-{tag}-win-x64-framework-dependent.zip",
    };

    // ---------------------------------------------------------------- check

    /// <summary>Looks for a newer release. Returns it, or null when up to date or the check failed (see <see cref="Error"/>).</summary>
    public async Task<UpdateRelease?> CheckAsync()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return null;
        try
        {
            Set(UpdateState.Checking);
            var release = await Task.Run(FetchLatestAsync);
            LastChecked = DateTime.Now;
            if (release != null && release.Version > CurrentVersion)
            {
                Latest = release;
                Log.Write($"Update available: {release.Tag}");
                Set(UpdateState.Available);
                return release;
            }
            Latest = null;
            Set(UpdateState.UpToDate);
            return null;
        }
        catch (Exception ex)
        {
            Log.Write("Update check failed: " + ex.Message);
            Set(UpdateState.Failed, "Couldn't check for updates: " + ex.Message);
            return null;
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    private static async Task<UpdateRelease?> FetchLatestAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var resp = await Http.SendAsync(req, cts.Token);
        if ((int)resp.StatusCode is 403 or 429)
            throw new InvalidOperationException("GitHub's rate limit was reached. Try again in an hour.");
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;

        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version) || version.Build < 0) return null;

        var assets = new Dictionary<string, (Uri, long)>(StringComparer.Ordinal);
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            string? name = a.GetProperty("name").GetString();
            string? url = a.GetProperty("browser_download_url").GetString();
            long size = a.GetProperty("size").GetInt64();
            if (name == null || url == null || !url.StartsWith(AssetUrlPrefix + tag + "/", StringComparison.Ordinal)) continue;
            assets[name] = (new Uri(url), size);
        }

        string page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
        if (!page.StartsWith("https://github.com/RyGull/AppPerch/", StringComparison.Ordinal)) page = Models.DockSettings.ProjectUrl + "/releases";
        string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        return new UpdateRelease(version, tag, page, notes, assets);
    }

    // ---------------------------------------------------------------- install

    /// <summary>
    /// Downloads and verifies <see cref="Latest"/>, starts the update and exits AppPerch. On failure AppPerch
    /// keeps running and <see cref="Error"/> says why.
    /// </summary>
    public async Task InstallAsync()
    {
        var release = Latest;
        if (release == null || Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;
        try
        {
            Progress = 0;
            Set(UpdateState.Downloading);
            var start = await Task.Run(() => DownloadAndStageAsync(release));
            Set(UpdateState.Installing);
            Log.Write($"Installing update {release.Tag} ({Kind}).");
            start();
            App.Instance.Exit();
        }
        catch (Exception ex)
        {
            Log.Write($"Update to {release.Tag} failed: {ex}");
            Set(UpdateState.Failed, $"Update to {release.Version} failed: {ex.Message}");
            Volatile.Write(ref _busy, 0);
        }
    }

    /// <summary>Downloads and verifies the update off the UI thread. Returns the step that launches it.</summary>
    private async Task<Action> DownloadAndStageAsync(UpdateRelease release)
    {
        string assetName = AssetName(release.Tag);
        if (!release.Assets.TryGetValue(assetName, out var asset))
            throw new InvalidOperationException($"the release has no {assetName}.");
        if (!release.Assets.TryGetValue(SumsName, out var sumsAsset) || !release.Assets.TryGetValue(SignatureName, out var sigAsset))
            throw new InvalidOperationException("the release has no signed checksum list, so it can't be verified. Download it from the release page instead.");
        if (asset.Size <= 0 || asset.Size > MaxAssetBytes)
            throw new InvalidOperationException($"{assetName} has an unexpected size ({asset.Size} bytes).");

        byte[] sums = await GetSmallAsync(sumsAsset.Url, 64 * 1024);
        byte[] sig = await GetSmallAsync(sigAsset.Url, 1024);
        if (!VerifySignature(sums, sig))
            throw new CryptographicException("the checksum list's signature doesn't match AppPerch's update key.");
        byte[] expected = FindHash(sums, assetName)
            ?? throw new InvalidOperationException($"the signed checksum list has no entry for {assetName}.");

        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("AppPerch's own path is unknown.");
        return Kind switch
        {
            InstallKind.Installer => await StageInstallerAsync(asset.Url, asset.Size, expected, assetName),
            InstallKind.Portable => await StagePortableAsync(asset.Url, asset.Size, expected, exe),
            _ => await StageZipAsync(asset.Url, asset.Size, expected, exe),
        };
    }

    private static string UpdatesDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppPerch", "Updates");

    private static void ResetUpdatesDirectory()
    {
        try { if (Directory.Exists(UpdatesDirectory)) Directory.Delete(UpdatesDirectory, true); }
        catch (Exception ex) { Log.Write("Couldn't clear old update downloads: " + ex.Message); }
        Directory.CreateDirectory(UpdatesDirectory);
    }

    /// <summary>
    /// Installed copy: Setup.exe /S /UPDATE. The file stays open with read-only sharing from the hash check until
    /// the installer has started, so nothing can change it in between.
    /// </summary>
    private async Task<Action> StageInstallerAsync(Uri url, long size, byte[] expected, string name)
    {
        ResetUpdatesDirectory();
        string path = Path.Combine(UpdatesDirectory, name);
        await DownloadAsync(url, size, path);
        var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            VerifyHash(locked, expected, name);
        }
        catch
        {
            locked.Dispose();
            throw;
        }
        return () =>
        {
            using (locked)
            {
                var psi = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = UpdatesDirectory };
                psi.ArgumentList.Add("/S");
                psi.ArgumentList.Add("/UPDATE");
                using var p = Process.Start(psi) ?? throw new InvalidOperationException("the installer didn't start.");
            }
        };
    }

    /// <summary>Portable exe: download next to AppPerch.exe as .new, verify, then swap and restart.</summary>
    private async Task<Action> StagePortableAsync(Uri url, long size, byte[] expected, string exe)
    {
        string staged = exe + ".new";
        await DownloadAsync(url, size, staged);
        using (var fs = new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.Read)) VerifyHash(fs, expected, Path.GetFileName(url.LocalPath));
        return () => SwapAndRestart(exe, staged);
    }

    /// <summary>Framework-dependent zip: verify the zip, extract its AppPerch.exe next to ours as .new, swap and restart.</summary>
    private async Task<Action> StageZipAsync(Uri url, long size, byte[] expected, string exe)
    {
        ResetUpdatesDirectory();
        string zipPath = Path.Combine(UpdatesDirectory, Path.GetFileName(url.LocalPath));
        await DownloadAsync(url, size, zipPath);
        string staged = exe + ".new";
        using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            VerifyHash(fs, expected, Path.GetFileName(zipPath));
            fs.Position = 0;
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, "AppPerch.exe", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("the zip has no AppPerch.exe.");
            if (entry.Length <= 0 || entry.Length > MaxAssetBytes) throw new InvalidOperationException("the zip's AppPerch.exe has an unexpected size.");
            entry.ExtractToFile(staged, true);
        }
        try { File.Delete(zipPath); } catch { }
        return () => SwapAndRestart(exe, staged);
    }

    private static void SwapAndRestart(string exe, string staged)
    {
        string old = exe + ".old";
        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);
        try
        {
            File.Move(staged, exe);
        }
        catch
        {
            File.Move(old, exe);
            throw;
        }
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        psi.ArgumentList.Add(WaitPidArg);
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        psi.ArgumentList.Add(UpdatedArg);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("the new AppPerch didn't start.");
    }

    /// <summary>Deletes the exe a portable update left behind (it was still running when it was replaced).</summary>
    public static void CleanUpAfterUpdate()
    {
        string? exe = Environment.ProcessPath;
        if (exe == null) return;
        foreach (var leftover in new[] { exe + ".old", exe + ".new" })
        {
            try { if (File.Exists(leftover)) File.Delete(leftover); }
            catch (Exception ex) { Log.Write($"Couldn't delete {leftover}: {ex.Message}"); }
        }
        if (Kind == InstallKind.Installer)
        {
            try { if (Directory.Exists(UpdatesDirectory)) Directory.Delete(UpdatesDirectory, true); }
            catch (Exception ex) { Log.Write("Couldn't clear update downloads: " + ex.Message); }
        }
    }

    // ---------------------------------------------------------------- download & verification

    private async Task DownloadAsync(Uri url, long size, string path)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength is long len && len != size)
            throw new InvalidOperationException($"the download is {len} bytes; the release lists {size}.");

        await using var src = await resp.Content.ReadAsStreamAsync();
        await using (var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[81920];
            long total = 0;
            int n;
            double lastReported = 0;
            while ((n = await src.ReadAsync(buffer)) > 0)
            {
                total += n;
                if (total > size) throw new InvalidOperationException("the download is larger than the release lists.");
                await dst.WriteAsync(buffer.AsMemory(0, n));
                double progress = (double)total / size;
                if (progress - lastReported >= 0.02)
                {
                    lastReported = progress;
                    Progress = progress;
                    Raise();
                }
            }
            if (total != size) throw new InvalidOperationException($"the download stopped at {total} of {size} bytes.");
        }
        Progress = 1;
        Raise();
    }

    private static async Task<byte[]> GetSmallAsync(Uri url, int maxBytes)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        await using var s = await resp.Content.ReadAsStreamAsync();
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await s.ReadAsync(buffer)) > 0)
        {
            if (ms.Length + n > maxBytes) throw new InvalidOperationException($"{Path.GetFileName(url.LocalPath)} is too large.");
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    private static void VerifyHash(Stream s, byte[] expected, string name)
    {
        byte[] actual = SHA256.HashData(s);
        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
            throw new CryptographicException($"{name} doesn't match its signed checksum.");
    }

    /// <summary>Verifies the DER-encoded ECDSA P-256 / SHA-256 signature (openssl dgst -sha256 -sign) of SHA256SUMS.txt.</summary>
    internal static bool VerifySignature(byte[] data, byte[] signature)
    {
        using var res = typeof(UpdateService).Assembly.GetManifestResourceStream("update-signing-key.pem")
            ?? throw new InvalidOperationException("AppPerch's update key is missing from this build.");
        using var reader = new StreamReader(res, Encoding.ASCII);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(reader.ReadToEnd());
        if (ecdsa.KeySize != 256) return false;
        return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    /// <summary>The SHA-256 listed for a file in sha256sum format ("hash  name" per line), or null.</summary>
    internal static byte[]? FindHash(byte[] sums, string fileName)
    {
        foreach (var raw in Encoding.UTF8.GetString(sums).Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            int sep = line.IndexOf("  ", StringComparison.Ordinal);
            if (sep != 64) continue;
            string name = line[(sep + 2)..].TrimStart('*');
            if (!string.Equals(name, fileName, StringComparison.Ordinal)) continue;
            try { return Convert.FromHexString(line[..64]); }
            catch (FormatException) { return null; }
        }
        return null;
    }

    // ---------------------------------------------------------------- plumbing

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            // Sizes are checked against the release's byte counts, so take the files exactly as served.
            AutomaticDecompression = System.Net.DecompressionMethods.None,
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AppPerch", App.VersionString));
        return c;
    }

    private void Set(UpdateState state, string? error = null)
    {
        State = state;
        Error = error;
        Raise();
    }

    private void Raise() => _dispatcher.BeginInvoke(() => Changed?.Invoke());
}
