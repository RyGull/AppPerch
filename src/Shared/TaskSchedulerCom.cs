using System;
using System.IO;
using System.Runtime.InteropServices;

namespace AppPerch.Sensors;

/// <summary>
/// Task Scheduler 2.0 through its COM API (Schedule.Service). Registering a task this way takes the XML
/// as a string, so there's no temporary file another process could swap before it's read, and no
/// schtasks.exe looked up by name.
/// </summary>
public static class TaskSchedulerCom
{
    private const int TASK_CREATE_OR_UPDATE = 6;
    private const int TASK_LOGON_SERVICE_ACCOUNT = 5;

    private static dynamic Connect()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Task Scheduler isn't available.");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return service;
    }

    private static dynamic? GetTask(string name)
    {
        try
        {
            return Connect().GetFolder("\\").GetTask(name);
        }
        // A missing task comes back as HRESULT 0x80070002, which .NET turns into FileNotFoundException
        // (a missing folder: 0x80070003, DirectoryNotFoundException), not COMException.
        catch (Exception ex) when (ex is COMException or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            return null; // not found, or not readable by this user
        }
    }

    public static bool Exists(string name) => GetTask(name) != null;

    /// <summary>True if the task exists and is running now.</summary>
    public static bool IsRunning(string name)
    {
        dynamic? t = GetTask(name);
        if (t == null) return false;
        return (int)t!.State == 4; // TASK_STATE_RUNNING
    }

    /// <summary>Registers (or replaces) a task that runs as SYSTEM. Needs administrator rights.</summary>
    public static void RegisterAsSystem(string name, string xml, string sddl)
    {
        dynamic folder = Connect().GetFolder("\\");
        folder.RegisterTask(name, xml, TASK_CREATE_OR_UPDATE, "SYSTEM", null, TASK_LOGON_SERVICE_ACCOUNT, sddl);
    }

    /// <summary>Starts the task. Works without admin rights when the task's security descriptor allows it.</summary>
    public static bool Run(string name)
    {
        try
        {
            var t = GetTask(name);
            if (t == null) return false;
            t.Run(null);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static void Stop(string name)
    {
        try { GetTask(name)?.Stop(0); } catch (Exception) { }
    }

    /// <summary>Deletes the task if it exists. Needs administrator rights for tasks an administrator registered.</summary>
    public static bool Delete(string name)
    {
        try
        {
            if (GetTask(name) == null) return true;
            Connect().GetFolder("\\").DeleteTask(name, 0);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
