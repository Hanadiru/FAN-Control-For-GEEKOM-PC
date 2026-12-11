using System.ComponentModel;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FanControl;

public partial class MainWindow : Window
{
    // Color = on the dark glass (also the tray icon tint); Light = deeper tone that reads on the light glass
    private static readonly (Profile Profile, string Name, Color Color, Color Light)[] Modes =
    {
        (Profile.Auto,        "Auto",        Color.FromRgb(0xC9, 0xC3, 0xB6), Color.FromRgb(0x8C, 0x85, 0x78)),
        (Profile.Silent,      "Silent",      Color.FromRgb(0x84, 0xC1, 0xA9), Color.FromRgb(0x3E, 0x94, 0x75)),
        (Profile.Performance, "Performance", Color.FromRgb(0xE5, 0x7F, 0x58), Color.FromRgb(0xD4, 0x64, 0x3B)),
        (Profile.Custom,      "Custom",      Color.FromRgb(0xDC, 0xB6, 0x6E), Color.FromRgb(0xB9, 0x8A, 0x2C)),
    };

    private static Color ModeColor(Profile p) => Theme.IsLight ? Modes[(int)p].Light : Modes[(int)p].Color;

    private readonly AppSettings _settings = AppSettings.Load();
    // Resource dictionaries freeze brushes, so the accent is tweened by swapping in new brushes.
    private readonly DispatcherTimer _colorTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private Color _modeColor, _fromColor, _toColor;
    private DateTime _tweenStart;
    private readonly FanGauge[] _gauges = { new("FAN 1"), new("FAN 2") };
    private readonly CurveEditor _curve = new();
    private readonly RadioButton[] _modeButtons;
    private readonly Tray _tray;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private EmbeddedController? _ec;
    private FanService? _svc;
    private Telemetry? _last;
    private bool _loading, _cleanedUp, _rendering;

    // custom tab
    private readonly RadioButton[][] _fanModeChips = new RadioButton[2][];
    private readonly Slider[] _fanSliders = new Slider[2];
    private readonly TextBlock[] _fanSliderValues = new TextBlock[2];
    // sensors tab (index 0 = hottest, 1.. = EcRegisters.Temperatures)
    private readonly RadioButton[] _sensorChips = new RadioButton[EcRegisters.Temperatures.Length + 1];
    private readonly TextBlock[] _sensorValues = new TextBlock[EcRegisters.Temperatures.Length + 1];
    // settings tab
    private Stepper _portStepper = null!, _hystStepper = null!, _emergencyStepper = null!, _releaseStepper = null!;
    private CheckBox _topmostSwitch = null!, _autoStartSwitch = null!;
    private Stepper _styleStepper = null!;
    // compact widget (Settings → ウィジェット → コンパクト); this window then serves as its settings window
    private CompactWidget? _compact;
    private bool CompactMode => _settings.Widget == WidgetStyle.Compact;
    private bool CompactVisible => _compact?.IsVisible == true;
    private string? _statusText;
    private bool _statusElevate;

    public MainWindow()
    {
        InitializeComponent();
        SetModeColor(ModeColor(Profile.Auto));
        _colorTimer.Tick += (_, _) =>
        {
            double t = Math.Clamp((DateTime.UtcNow - _tweenStart).TotalMilliseconds / 380, 0, 1);
            double k = 1 - Math.Pow(1 - t, 3);
            byte L(byte a, byte b) => (byte)Math.Round(a + (b - a) * k);
            SetModeColor(Color.FromRgb(L(_fromColor.R, _toColor.R), L(_fromColor.G, _toColor.G), L(_fromColor.B, _toColor.B)));
            if (t >= 1) _colorTimer.Stop();
        };
        _modeButtons = new[] { ModeAuto, ModeSilent, ModePerformance, ModeCustom };

        Gauge1Host.Content = _gauges[0];
        Gauge2Host.Content = _gauges[1];
        CurveHost.Content = _curve;

        BuildCustomTab();
        BuildSensorsTab();
        BuildSettingsTab();

        _tray = new Tray(Modes.Select(m => (m.Profile, m.Name, m.Color)));
        _tray.ToggleRequested += ToggleWidget;
        _tray.MenuRequested += ShowTrayMenu;

        LoadSettingsIntoUi();
        WireEvents();
        Loc.Translate(this);   // static XAML texts into the saved language

        SourceInitialized += (_, _) =>
        {
            if (!Glass.Apply(this)) Tint.SetResourceReference(Border.BackgroundProperty, "TintSolid");
        };
    }

    // ================================================================= lifecycle

    public void Start(bool startHidden)
    {
        if (!startHidden) ShowWidget();
        else new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();

        if (IsAdmin()) Connect();
        else
        {
            ShowStatus(Loc.T("管理者権限が必要です。"), elevate: true);
            if (startHidden) ShowWidget();
        }
        if (!IsVisible) ScheduleTrim();   // started into the tray (logon) or as the compact widget
    }

    private bool AnyVisible => IsVisible || CompactVisible;

#if TEST_HOOKS
    /// <summary>Test hook (FANCONTROL_DEMO_MENU=1): open the tray menu without a real right click.</summary>
    internal void ShowTrayMenuForTest()
    {
        var (w, h) = Native.PrimaryScreenPx();
        ShowTrayMenu(new PxPoint(w - 120, h - 20));
    }

    /// <summary>Test hook (FANCONTROL_DEMO_TELEMETRY=1): fake readings once a second, for screenshots without the EC.</summary>
    internal void StartDemoTelemetryForTest()
    {
        var rnd = new Random(1);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            var t = new Telemetry { Ok = true, ControlTemp = 58 + rnd.Next(3) };
            for (int i = 0; i < t.Temps.Length; i++) t.Temps[i] = 41 + (i * 7) % 15 + rnd.Next(2);
            t.Temps[4] = t.ControlTemp;
            t.AverageTemp = 58;
            t.Fans[0].Rpm = 2350 + rnd.Next(-30, 30); t.Fans[0].Requested = 42;
            t.Fans[1].Rpm = 1810 + rnd.Next(-30, 30); t.Fans[1].Requested = 35;
            if (Environment.GetEnvironmentVariable("FANCONTROL_DEMO_WORST") == "1")
            {
                // widest values the widgets must fit: 100 %, AUTO, 5-digit-wide RPM, emergency label
                t.Fans[0].Rpm = 4980; t.Fans[0].Requested = 100;
                t.Fans[1].Rpm = 4870; t.Fans[1].Requested = null;
                t.ControlTemp = 100; t.Emergency = true;
            }
            ShowStatus(null);
            ShowTelemetry(t);
        };
        timer.Start();
    }

    /// <summary>Test hook: open the compact widget's menu without a real click.</summary>
    internal void ShowCompactMenuForTest()
    {
        if (_compact != null) ShowCompactMenu(_compact.MenuAnchor());
    }
