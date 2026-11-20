param([Parameter(Mandatory)][string]$Version)
# Prints the CHANGELOG.md section for the given version (without its heading).
$lines = Get-Content (Join-Path $PSScriptRoot '..' 'CHANGELOG.md')
$out = @(); $in = $false
foreach ($l in $lines) {
    if ($l -match '^## \[(.+?)\]') {
        if ($in) { break }
        $in = ($Matches[1] -eq $Version)
        continue
    }
    if ($in) { $out += $l }
}
($out -join "`n").Trim()
