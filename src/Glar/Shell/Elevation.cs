using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Text;

namespace Glar;

/// <summary>
/// Running Glar as administrator. Windows keeps a normal program from restoring or
/// focusing windows that run as administrator, so people who work in elevated windows
/// can have Glar start elevated at sign-in. That goes through Task Scheduler: a task
/// set to run with highest privileges starts without a UAC prompt each time.
/// </summary>
internal static class Elevation
{
    private const string TaskName = "Glar";

    private static bool? _self;
    public static bool IsSelfElevated => _self ??= Native.IsElevated((uint)Environment.ProcessId);

    /// <summary>Starts an elevated copy of Glar (one UAC prompt). False if it was declined.</summary>
    public static bool RelaunchElevated()
    {
        if (Environment.ProcessPath is not { } exe) return false;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
            psi.ArgumentList.Add("--wait-for");
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return false; // the UAC prompt was cancelled
        }
        catch (Exception ex)
        {
            Log.Write($"Could not start elevated: {ex.Message}");
            return false;
        }
    }

    /// <summary>Creates (or replaces) the sign-in task. Needs an elevated process.</summary>
    public static bool CreateTask()
    {
        if (Environment.ProcessPath is not { } exe) return false;
        // The account's SID: names of Microsoft and work accounts don't always resolve.
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        string user = identity.User?.Value ?? $"{Environment.UserDomainName}\\{Environment.UserName}";
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Starts Glar at sign-in.</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exe)}</Command></Exec></Actions>
            </Task>
            """;
        string file = Path.Combine(Path.GetTempPath(), "glar-task.xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            return Schtasks($"/Create /F /TN \"{TaskName}\" /XML \"{file}\"");
        }
        catch (Exception ex)
        {
            Log.Write($"Sign-in task: {ex.Message}");
            return false;
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    /// <summary>
    /// Starts Glar through its sign-in task, which gives it administrator rights without a
    /// prompt. Only if the task starts this very program.
    /// </summary>
    public static bool StartTask()
    {
        if (Environment.ProcessPath is not { } exe) return false;
        return Schtasks($"/Query /TN \"{TaskName}\" /XML", log: false, mustContain: SecurityElement.Escape(exe))
            && Schtasks($"/Run /TN \"{TaskName}\"");
    }

    /// <summary>
    /// "Run as administrator" is on, but this copy was started the ordinary way (a double
    /// click): hand over to an elevated one. True if this one should exit.
    /// </summary>
    public static bool HandOver()
    {
        if (IsSelfElevated || !AppSettings.Load().RunAsAdmin) return false;
        if (StartTask() || RelaunchElevated()) return true;
        Log.Write("Administrator rights were declined: running without them");
        return false;
    }

    public static bool TaskExists() => Schtasks($"/Query /TN \"{TaskName}\"", log: false);

    public static void DeleteTask()
    {
        if (TaskExists()) Schtasks($"/Delete /F /TN \"{TaskName}\"");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ChangeWindowMessageFilterEx(nint hwnd, uint msg, uint action, nint info);

    /// <summary>
    /// Lets ordinary programs send this message to one of our windows while Glar is elevated.
    /// Windows blocks that otherwise, and tray icons, for one, arrive that way.
    /// </summary>
    public static void Accept(nint hwnd, params uint[] messages)
    {
        foreach (var m in messages) ChangeWindowMessageFilterEx(hwnd, m, 1 /* MSGFLT_ALLOW */, 0);
    }

    private static bool Schtasks(string args, bool log = true, string? mustContain = null)
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var errors = p.StandardError.ReadToEndAsync();
            string output = p.StandardOutput.ReadToEnd(), err = errors.Result;
            p.WaitForExit(10000);
            if (p.ExitCode != 0 && log) Log.Write($"schtasks {args.Split(' ')[0]} failed: {err.Trim()}");
            return p.ExitCode == 0 && (mustContain is null || output.Contains(mustContain, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            if (log) Log.Write($"schtasks: {ex.Message}");
            return false;
        }
    }
}