#endif

    /// <summary>Show the resident widget of the chosen style (tray click, second launch, start).</summary>
    public void ShowWidget()
    {
        if (CompactMode) ShowCompact();
        else ShowMain();
    }

    private void ToggleWidget()
    {
        if (CompactMode)
        {
            if (CompactVisible) _compact!.Hide();
            else ShowCompact();
        }
        else if (IsVisible) Hide();
        else ShowMain();
    }

    /// <summary>"設定" from a menu: the full window with its details (curve / custom / settings) open.</summary>
    private void ShowSettingsWindow()
    {
        if (!_settings.Expanded) ExpandButton.IsChecked = true;   // -> OnExpand saves it
        bool wasVisible = IsVisible;
        ShowMain();
        // opened from the compact widget: don't cover it, sit to its left (bottom edges aligned)
        if (!wasVisible && CompactVisible)
        {
            var c = new Rect(_compact!.Left, _compact.Top, _compact.ActualWidth, _compact.ActualHeight);
            if (new Rect(Left, Top, ActualWidth, ActualHeight).IntersectsWith(c))
            {
                Left = c.Left - ActualWidth - 12;
                Top = c.Bottom - ActualHeight;
                KeepOnScreen();
            }
        }
    }

    private void ShowCompact()
    {
        if (_compact == null)
        {
            _compact = new CompactWidget(_settings, p => $"{Modes[(int)p].Name} — {Loc.T(ModeHints[(int)p])}");
            _compact.SetModeColors(Modes.Select(m => ModeColor(m.Profile)).ToList());
            _compact.SetAccent(_modeColor);
            _compact.SetProfile(_settings.Profile);
            _compact.SetStatus(_statusText, _statusElevate);
            _compact.Topmost = _settings.Topmost;
            _compact.ProfileChosen += SelectProfile;
            _compact.MenuRequested += ShowCompactMenu;
            // "no admin rights" status: restart elevated directly instead of opening the settings window
            _compact.StatusClicked += () => { if (_statusElevate) ((App)Application.Current).RestartElevated(); else ShowMain(); };
            _compact.ElevateRequested += () => ((App)Application.Current).RestartElevated();
            bool admin = IsAdmin();
#if TEST_HOOKS
            admin |= Environment.GetEnvironmentVariable("FANCONTROL_DEMO_ADMIN") == "1";   // screenshot of the admin look
#endif
            _compact.SetElevateVisible(!admin);
            _compact.LocationChanged += (_, _) => RestartSaveTimer();
            _compact.IsVisibleChanged += (_, _) =>
            {
                UpdateRendering();
                if (CompactVisible && _last != null) ShowTelemetry(_last);   // catch up on what was skipped while hidden
                if (!AnyVisible) ScheduleTrim();
            };
        }
        _compact.ShowWidget();
    }

    private void SetWidgetStyle(WidgetStyle style)
    {
        _settings.Widget = style;
        _styleStepper.Index = (int)style;
        RestartSaveTimer();
        if (style == WidgetStyle.Compact)
        {
            ShowCompact();   // this window stays open if it is (it is the settings window now)
        }
        else
        {
            _compact?.Hide();
            ShowMain();
        }
    }

    private void ShowCompactMenu(Rect anchorPx)
    {
        _menu?.Close();
        _menu = new TrayMenu(_trayStatus)
            .AddItem("", Loc.T("設定を開く"), Loc.T("カーブ・カスタム・各種設定"), ShowSettingsWindow)
            .AddItem("", Loc.T("標準表示に切り替え"), null, () => SetWidgetStyle(WidgetStyle.Full))
            .AddItem("", Loc.T("常に手前に表示"), null, () => SetTopmost(!_settings.Topmost), check: _settings.Topmost)
            .AddSeparator()
            .AddItem("", Loc.T("トレイに格納"), null, () => _compact?.Hide())
            .AddItem("", Loc.T("終了"), Loc.T("ファンを EC 自動制御に戻します"), ExitApp, danger: true);
        _menu.Closed += (s, _) => { if (ReferenceEquals(_menu, s)) _menu = null; };
        _menu.ShowNear(anchorPx);
    }

    private void ShowMain()
    {
        if (!IsVisible)
        {
            _placed = false;   // until PlaceWindow runs, the window sits at Windows' default spot: don't save or move it
            Show();
            PlaceWindow();
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void PlaceWindow()
    {
        UpdateLayout();
        var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                          SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        _autoMoving = true;
        if (_settings.WindowLeft is double l && _settings.WindowBottom is double b && vs.Contains(new Point(l + 40, b - 20)))
        {
            Left = l; Top = b - ActualHeight;
        }
        else if (_settings.WindowLeft is double l2 && _settings.WindowTop is double t && vs.Contains(new Point(l2 + 40, t + 20)))
        {
            Left = l2; Top = t;   // settings saved by an older version
        }
        else
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - ActualWidth - 16;
            Top = wa.Bottom - ActualHeight - 16;
        }
        _autoMoving = false;
        _homeBottom = Top + ActualHeight;
        _placed = true;
        KeepOnScreen();
        SavePosition();
    }

    private bool _placed;

    // The widget is anchored by its bottom edge: opening the details grows it upwards, so the
    // open button (bottom-right) and the close button (bottom-right of the details) land on the
    // same spot, and closing brings the normal view back to where it was.
    private double? _homeBottom;
    private bool _autoMoving;

    /// <summary>Work area (taskbar excluded) of the monitor the widget is on, in WPF units.</summary>
    private Rect CurrentWorkArea()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var source = PresentationSource.FromVisual(this);
        if (hwnd == IntPtr.Zero || source?.CompositionTarget == null) return SystemParameters.WorkArea;
        var px = Native.WorkAreaFromWindow(hwnd);
        var m = source.CompositionTarget.TransformFromDevice;
        return new Rect(m.Transform(new Point(px.Left, px.Top)), m.Transform(new Point(px.Right, px.Bottom)));
    }

    /// <summary>
    /// Keep the bottom edge where the user put it (_homeBottom) while the height changes, clamped to
    /// the work area of the current monitor.
    /// </summary>
    private void KeepOnScreen()
    {
        if (!_placed) return;
        var wa = CurrentWorkArea();
        _homeBottom ??= Top + ActualHeight;
        double top = Math.Clamp(_homeBottom.Value - ActualHeight, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - ActualHeight - 8));
        double left = Left + ActualWidth > wa.Right - 8 ? Math.Max(wa.Left + 8, wa.Right - ActualWidth - 8) : Left;
        _autoMoving = true;
        if (Math.Abs(top - Top) > 0.5) Top = top;
        if (Math.Abs(left - Left) > 0.5) Left = left;
        _autoMoving = false;
    }

    private static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private void Connect()
    {
        StopService(restoreAuto: true);
        var err = EmbeddedController.OpenDriver();
        if (err != null) { ShowStatus(err); return; }

        var port = PortOption.Find(_settings.Port) ?? PortOption.Default;
        var ec = new EmbeddedController(port.CommandPort, port.DataPort);
        if (!ec.TryRead(EcRegisters.VersionMajor, out byte maj) || !ec.TryRead(EcRegisters.VersionMinor, out byte min))
        {
            ec.Dispose();
            ShowStatus(Loc.F("EC が応答しません（{0}）。設定タブで I/O ポートを確認してください。", port.Key));
            return;
        }
        _ec = ec;
        _svc = new FanService(ec, ControlSnapshot.From(_settings));
        _svc.TelemetryUpdated += t => Dispatcher.InvokeAsync(() => ShowTelemetry(t));
        _svc.Start();
        ShowSystemInfo($"{maj}.{min}");
        ShowStatus(null);
    }

    private void StopService(bool restoreAuto)
    {
        if (_svc != null)
        {
            if (restoreAuto) _svc.StopAndRestoreAuto();
            _svc.Dispose();
            _svc = null;
        }
        _ec?.Dispose();
        _ec = null;
    }

    /// <summary>Restore EC auto control and persist settings. Safe to call more than once.</summary>
    public void Cleanup()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        Theme.Changed -= OnThemeChanged;
        Loc.Changed -= Relocalize;
        StopService(restoreAuto: true);
        SavePosition();
        _settings.Save();
        _menu?.Close();
        _compact?.Destroy();
        _animTimer?.Stop();
        _log?.Dispose();
        _log = null;
        _tray.Dispose();
    }

    /// <summary>
    /// Last resort for an unhandled exception (any thread): hand both fans back to the EC so they
    /// do not stay at the last manual speed after the process dies. Touches no UI.
    /// </summary>
    public void RestoreAutoForCrash()
    {
        try { _svc?.StopAndRestoreAuto(); } catch { }
    }

    public void SaveSettingsNow()
    {
        if (_cleanedUp) return;
        _saveTimer?.Stop();
        SavePosition();
        _settings.Save();
    }

    /// <summary>"FanControl.exe --exit" from another process (the installer): same as tray menu → Exit.</summary>
    public void ExitFromSignal() => ExitApp();

    private void ExitApp()
    {
        Cleanup();
        Application.Current.Shutdown();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // closing the widget only hides it; the app stays resident in the tray
        if (!_cleanedUp)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    private static readonly string[] ModeHints = { "EC 標準", "静音 · 最大 50%", "冷却優先", "ファン個別" };
    private TrayMenu? _menu;
    private string _trayStatus = Loc.T("未接続");

    private void ShowTrayMenu(PxPoint cursor)
    {
        _menu?.Close();
        var modes = Modes.Select((m, i) => new TrayMenu.Mode(m.Profile, m.Name, Loc.T(ModeHints[i]), ModeColor(m.Profile))).ToList();
        bool shown = CompactMode ? CompactVisible : IsVisible;
        _menu = new TrayMenu(_trayStatus)
            .AddModes(modes, _settings.Profile, SelectProfile)
            .AddSeparator()
            .AddItem("", Loc.T("設定を開く"), null, ShowSettingsWindow)
            .AddItem(shown ? "" : "", Loc.T(shown ? "ウィジェットを隠す" : "ウィジェットを表示"), null, ToggleWidget)
            .AddItem("", Loc.T("終了"), Loc.T("ファンを EC 自動制御に戻します"), ExitApp, danger: true);
        _menu.Closed += (s, _) => { if (ReferenceEquals(_menu, s)) _menu = null; };
        _menu.ShowAt(cursor);
    }

    private DiagLog? _log;

    private void SetDiagnosticLog(bool on)
    {
        if (on && _log == null)
        {
            _log = DiagLog.Open(out var err);
            if (_log == null) ShowStatus(Loc.F("ログファイルを作成できません: {0}", err));
        }
        else if (!on && _log != null)
        {
            _log.Dispose();
            _log = null;
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) _svc?.ForceReapply();
        if (e.Mode == PowerModes.Suspend) _log?.Flush();
    }

    // Windows light/dark switch while following the system theme
    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || _settings.Theme != AppTheme.System) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (Theme.SystemPrefersLight() != Theme.IsLight) Theme.Apply(AppTheme.System);
        });
    }

    private void OnThemeChanged()
    {
        Glass.SetDark(this, !Theme.IsLight);
        _colorTimer.Stop();
        SetModeColor(ModeColor(_settings.Profile));
        _compact?.SetModeColors(Modes.Select(m => ModeColor(m.Profile)).ToList());
    }

    // ================================================================= building tabs

    private static TextBlock Label(string text, double size = 12) =>
        new() { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center };

    private RadioButton Chip(string text, string group) => new()
    {
        Content = text, GroupName = group, Style = (Style)FindResource("Chip"),
    };

    private void BuildCustomTab()
    {
        string[] labels = { "自動", "手動", "カーブ" };
        for (int i = 0; i < 2; i++)
        {
            int fan = i;
            // one line per fan: FAN n · [auto][manual][curve] · slider · value
            var block = new DockPanel { Margin = new Thickness(0, 0, 0, i == 0 ? 6 : 0) };
            block.Children.Add(new TextBlock { Text = $"FAN {i + 1}", Style = (Style)FindResource("Eyebrow"), VerticalAlignment = VerticalAlignment.Center, Width = 46 });
            // _fanModeChips[i] stays indexed by FanMode (Auto, Manual, Curve); only the on-screen
            // order differs: Auto → Curve → Manual
            _fanModeChips[i] = labels.Select(l => Chip(l, $"fan{i}")).ToArray();
            foreach (var mode in new[] { FanMode.Auto, FanMode.Curve, FanMode.Manual })
            {
                var c = _fanModeChips[i][(int)mode];
                c.Padding = new Thickness(8, 3, 8, 3); c.Margin = new Thickness(0, 0, 4, 0);
                block.Children.Add(c);
            }

            var sliderRow = new Grid { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            sliderRow.ColumnDefinitions.Add(new ColumnDefinition());
            sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            _fanSliders[i] = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 1, Style = (Style)FindResource("Thin") };
            _fanSliderValues[i] = new TextBlock { FontFamily = (FontFamily)FindResource("Display"), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_fanSliderValues[i], 1);
            sliderRow.Children.Add(_fanSliders[i]);
            sliderRow.Children.Add(_fanSliderValues[i]);
            block.Children.Add(sliderRow);

            foreach (var (chip, idx) in _fanModeChips[i].Select((c, k) => (c, k)))
                chip.Checked += (_, _) => { if (_loading) return; _settings.Fans[fan].Mode = (FanMode)idx; UpdateCustomEnabled(); Changed(); };
            _fanSliders[i].ValueChanged += (_, e) =>
            {
                _fanSliderValues[fan].Text = $"{(int)e.NewValue}%";
                if (_loading) return;
                _settings.Fans[fan].ManualDuty = (int)e.NewValue;
                Changed();
            };
            CustomFans.Children.Add(block);
        }
    }

    private void BuildSensorsTab()
    {
        // Japanese source texts; Loc.Translate switches them to the UI language
        var names = new[] { "最高値" }.Concat(EcRegisters.Temperatures.Select(t => t.Name)).ToArray();
        for (int i = 0; i < names.Length; i++)
        {
            int idx = i;
            // one compact line per tile: name on the left, value on the right
            var content = new DockPanel { LastChildFill = true };
            _sensorValues[i] = new TextBlock { Text = "--", FontFamily = (FontFamily)FindResource("Display"), FontSize = 13,
                                               Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(_sensorValues[i], Dock.Right);
            content.Children.Add(_sensorValues[i]);
            var nameText = new TextBlock { Text = names[i], FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            nameText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            content.Children.Add(nameText);
            var chip = Chip("", "sensor");
            chip.Content = content;
            chip.Padding = new Thickness(8, 4, 7, 4);
            chip.Margin = new Thickness(0, 0, 6, 6);
            chip.ToolTip = new TextBlock { Text = SensorTip(i == 0 ? null : EcRegisters.Temperatures[i - 1].Register), TextWrapping = TextWrapping.Wrap, MaxWidth = 300, LineHeight = 17 };
            ToolTipService.SetInitialShowDelay(chip, 350);
            ToolTipService.SetShowDuration(chip, 30000);
            chip.Checked += (_, _) => { if (_loading) return; _settings.CurveSensor = idx - 1; Changed(); };
            _sensorChips[i] = chip;
            SensorGrid.Children.Add(chip);
        }
    }

    /// <summary>
    /// What each sensor slot is. Names come from the original vendor tool (EC_Assistant: field names and
    /// on-screen labels); "this PC reads 0" is what this GEEKOM A9 Mega's logs show.
    /// </summary>
    private static string SensorTip(byte? register) => register switch
    {
        null => "取得できているセンサーのうち最も高い温度を、カーブと緊急 100% の判定に使います（おすすめ）。",
        0x79 => "EC レジスタ 0x79。CPU 内蔵のデジタル温度センサー（DTS: Digital Thermal Sensor）の値を EC が入れる枠です。元ツールの画面表記は「CPU Temp」。主に Intel 機向けで、GEEKOM A9 Mega では 0（未接続）です。",
        0x72 => "EC レジスタ 0x72。CPU 付近の基板に置かれた温度センサー（サーミスタ）の枠です。元ツールの画面表記は「board Temp」（基板温度）。GEEKOM A9 Mega では 0（未接続）です。",
        0x73 => "EC レジスタ 0x73。筐体内の周囲温度（Ambient）の枠です。元ツールの画面表記は「Env. Temp」。GEEKOM A9 Mega では 0（未接続）です。",
        0x76 => "EC レジスタ 0x76。充電回路（チャージャー IC）付近の温度の枠で、主にノート PC 向けです。元ツールの画面表記は「Chg. Temp」。GEEKOM A9 Mega では 0（未接続）です。",
        0x77 => "EC レジスタ 0x77。元ツールでの名前は「PD Temp」（USB-C 給電＝Power Delivery 回路付近の温度センサー枠）。\nただし GEEKOM A9 Mega では、負荷に合わせて数秒で 10 °C 以上動き、高負荷で 70 °C 台後半まで上がるため、実際には CPU（APU）の温度が入っているとみられます。",
        0x78 => "EC レジスタ 0x78。バッテリー温度の枠です。バッテリーのない GEEKOM A9 Mega では 0（未接続）です。",
        byte r => $"EC レジスタ 0x{r:X2}",
    };

    /// <summary>What each setting does, shown when hovering its row.</summary>
    private static readonly Dictionary<string, string> SettingTips = new()
    {
        ["I/O ポート"] = "EC（ファンを制御するチップ）と通信するポートです。GEEKOM A9 Mega（AMD）は 0x662 / 0x666。変更したら「再接続」を押してください。",
        ["ヒステリシス"] = "温度がこの幅以上（上がるときも下がるときも）変化するまで、回転数を変えません。センサーの細かな揺れで回転数が上下するのを防ぎます。Silent / Performance / Custom のカーブに効きます（Auto は EC の内蔵制御なので対象外）。緊急 100% は実温度で判定します。",
        ["温度の平均化"] = "カーブには、この秒数の平均温度を使います。負荷の瞬間的な変化で温度が一時的に跳ねても回転数が上下しにくくなり、負荷が続けば平均も上がって回転数が上がります。ヒステリシスは平均した温度に対して効きます。緊急 100% は平均せず実温度で判定します。オフで平均化なし。",
        ["動作ログを記録"] = "1 秒ごとに、温度・アプリが要求した回転数（%）・EC から読み返した設定値・実際の回転数を CSV に記録します。ファンが指示どおり動いているかの確認用です。保存先は exe と同じフォルダの logs で、1 日 1 ファイル（約 10 MB）、直近 3 日分だけ残して古いものは自動で削除します。",
        ["緊急 100% 温度"] = "制御温度がこの値に達すると、モードに関係なく全ファンを 100% にします。",
        ["緊急解除の目標温度"] = "緊急 100% になった後、制御温度がこの値まで下がるまで 100% を続けます。",
        ["ウィジェット"] = "常駐するウィジェットの形です。標準: 回転計・温度・モードと、このウィンドウの詳細設定。コンパクト: FAN の状態・モードのアイコン・メニューだけの小さなウィジェットで、このウィンドウはメニューの「設定を開く」から開きます。",
        ["テーマ"] ="システム: Windows のアプリモード（ライト / ダーク）に合わせます。ライト / ダーク: 常にその見た目にします。",
        ["背景の透明度"] = "ウィンドウ背景の透け具合です。上げるほど後ろのデスクトップが透けて見えます（すりガラス状のぼかしは残ります）。文字やボタンは透けません。",
        ["常に手前に表示"] = "ウィジェットを他のウィンドウより前面に表示します。",
        ["言語 / Language"] = "表示言語を切り替えます。日本語 / English。",
        ["ログオン時に自動起動"] = "Windows にサインインしたとき、管理者権限でトレイに常駐した状態で起動します（タスク スケジューラに登録）。",
    };

    private void BuildSettingsTab()
    {
        Grid Row(string label, UIElement control, UIElement? extra = null)
        {
            var g = new Grid { Margin = new Thickness(2, 0, 0, 4), MinHeight = 28, Background = Brushes.Transparent };
            if (SettingTips.TryGetValue(label, out var tip))
            {
                g.ToolTip = new TextBlock { Text = tip, TextWrapping = TextWrapping.Wrap, MaxWidth = 280, LineHeight = 17 };
                ToolTipService.SetInitialShowDelay(g, 350);
                ToolTipService.SetShowDuration(g, 20000);
                ToolTipService.SetShowOnDisabled(g, true);
                ToolTipService.SetPlacement(g, PlacementMode.Bottom);
            }
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(Label(label));
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            if (extra != null) { Grid.SetColumn(extra, 2); g.Children.Add(extra); }
            SettingsRows.Children.Add(g);
            return g;
        }

        var ports = PortOption.All;
        _portStepper = new Stepper(ports.Select(p => p.Label).ToList(), Array.FindIndex(ports, p => p.Key == _settings.Port), 170);
        var reconnect = new Button { Content = "再接続", Style = (Style)FindResource("GhostButton"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(8, 2, 8, 2) };
        reconnect.Click += (_, _) => { if (IsAdmin()) Connect(); };
        _portStepper.IndexChanged += i => { _settings.Port = ports[i].Key; Changed(); };
        Row("I/O ポート", _portStepper, reconnect);

        var hyst = Enumerable.Range(0, 11).Select(v => $"{v} °C").ToList();
        _hystStepper = new Stepper(hyst, _settings.Hysteresis, 110);
        _hystStepper.IndexChanged += i => { _settings.Hysteresis = i; Changed(); };
        Row("ヒステリシス", _hystStepper);

        var avgs = AppSettings.AverageChoices;
        int AvgIndex() { int i = Array.IndexOf(avgs, _settings.AverageSeconds); return i >= 0 ? i : Array.IndexOf(avgs, 20); }
        var avgStepper = new Stepper(() => avgs.Select(s => s == 0 ? "オフ" : Loc.F("{0} 秒", s)).ToList(), AvgIndex(), 110);
        avgStepper.IndexChanged += i => { _settings.AverageSeconds = avgs[i]; Changed(); };
        Row("温度の平均化", avgStepper);

        var emer = Enumerable.Range(0, 8).Select(k => 70 + k * 5).ToList();
        _emergencyStepper = new Stepper(emer.Select(v => $"{v} °C").ToList(), Math.Max(0, emer.IndexOf(_settings.EmergencyTemp / 5 * 5)), 110);
        Row("緊急 100% 温度", _emergencyStepper);

        // emergency 100 % persists until the temperature has fallen to this target
        var rel = Enumerable.Range(0, 10).Select(k => 50 + k * 5).ToList();   // 50 .. 95
        int RelIndex() => Math.Max(0, rel.IndexOf(_settings.EmergencyReleaseTemp / 5 * 5));
        _releaseStepper = new Stepper(rel.Select(v => $"{v} °C").ToList(), RelIndex(), 110);
        Row("緊急解除の目標温度", _releaseStepper);

        _emergencyStepper.IndexChanged += i =>
        {
            _settings.EmergencyTemp = emer[i];
            // the release target must stay below the trigger temperature
            if (_settings.EmergencyReleaseTemp > emer[i] - 5)
            {
                _settings.EmergencyReleaseTemp = emer[i] - 5;
                _releaseStepper.Index = RelIndex();
            }
            Changed();
        };
        _releaseStepper.IndexChanged += i =>
        {
            _settings.EmergencyReleaseTemp = rel[i];
            if (rel[i] > _settings.EmergencyTemp - 5)
            {
                _settings.EmergencyTemp = Math.Min(105, rel[i] + 5);
                _emergencyStepper.Index = Math.Max(0, emer.IndexOf(_settings.EmergencyTemp / 5 * 5));
            }
            Changed();
        };

        _styleStepper = new Stepper(new[] { "標準", "コンパクト" }, (int)_settings.Widget, 130);
        _styleStepper.IndexChanged += i => SetWidgetStyle((WidgetStyle)i);
        Row("ウィジェット", _styleStepper);

        var themes = new[] { AppTheme.System, AppTheme.Light, AppTheme.Dark };
        var themeStepper = new Stepper(new[] { "システム", "ライト", "ダーク" }, Array.IndexOf(themes, _settings.Theme), 130);
        themeStepper.IndexChanged += i =>
        {
            _settings.Theme = themes[i];
            Theme.Apply(themes[i]);
            RestartSaveTimer();
        };
        Row("テーマ", themeStepper);

        // language: label stays bilingual so it can always be found
        var langs = new[] { Loc.Ja, Loc.En };
        var langStepper = new Stepper(new[] { "日本語", "English" }, Array.IndexOf(langs, Loc.Lang), 130);
        langStepper.IndexChanged += i =>
        {
            _settings.Language = langs[i];
            Loc.Set(langs[i]);   // -> Relocalize via Loc.Changed
            RestartSaveTimer();
        };
        Row("言語 / Language", langStepper);

        var tps = Theme.TransparencyChoices;
        int TpIndex() { int i = Array.IndexOf(tps, _settings.Transparency / 10 * 10); return i >= 0 ? i : Array.IndexOf(tps, 30); }
        var tpStepper = new Stepper(tps.Select(v => v == 0 ? "不透明" : $"{v}%").ToList(), TpIndex(), 130);
        tpStepper.IndexChanged += i =>
        {
            _settings.Transparency = tps[i];
            Theme.SetTransparency(tps[i]);
            RestartSaveTimer();
        };
        Row("背景の透明度", tpStepper);

        _topmostSwitch = new CheckBox { Style = (Style)FindResource("Switch"), VerticalAlignment = VerticalAlignment.Center };
        _topmostSwitch.Click += (_, _) => SetTopmost(_topmostSwitch.IsChecked == true);
        Row("常に手前に表示", _topmostSwitch);

        _autoStartSwitch = new CheckBox { Style = (Style)FindResource("Switch"), VerticalAlignment = VerticalAlignment.Center };
        _autoStartSwitch.Click += (_, _) =>
        {
            bool want = _autoStartSwitch.IsChecked == true;
            if (!IsAdmin()) { _autoStartSwitch.IsChecked = !want; ShowStatus(Loc.T("自動起動の登録には管理者権限が必要です。"), elevate: true); return; }
            // auto-start runs the exe as administrator at every logon: only from a folder others cannot change
            if (want && InstallLocation.Problem() is string writable)
            {
                _autoStartSwitch.IsChecked = false;
                ShowStatus(Loc.F("自動起動は管理者権限で起動するため、管理者以外も書き換えられる場所（{0}）からは登録できません。インストーラーで入れるか、C:\\Program Files などに置いてください。", writable));
                return;
            }
            var err = AutoStart.Set(want);
            if (err != null) { _autoStartSwitch.IsChecked = !want; ShowStatus(Loc.F("自動起動の設定に失敗: {0}", err)); }
        };
        Row("ログオン時に自動起動", _autoStartSwitch);

        // diagnostic CSV log
        var logSwitch = new CheckBox { Style = (Style)FindResource("Switch"), VerticalAlignment = VerticalAlignment.Center,
                                       IsChecked = _settings.DiagnosticLog };
        var openLogs = new Button { Content = "フォルダ", Style = (Style)FindResource("GhostButton"), Margin = new Thickness(8, 0, 0, 0),
                                    Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center };
        openLogs.Click += (_, _) =>
        {
            _log?.Flush();
            var target = _log?.Path ?? System.IO.Path.Combine(AppContext.BaseDirectory, "logs");
            try
            {
                // full path: a bare "explorer.exe" is also looked up in the current folder (elevated process)
                System.Diagnostics.Process.Start(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    System.IO.File.Exists(target) ? $"/select,\"{target}\"" : $"\"{System.IO.Path.GetDirectoryName(target + "\\")}\"");
            }
            catch { }
        };
        logSwitch.Click += (_, _) =>
        {
            _settings.DiagnosticLog = logSwitch.IsChecked == true;
            SetDiagnosticLog(_settings.DiagnosticLog);
            RestartSaveTimer();
        };
        Row("動作ログを記録", logSwitch, openLogs);
        SetDiagnosticLog(_settings.DiagnosticLog);

        ShowSystemInfo(null);
    }

    /// <summary>Quiet two-line system information under the mode switch (CPU / BIOS / EC like the vendor tool).</summary>
    private void ShowSystemInfo(string? ecVersion)
    {
        SysLine1.Text = $"{SystemInfo.Model}   ·   BIOS {SystemInfo.Bios}   ·   EC {ecVersion ?? "—"}";
        SysLine2.Text = SystemInfo.Cpu;
        VersionText.Text = "v" + App.AppVersion;
        SysInfo.ToolTip = $"FanControl {App.AppVersion}\n{SystemInfo.Model}\n{SystemInfo.Cpu}\nBIOS {SystemInfo.Bios}\nEC {ecVersion ?? "—"}";
    }

    // ================================================================= settings <-> ui

    private void LoadSettingsIntoUi()
    {
        _loading = true;
        foreach (var b in _modeButtons) b.IsChecked = false;
        _modeButtons[(int)_settings.Profile].IsChecked = true;
        for (int i = 0; i < 2; i++)
        {
            _fanModeChips[i][(int)_settings.Fans[i].Mode].IsChecked = true;
            _fanSliders[i].Value = _settings.Fans[i].ManualDuty;
            _fanSliderValues[i].Text = $"{_settings.Fans[i].ManualDuty}%";
        }
        _sensorChips[_settings.CurveSensor + 1].IsChecked = true;
        ExpandButton.IsChecked = _settings.Expanded;
        ApplyExpandedVisuals();
        SetTopmost(_settings.Topmost);
        try { _autoStartSwitch.IsChecked = AutoStart.IsEnabled(); } catch { }
        _loading = false;
        ApplyProfileVisuals(animate: false);
    }

    /// <summary>Open button (in the normal view) hides while the details are open; their own close
    /// button sits on the same screen spot because the window grows upwards from its bottom edge.</summary>
    private void ApplyExpandedVisuals()
    {
        Details.Visibility = _settings.Expanded ? Visibility.Visible : Visibility.Collapsed;
        // the open button stays and becomes a close button (a second close sits at the bottom of the details)
        ExpandButton.Content = _settings.Expanded ? "" : "";
        ExpandButton.ToolTip = Loc.T(_settings.Expanded ? "詳細設定を閉じる" : "詳細設定を開く");
    }

    private void WireEvents()
    {
        CollapseButton.Click += (_, _) => ExpandButton.IsChecked = false;
        foreach (var (b, i) in _modeButtons.Select((b, i) => (b, i)))
            b.Checked += (_, _) => { if (!_loading) SelectProfile((Profile)i); };

        TabMain.Checked += (_, _) => ShowTab(PanelMain);
        TabSettings.Checked += (_, _) => ShowTab(PanelSettings);

        void OnExpand(object s, RoutedEventArgs e)
        {
            if (_loading) return;
            _settings.Expanded = ExpandButton.IsChecked == true;
            // compact style: this window is only the settings window, so closing the settings closes it
            if (!_settings.Expanded && CompactMode && IsVisible)
            {
                Hide();
                _settings.Expanded = true;   // next "設定を開く" opens straight into the settings again
                _loading = true;
                ExpandButton.IsChecked = true;
                _loading = false;
                Changed();
                return;
            }
            ApplyExpandedVisuals();
            Changed();
        }
        ExpandButton.Checked += OnExpand;
        ExpandButton.Unchecked += OnExpand;
        PinButton.Checked += (_, _) => { if (!_loading) SetTopmost(true); };
        PinButton.Unchecked += (_, _) => { if (!_loading) SetTopmost(false); };
        SizeChanged += (_, _) => { if (IsVisible) KeepOnScreen(); };
        HideButton.Click += (_, _) => Hide();
        ElevateButton.Click += (_, _) => ((App)Application.Current).RestartElevated();

        ResetCurveButton.Click += (_, _) =>
        {
            _settings.ResetCurve(_settings.Profile);
            RefreshCurve();
            Changed();
        };
        _curve.CurveEdited += (pts, final) =>
        {
            var target = _settings.CurveFor(_settings.Profile);
            if (target == null) return;
            for (int i = 0; i < target.Count && i < pts.Count; i++) { target[i].Temp = pts[i].Temp; target[i].Duty = pts[i].Duty; }
            Changed();
        };

        // drag the widget from any empty area
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement fe && (fe.TemplatedParent is ButtonBase || fe is ButtonBase)) return;
            try { DragMove(); } catch (InvalidOperationException) { }
        };
        LocationChanged += (_, _) =>
        {
            if (!_placed) return;
            if (!_autoMoving) _homeBottom = Top + ActualHeight;   // the user moved it: that is the new anchor
            SavePosition();
            RestartSaveTimer();
        };
        SegmentGrid.SizeChanged += (_, _) => MoveSegmentIndicator(animate: false);
        IsVisibleChanged += (_, _) =>
        {
            UpdateRendering();
            if (IsVisible && _last != null) ShowTelemetry(_last);   // catch up on what was skipped while hidden
            // the full window is the heavy part: once it is hidden, give its memory back even while the compact widget stays
            if (!IsVisible) ScheduleTrim();
        };
        StateChanged += (_, _) => UpdateRendering();
        ThermoTrack.SizeChanged += (_, _) => { if (_last != null) UpdateThermo(_last); };

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _settings.Save(); };
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Theme.Changed += OnThemeChanged;
        Loc.Changed += Relocalize;
    }

    /// <summary>UI language switched: swap static texts, then rebuild the texts code composes.</summary>
    private void Relocalize()
    {
        Loc.Translate(this);
        UpdateCustomEnabled();
        RefreshCurve();
        _trayStatus = Loc.T("未接続");
        _compact?.Relocalize();
        if (_last != null) ShowTelemetry(_last);
    }

    private void ShowTab(FrameworkElement panel)
    {
        // Hidden keeps the layout slot, so the tab area (and the window) keeps the same height
        foreach (var p in new FrameworkElement[] { PanelMain, PanelSettings })
            p.Visibility = p == panel ? Visibility.Visible : Visibility.Hidden;
    }

    private void SetTopmost(bool on)
    {
        if (Topmost == on && _settings.Topmost == on && PinButton.IsChecked == on && !_loading) return;
        _settings.Topmost = on;
        Topmost = on;
        if (_compact != null) _compact.Topmost = on;
        PinButton.IsChecked = on;
        PinButton.Content = on ? "" : "";
        if (_topmostSwitch != null) _topmostSwitch.IsChecked = on;
        if (!_loading) Changed();
    }

    private void SelectProfile(Profile p)
    {
        _settings.Profile = p;
        _loading = true;
        _modeButtons[(int)p].IsChecked = true;
        _loading = false;
        ApplyProfileVisuals(animate: true);
        Changed();
    }

    private void ApplyProfileVisuals(bool animate)
    {
        var m = Modes[(int)_settings.Profile];
        if (animate)
        {
            _fromColor = _modeColor; _toColor = ModeColor(m.Profile); _tweenStart = DateTime.UtcNow;
            _colorTimer.Start();
        }
        else
        {
            _colorTimer.Stop();
            SetModeColor(ModeColor(m.Profile));
        }

        MoveSegmentIndicator(animate);
        _tray.SetProfile(_settings.Profile);
        _compact?.SetProfile(_settings.Profile);
        UpdateCustomEnabled();
        RefreshCurve();
    }

    private void SetModeColor(Color c)
    {
        _modeColor = c;
        var b = new SolidColorBrush(c);
        b.Freeze();
        Resources["ModeBrush"] = b;
        _compact?.SetAccent(c);
    }

    private void MoveSegmentIndicator(bool animate)
    {
        double w = SegmentGrid.ActualWidth / 4;
        if (w <= 0) return;
        SegmentIndicator.Width = w;
        double x = w * (int)_settings.Profile;
        var anim = new DoubleAnimation(x, TimeSpan.FromMilliseconds(animate ? 320 : 0))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        SegmentShift.BeginAnimation(TranslateTransform.XProperty, anim);
    }

    private void UpdateCustomEnabled()
    {
        // each control is editable only while it actually drives the fans; otherwise it is grayed out
        bool custom = _settings.Profile == Profile.Custom;
        CustomFans.IsEnabled = custom;
        CustomFans.Opacity = custom ? 1 : 0.45;
        CustomHint.Text = custom ? Loc.T("手動はスライダーの値で固定")
                                 : Loc.T("Custom モードで変更できます");
        for (int i = 0; i < 2; i++)
        {
            bool manual = custom && _settings.Fans[i].Mode == FanMode.Manual;
            _fanSliders[i].IsEnabled = manual;
            ((FrameworkElement)_fanSliders[i].Parent).Opacity = custom && !manual ? 0.45 : 1;
        }
        UpdateCurveEnabled();
    }

    private void UpdateCurveEnabled()
    {
        var p = _settings.Profile;
        bool active = p is Profile.Silent or Profile.Performance
                      || (p == Profile.Custom && _settings.Fans.Any(f => f.Mode == FanMode.Curve));
        CurveHeader.IsEnabled = CurveHost.IsEnabled = active;
        CurveHeader.Opacity = CurveHost.Opacity = active ? 1 : 0.45;
        CurveHint.Text = p switch
        {
            Profile.Auto => Loc.T("Auto は EC の内蔵制御のため、カーブは使いません"),
            Profile.Custom when !active => Loc.T("下の FAN を「カーブ」にすると編集できます"),
            _ => Loc.T("点をドラッグして編集 · オレンジの線は現在の制御温度"),
        };
    }

    private void RefreshCurve()
    {
        var p = _settings.Profile;
        CurveTitle.Text = p switch
        {
            Profile.Silent => Loc.T("SILENT カーブ"),
            Profile.Performance => Loc.T("PERFORMANCE カーブ"),
            Profile.Custom => Loc.T("CUSTOM カーブ（「カーブ」設定のファン）"),
            _ => "AUTO",
        };
        ResetCurveButton.Visibility = p == Profile.Auto ? Visibility.Hidden : Visibility.Visible;
        _curve.SetCurve(_settings.CurveFor(p), editable: p != Profile.Auto,
                        emptyText: Loc.T("Auto では EC が内蔵の制御で回転数を決めます"));
        UpdateCurveEnabled();
    }

    private void Changed()
    {
        _svc?.Update(ControlSnapshot.From(_settings));
        RestartSaveTimer();
    }

    private void RestartSaveTimer()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SavePosition()
    {
        if (!_placed || !IsVisible || WindowState != WindowState.Normal) return;
        _settings.WindowLeft = Left;
        _settings.WindowTop = Top;
        _settings.WindowBottom = _homeBottom ?? Top + ActualHeight;
    }

    private void ShowStatus(string? text, bool elevate = false)
    {
        StatusRow.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        StatusText.Text = text ?? "";
        ElevateButton.Visibility = elevate ? Visibility.Visible : Visibility.Collapsed;
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, text == null ? "Ok" : "Danger");
        _statusText = text;
        _statusElevate = elevate;
        _compact?.SetStatus(text, elevate);
    }

    // ================================================================= telemetry

    private void ShowTelemetry(Telemetry t)
    {
        if (_cleanedUp) return;
        bool fresh = !ReferenceEquals(t, _last);
        _last = t;
        if (fresh && t.Ok)
        {
            // log + tray tooltip always; the rest of the UI only while the window is shown
            _log?.Write(t, _settings);
            _trayStatus = $"{Modes[(int)_settings.Profile].Name} · {t.Fans[0].Rpm?.ToString() ?? "-"} / {t.Fans[1].Rpm?.ToString() ?? "-"} rpm · {t.ControlTemp?.ToString() ?? "-"}°C";
            _tray.SetTooltip(_trayStatus);
        }
        if (!AnyVisible) return;
        if (!t.Ok) ShowStatus(Loc.T(t.Error ?? "EC エラー"));
        else if (_statusText != null && !_statusElevate) ShowStatus(null);
        if (CompactVisible) _compact!.Update(t);

        if (!IsVisible) return;
        if (!t.Ok)
        {
            foreach (var g in _gauges) g.Clear();
            return;
        }

        for (int i = 0; i < 2; i++)
        {
            var f = t.Fans[i];
            _gauges[i].Update(f.Rpm, f.TargetRpm, f.Requested, f.ManualFlag, f.Duty);
        }

        TempValue.Text = t.ControlTemp?.ToString() ?? "--";
        TempSource.Text = SensorSourceText(t);
        UpdateThermo(t);
        _curve.SetCurrentTemp(t.CurveRefTemp ?? t.ControlTemp);

        _sensorValues[0].Text = t.ControlTemp.HasValue && _settings.CurveSensor < 0 ? $"{t.ControlTemp}°" : Hottest(t) is int h ? $"{h}°" : "--";
        for (int i = 0; i < EcRegisters.Temperatures.Length; i++)
        {
            var v = t.Temps[i];
            // 0 °C (or an out-of-range reading) means the sensor is not connected
            bool valid = v is > 0 and < 125;
            _sensorValues[i + 1].Text = valid ? $"{v}°" : "--";
            _sensorValues[i + 1].Opacity = valid ? 1 : 0.4;
        }

        EmergencyBanner.Visibility = t.Emergency ? Visibility.Visible : Visibility.Collapsed;
        if (t.Emergency) EmergencyText.Text =
            Loc.F("{0} °C 到達 — {1} °C に下がるまで全ファン 100%", _settings.EmergencyTemp, _settings.EmergencyReleaseTemp);
    }

    private static int? Hottest(Telemetry t)
    {
        var v = t.Temps.Where(x => x is > 0 and < 125).Select(x => x!.Value).ToList();
        return v.Count > 0 ? v.Max() : null;
    }

    private string SensorSourceText(Telemetry t)
    {
        if (_settings.CurveSensor >= 0) return Loc.T(EcRegisters.Temperatures[_settings.CurveSensor].Name);
        if (!t.ControlTemp.HasValue) return Loc.T("取得不可");
        for (int i = 0; i < t.Temps.Length; i++)
            if (t.Temps[i] == t.ControlTemp) return Loc.F("最高値 · {0}", Loc.T(EcRegisters.Temperatures[i].Name));
        return Loc.T("最高値");
    }

    private void UpdateThermo(Telemetry t)
    {
        double w = ThermoTrack.ActualWidth;
        if (w <= 0) return;
        double Frac(double temp) => Math.Clamp((temp - 20) / 80.0, 0, 1);
        ThermoFill.Width = t.ControlTemp.HasValue ? w * Frac(t.ControlTemp.Value) : 0;
        ThermoLimit.Margin = new Thickness(w * Frac(_settings.EmergencyTemp) - 1, -2, 0, -2);
    }

    // ================================================================= animation

    private DispatcherTimer? _trimTimer;

    /// <summary>A few seconds after going to the tray (once WPF has released the window's render resources), give idle memory back.</summary>
    internal void ScheduleTrim()
    {
        if (_trimTimer == null)
        {
            _trimTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(3) };
            _trimTimer.Tick += (_, _) => { _trimTimer!.Stop(); if (!IsVisible && !_cleanedUp) Native.TrimMemory(); };
        }
        _trimTimer.Stop();
        _trimTimer.Start();
    }

    // 30 fps timer instead of CompositionTarget.Rendering: Rendering forces WPF to redraw the whole
    // acrylic window on every display frame (60+ fps) for as long as it is subscribed.
    private DispatcherTimer? _animTimer;
    private readonly System.Diagnostics.Stopwatch _animClock = new();

    /// <summary>Animate while the full window or the compact widget is on screen.</summary>
    private void UpdateRendering()
    {
        bool on = (IsVisible && WindowState != WindowState.Minimized) || CompactVisible;
        if (on == _rendering) return;
        _rendering = on;
        if (_animTimer == null)
        {
            _animTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            _animTimer.Tick += OnAnimTick;
        }
        if (on) { _animClock.Restart(); _animTimer.Start(); }
        else { _animTimer.Stop(); _animClock.Stop(); }
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        double dt = Math.Min(0.1, _animClock.Elapsed.TotalSeconds);
        _animClock.Restart();
        if (IsVisible) foreach (var g in _gauges) g.Tick(dt);
        if (CompactVisible) _compact!.Tick(dt);
    }
}
