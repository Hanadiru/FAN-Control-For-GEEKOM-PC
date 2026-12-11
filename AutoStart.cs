using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;

namespace FanControl;

/// <summary>
/// Start at logon via Task Scheduler with highest privileges (no UAC prompt each time).
/// A plain Run-key entry would not work because the app needs administrator rights.
///
/// The task is registered through the Task Scheduler COM API with the XML passed in memory. (It used
/// to be written to %TEMP% and handed to schtasks.exe: another program could swap that file in the
/// short gap and get its own command registered to run with administrator rights.)
/// </summary>
internal static class AutoStart
{
#if TEST_HOOKS
    private static readonly string TaskName = "GeekomFanControl" + (Environment.GetEnvironmentVariable("FANCONTROL_INSTANCE_SUFFIX") ?? "");
    // test builds run without elevation: register at the normal level
    private static string RunLevel => TaskName == "GeekomFanControl" ? "HighestAvailable" : "LeastPrivilege";
#else
    private const string TaskName = "GeekomFanControl";
    private const string RunLevel = "HighestAvailable";
#endif
    private const int TaskCreateOrUpdate = 6, TaskLogonInteractiveToken = 3;
    private const int ErrorFileNotFound = unchecked((int)0x80070002);

    private static dynamic RootFolder()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Task Scheduler is not available");
        dynamic svc = Activator.CreateInstance(type)!;
        svc.Connect();
        return svc.GetFolder("\\");
    }

    public static bool IsEnabled()
    {
        try { return RootFolder().GetTask(TaskName) != null; }
        catch { return false; }
    }

    /// <returns>null on success, otherwise an error message.</returns>
    public static string? Set(bool enable)
    {
        try
        {
            var folder = RootFolder();
            if (!enable)
            {
                try { folder.DeleteTask(TaskName, 0); }
                catch (COMException ex) when (ex.HResult == ErrorFileNotFound) { }
                return null;
            }

            string user = WindowsIdentity.GetCurrent().Name;
            string exe = Environment.ProcessPath!;
            string xml = $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo><Description>GEEKOM FAN Control (resident)</Description></RegistrationInfo>
                  <Triggers>
                    <LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId><Delay>PT5S</Delay></LogonTrigger>
                  </Triggers>
                  <Principals>
                    <Principal id="Author">
                      <UserId>{SecurityElement.Escape(user)}</UserId>
                      <LogonType>InteractiveToken</LogonType>
                      <RunLevel>{RunLevel}</RunLevel>
                    </Principal>
                  </Principals>
                  <Settings>
                    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                    <StartWhenAvailable>true</StartWhenAvailable>
                    <Priority>5</Priority>
                  </Settings>
                  <Actions Context="Author">
                    <Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>--tray</Arguments></Exec>
                  </Actions>
                </Task>
                """;
            folder.RegisterTask(TaskName, xml, TaskCreateOrUpdate, null, null, TaskLogonInteractiveToken, null);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

#if TEST_HOOKS
    /// <summary>Test hook: command path of the registered task.</summary>
    public static string? CommandForTest()
    {
        try { return (string)RootFolder().GetTask(TaskName).Definition.Actions.Item(1).Path; }
        catch { return null; }
    }
#endif
}
