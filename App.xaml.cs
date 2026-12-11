using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

// P/Invoke DLLs (user32, dwmapi, inpoutx64 ...) only from System32 and the program folder, never the
// current folder or PATH (the app runs elevated)
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(
    System.Runtime.InteropServices.DllImportSearchPath.System32 | System.Runtime.InteropServices.DllImportSearchPath.AssemblyDirectory)]

namespace FanControl;

public partial class App : Application
{
#if TEST_HOOKS
    // test builds can run beside a real instance without touching it
    private static readonly string Suffix = Environment.GetEnvironmentVariable("FANCONTROL_INSTANCE_SUFFIX") ?? "";
#else
    private const string Suffix = "";
#endif
    private static readonly string MutexName = @"Local\GeekomFanControl_SingleInstance" + Suffix;
    private static readonly string ShowEventName = @"Local\GeekomFanControl_Show" + Suffix;
    private static readonly string ExitEventName = @"Local\GeekomFanControl_Exit" + Suffix;

    private Mutex? _single;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _exitEvent;
    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // an unexpected crash must not leave the fans at a fixed (possibly low) speed
        DispatcherUnhandledException += (_, ex) =>
        {
            ex.Handled = true;
            WriteCrashLog(ex.Exception);
            _window?.RestoreAutoForCrash();
            try
            {
                MessageBox.Show(Loc.F("予期しないエラーが発生したため終了します。ファンは EC 自動制御に戻しました。\n\n詳細: {0}", CrashLogPath),
                                "FAN Control", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch { }
            _window?.Cleanup();
            Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            // another thread: the process is going down, so only restore the fans and log
            WriteCrashLog(ex.ExceptionObject as Exception);
            _window?.RestoreAutoForCrash();
        };

        // "FanControl.exe --exit": ask a running instance to exit normally (fans back to EC auto),
        // wait for it, then quit. Used by the installer before updating / uninstalling.
        if (e.Args.Contains("--exit", StringComparer.OrdinalIgnoreCase))
        {
            SignalRunningInstanceToExit();
            Shutdown(0);
            return;
        }

        bool skipCheck = false;
#if TEST_HOOKS
        // FANCONTROL_TEST_SECURITY=<dir>: exercise SafeFile / InstallLocation / AutoStart, write report.txt there, exit
        if (Environment.GetEnvironmentVariable("FANCONTROL_TEST_SECURITY") is { Length: > 0 } secDir)
        {
            var log = new System.Text.StringBuilder();
            void Try(string name, Action a) { try { a(); log.AppendLine($"{name}: ok"); } catch (Exception ex) { log.AppendLine($"{name}: refused ({ex.Message})"); } }
            Try("write plain", () => SafeFile.WriteAllText(secDir, System.IO.Path.Combine(secDir, "plain", "a.txt"), "x"));
            Try("write through junction", () => SafeFile.WriteAllText(secDir, System.IO.Path.Combine(secDir, "junction", "b.txt"), "x"));
            Try("write hard link", () => SafeFile.WriteAllText(secDir, System.IO.Path.Combine(secDir, "plain", "hardlink.txt"), "x"));
            Try("delete through junction", () => SafeFile.DeleteFile(secDir, System.IO.Path.Combine(secDir, "junction", "victim.txt")));
            Try("delete plain", () => SafeFile.DeleteFile(secDir, System.IO.Path.Combine(secDir, "plain", "a.txt")));
            Try("outside base", () => SafeFile.WriteAllText(secDir, System.IO.Path.Combine(secDir, "..", "outside.txt"), "x"));
            log.AppendLine("install location problem: " + (InstallLocation.Problem() ?? "(none)"));
            foreach (var d in (Environment.GetEnvironmentVariable("FANCONTROL_TEST_DIRS") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries))
                log.AppendLine($"  {d}: " + (InstallLocation.Problem(d) ?? "(protected)"));
            log.AppendLine("autostart set: " + (AutoStart.Set(true) ?? "ok"));
            log.AppendLine("autostart enabled: " + AutoStart.IsEnabled() + " command: " + AutoStart.CommandForTest());
            log.AppendLine("autostart remove: " + (AutoStart.Set(false) ?? "ok"));
            log.AppendLine("autostart enabled after remove: " + AutoStart.IsEnabled());
            System.IO.File.WriteAllText(System.IO.Path.Combine(secDir, "..", "report.txt"), log.ToString());
            Shutdown(0);
            return;
        }
        skipCheck = Environment.GetEnvironmentVariable("FANCONTROL_NO_SINGLE_INSTANCE") == "1";
#endif
        if (!skipCheck && !AcquireSingleInstance())
        {
            // already running: ask that instance to show itself
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            Shutdown();
            return;
        }

        // fallback accent; MainWindow overrides it with an animatable brush in its own resources
        Resources["ModeBrush"] = new SolidColorBrush(Color.FromRgb(0xC9, 0xC3, 0xB6));
        var saved = AppSettings.Load();
        Loc.Set(saved.Language);
        Theme.SetTransparency(saved.Transparency);
        Theme.Apply(saved.Theme);

        bool startHidden = e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
        _window = new MainWindow();
        MainWindow = _window;
        _window.Start(startHidden);
#if TEST_HOOKS
        // test-only hooks (build with -p:TestHooks=true); not compiled into release builds
        if (Environment.GetEnvironmentVariable("FANCONTROL_DEMO_MENU") == "1")
            Dispatcher.InvokeAsync(() => _window.ShowTrayMenuForTest(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        if (Environment.GetEnvironmentVariable("FANCONTROL_DEMO_TELEMETRY") == "1")
            _window.StartDemoTelemetryForTest();
        if (Environment.GetEnvironmentVariable("FANCONTROL_DEMO_COMPACT_MENU") == "1")
            Dispatcher.InvokeAsync(async () => { await Task.Delay(2500); _window.ShowCompactMenuForTest(); });
        switch (Environment.GetEnvironmentVariable("FANCONTROL_TEST_CRASH"))
        {
            // BeginInvoke (not InvokeAsync, which keeps the exception in its Task) so it reaches DispatcherUnhandledException
            case "ui": Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => throw new InvalidOperationException("test crash (UI thread)"))); break;
            case "thread": new Thread(() => { Thread.Sleep(1500); throw new InvalidOperationException("test crash (worker thread)"); }).Start(); break;
        }
#endif

        if (_showEvent != null && _exitEvent != null)
        {
            var t = new Thread(() =>
            {
                var handles = new WaitHandle[] { _showEvent, _exitEvent };
                while (true)
                {
                    if (WaitHandle.WaitAny(handles) == 0)
                        Dispatcher.InvokeAsync(() => _window?.ShowWidget());
                    else
                    {
                        Dispatcher.InvokeAsync(() => _window?.ExitFromSignal());
                        return;
                    }
                }
            }) { IsBackground = true, Name = "InstanceSignals" };
            t.Start();
        }

        SessionEnding += (_, _) => _window?.Cleanup();
    }

    public static string CrashLogPath =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GeekomFanControl", "crash.log");

    /// <summary>Appends the exception to crash.log (kept under ~256 KB) for bug reports.</summary>
    private static void WriteCrashLog(Exception? ex)
    {
        try
        {
            // SafeFile: the elevated app must not follow a link planted in %APPDATA% (see SafeFile)
            using var fs = SafeFile.OpenWrite(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), CrashLogPath, truncate: false);
            if (fs.Length > 256 * 1024) fs.SetLength(0);
            using var w = new System.IO.StreamWriter(fs, new System.Text.UTF8Encoding(false));
            w.Write($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss}  FanControl {AppVersion}  {Environment.OSVersion}\r\n{ex}\r\n\r\n");
        }
        catch { }
    }

    /// <summary>Product version from the csproj &lt;Version&gt; (e.g. "2.0.0").</summary>
    public static string AppVersion { get; } =
        typeof(App).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";

    private bool AcquireSingleInstance()
    {
        try
        {
            _single = new Mutex(true, MutexName, out bool created);
            if (!created) return false;
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false; // an elevated instance owns it
        }
    }

    /// <summary>Signals the running instance (if any) to exit and waits up to 15 s for it to go.</summary>
    private static void SignalRunningInstanceToExit()
    {
        try { using var ev = EventWaitHandle.OpenExisting(ExitEventName); ev.Set(); }
        catch { return; }   // nothing running (or not reachable)

        // wait for exactly that instance: its single-instance mutex is released when it exits
        try
        {
            using var m = Mutex.OpenExisting(MutexName);
            try { if (m.WaitOne(TimeSpan.FromSeconds(15))) m.ReleaseMutex(); }
            catch (AbandonedMutexException) { m.ReleaseMutex(); }
            return;
        }
        catch (WaitHandleCannotBeOpenedException) { return; }   // already gone
        catch (UnauthorizedAccessException) { /* not allowed to wait on it: fall back to polling */ }
        catch (ApplicationException) { return; }

        var self = Environment.ProcessId;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var others = Process.GetProcessesByName("FanControl").Where(p => p.Id != self).ToList();
            bool any = others.Count > 0;
            foreach (var p in others) p.Dispose();
            if (!any) return;
            Thread.Sleep(200);
        }
    }

    public void RestartElevated()
    {
        // offered only while running without admin rights, so this instance holds no EC access to hand back
        _window?.SaveSettingsNow();   // the new instance reads them right away
        ReleaseSingleInstance();      // ... and must be able to take the single-instance lock
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
        }
        catch (Win32Exception)
        {
            // UAC cancelled (an accidental click on the "!" / status line): keep running as before
            try { _single = new Mutex(true, MutexName, out _); } catch { }
            return;
        }
        _window?.Cleanup();
        Shutdown();
    }

    private void ReleaseSingleInstance()
    {
        try { _single?.ReleaseMutex(); } catch { }
        _single?.Dispose();
        _single = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _window?.Cleanup();
        ReleaseSingleInstance();
        base.OnExit(e);
    }
}
