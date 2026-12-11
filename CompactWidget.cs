using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;

namespace FanControl;

/// <summary>
/// Small resident widget (Settings → ウィジェット → コンパクト): both fans (spinning icon, RPM, duty),
/// the control temperature, one icon per mode and a menu button. Everything else (curves, settings)
/// opens in the full window from the menu. Owned and fed by MainWindow.
/// </summary>
internal sealed class CompactWidget : Window
{
    /// <summary>Mode icons, in Profile order: Auto, Silent, Performance, Custom.</summary>
    public static readonly string[] ModeGlyphs = { "", "", "", "" };

    public event Action<Profile>? ProfileChosen;
    /// <summary>Menu button clicked; argument = the button's bounds in physical screen pixels.</summary>
    public event Action<Rect>? MenuRequested;
    public event Action? StatusClicked;
    /// <summary>The red shield ("restart as administrator") was clicked.</summary>
    public event Action? ElevateRequested;

    private static readonly Color ElevateRed = Color.FromRgb(0xA3, 0x4A, 0x42), ElevateRedHover = Color.FromRgb(0xB8, 0x57, 0x4D);
    private readonly Button _elevateButton;

    private sealed class MiniFan
    {
        public readonly RotateTransform Spin = new();
        public readonly TextBlock Rpm = new() { Text = "----", FontSize = 18 };
        public readonly TextBlock Duty = new() { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0) };
        public readonly Border Fill = new() { CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        public readonly Grid Track = new() { Height = 2, Margin = new Thickness(0, 5, 10, 0) };
        public double RpmValue, MaxRpm = 5000, Shown, Target;
    }

    private readonly AppSettings _settings;
    private readonly Func<Profile, string> _modeTip;
    private readonly MiniFan[] _fans = { new(), new() };
    private readonly TextBlock _temp = new() { Text = "--", FontSize = 22, FontWeight = FontWeights.Light };
    // short words in English ("Control temp" / "Emergency 100%" would squeeze the fan cells); full text in the tooltip
    private readonly TextBlock _tempLabel = new() { FontSize = 10, HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 62, TextTrimming = TextTrimming.CharacterEllipsis };
    private bool _emergency, _hasStatus;
    private readonly Ellipse _dot = new() { Width = 6, Height = 6, Margin = new Thickness(0, 1, 5, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 4, 0), Cursor = Cursors.Hand };
    // the "no admin rights" message sits right above the "!" icon, with a small pointer down to it
    private readonly Polygon _pointer = new() { Points = new PointCollection { new(0, 0), new(8, 0), new(4, 4) }, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 1, 0, -3), Visibility = Visibility.Collapsed };
    private readonly StackPanel _statusBox = new() { Visibility = Visibility.Collapsed };
    private StackPanel _body = null!;
    private readonly Border[] _modeButtons = new Border[4];
    private readonly Button[] _modeHosts = new Button[4];
    private readonly TextBlock[] _modeGlyphs = new TextBlock[4];
    private readonly Button _menuButton;
    private Color[] _modeColors = new Color[4];
    private Profile _profile;
    private bool _allowClose, _placed;

    public CompactWidget(AppSettings settings, Func<Profile, string> modeTip)
    {
        _settings = settings;
        _modeTip = modeTip;
        Title = "FAN Control";
        Icon = Application.Current.MainWindow?.Icon;
        // wide enough for the widest readings: "100%" / "AUTO" beside FAN n while the emergency label is shown
        Width = 272;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = (FontFamily)FindResource("Body");
        SetResourceReference(ForegroundProperty, "Ink");
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, GlassFrameThickness = new Thickness(-1), ResizeBorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
        });
        SetAccent(Color.FromRgb(0xC9, 0xC3, 0xB6));

        var display = (FontFamily)FindResource("Display");
        var body = _body = new StackPanel { Margin = new Thickness(12, 10, 8, 8) };

        // --- fans + temperature ---
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < 2; i++)
        {
            var cell = BuildFan(_fans[i], $"FAN {i + 1}", display);
            Grid.SetColumn(cell, i);
            top.Children.Add(cell);
        }
        var tempCell = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(2, -2, 4, 0) };
        var tempLine = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        _temp.FontFamily = display;
        tempLine.Children.Add(_temp);
        tempLine.Children.Add(new TextBlock { Text = "°C", FontFamily = display, FontSize = 10.5, Margin = new Thickness(1, 0, 0, 4), VerticalAlignment = VerticalAlignment.Bottom }
            .Tap(t => t.SetResourceReference(TextBlock.ForegroundProperty, "Muted")));
        tempCell.Children.Add(tempLine);
        var labelLine = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, -1, 0, 0) };
        _dot.SetResourceReference(Shape.FillProperty, "Faint");
        _tempLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        labelLine.Children.Add(_dot);
        labelLine.Children.Add(_tempLabel);
        tempCell.Children.Add(labelLine);
        Grid.SetColumn(tempCell, 2);
        top.Children.Add(tempCell);
        body.Children.Add(top);

        // --- status / error (click: restart as administrator when that is the problem, else open the full window) ---
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        _status.MouseLeftButtonUp += (_, e) => { e.Handled = true; StatusClicked?.Invoke(); };
        _status.MouseLeftButtonDown += (_, e) => e.Handled = true;
        _pointer.SetResourceReference(Shape.FillProperty, "Danger");
        _statusBox.Children.Add(_status);
        _statusBox.Children.Add(_pointer);
        body.Children.Add(_statusBox);

        // --- mode icons + menu ---
        var bottom = new DockPanel { Margin = new Thickness(0, 9, 0, 0), LastChildFill = false };
        _menuButton = new Button { Style = (Style)FindResource("IconButton"), Content = "", FontSize = 14, Width = 32, Height = 28 };
        System.Windows.Automation.AutomationProperties.SetName(_menuButton, "menu");
        _menuButton.Click += (_, _) => MenuRequested?.Invoke(MenuAnchor());
        DockPanel.SetDock(_menuButton, Dock.Right);
        bottom.Children.Add(_menuButton);

        var modes = new StackPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < 4; i++)
        {
            var p = (Profile)i;
            _modeGlyphs[i] = new TextBlock
            {
                Text = ModeGlyphs[i], FontFamily = (FontFamily)FindResource("Icons"), FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            var face = new Border
            {
                Width = 40, Height = 28, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
                Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, Child = _modeGlyphs[i],
            };
            face.MouseEnter += (_, _) => { if (_profile != p) face.SetResourceReference(Border.BackgroundProperty, "WashHover"); };
            face.MouseLeave += (_, _) => { if (_profile != p) face.Background = Brushes.Transparent; };
            // a real Button (bare template) so it is clickable by UI Automation / screen readers and is no window drag
            var btn = PlainButton(face);
            btn.Margin = new Thickness(0, 0, 3, 0);
            System.Windows.Automation.AutomationProperties.SetName(btn, p.ToString());
            ToolTipService.SetInitialShowDelay(btn, 350);
            btn.Click += (_, _) => ProfileChosen?.Invoke(p);
            _modeButtons[i] = face;
            _modeHosts[i] = btn;
            modes.Children.Add(btn);
        }

        // "restart as administrator": a muted-red circled "!" right after the Custom icon, shown only while
        // running without admin rights (the fans cannot be controlled then)
        var mark = new Grid { Width = 18, Height = 18 };
        var dot = new Ellipse { Fill = new SolidColorBrush(ElevateRed) };
        mark.Children.Add(dot);
        mark.Children.Add(new TextBlock
        {
            Text = "!", FontFamily = (FontFamily)FindResource("Display"), FontSize = 13, FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF7, 0xEC, 0xE9)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -1, 0, 0),
        });
        var elevateFace = new Border { Width = 30, Height = 28, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = mark };
        elevateFace.MouseEnter += (_, _) => { dot.Fill = new SolidColorBrush(ElevateRedHover); elevateFace.SetResourceReference(Border.BackgroundProperty, "WashHover"); };
        elevateFace.MouseLeave += (_, _) => { dot.Fill = new SolidColorBrush(ElevateRed); elevateFace.Background = Brushes.Transparent; };
        _elevateButton = PlainButton(elevateFace);
        _elevateButton.Visibility = Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(_elevateButton, "elevate");
        ToolTipService.SetInitialShowDelay(_elevateButton, 200);
        _elevateButton.Click += (_, _) => ElevateRequested?.Invoke();
        modes.Children.Add(_elevateButton);
        bottom.Children.Add(modes);
        body.Children.Add(bottom);

        // --- glass layers (same as the full window) ---
        var root = new Grid();
        var tint = new Border().Tap(b => b.SetResourceReference(Border.BackgroundProperty, "Tint"));
        root.Children.Add(tint);
        root.Children.Add(new Border { IsHitTestVisible = false }.Tap(b => b.SetResourceReference(Border.BackgroundProperty, "Sheen")));
        var glow = new Rectangle
        {
            IsHitTestVisible = false, Width = 260, Height = 180, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-110, -100, 0, 0),
            OpacityMask = new RadialGradientBrush(Color.FromArgb(0x40, 0, 0, 0), Color.FromArgb(0, 0, 0, 0)),
        };
        glow.SetResourceReference(Shape.FillProperty, "ModeBrush");
        root.Children.Add(glow);
        root.Children.Add(body);
        Content = root;

        Relocalize();

        SourceInitialized += (_, _) =>
        {
            if (!Glass.Apply(this)) tint.SetResourceReference(Border.BackgroundProperty, "TintSolid");
        };
        Theme.Changed += OnThemeChanged;

        // drag from any empty area
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement fe && (fe.TemplatedParent is ButtonBase || fe is ButtonBase)) return;
            try { DragMove(); } catch (InvalidOperationException) { }
        };
        // right-click anywhere: the same menu as the "…" button, its right edge at the cursor
        MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var a = MenuAnchor();
            var c = Native.CursorPos();
            MenuRequested?.Invoke(new Rect(new Point(c.X - 1, a.Top), new Point(c.X + 1, a.Bottom)));
        };
        LocationChanged += (_, _) => SavePosition();
        SizeChanged += (_, _) => { if (IsVisible) KeepOnScreen(); };
    }

    /// <summary>A Button that draws only its content (the look comes from the content itself).</summary>
    internal static Button PlainButton(UIElement content)
    {
        var b = new Button
        {
            Content = content, Focusable = false, Cursor = Cursors.Hand,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) },
        };
        // the default Button style sets a system (black) text colour: use the theme's ink like the rest of the UI
        b.SetResourceReference(ForegroundProperty, "Ink");
        return b;
    }

    private FrameworkElement BuildFan(MiniFan f, string name, FontFamily display)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());

        var blades = new Path
        {
            Data = FanGauge.BladeGeometry(), Width = 24, Height = 24, Stretch = Stretch.Uniform, Opacity = 0.9,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 7, 0),
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = f.Spin,
        };
        blades.SetResourceReference(Shape.FillProperty, "ModeBrush");
        g.Children.Add(blades);

        var col = new StackPanel();
        f.Rpm.FontFamily = display;
        col.Children.Add(f.Rpm);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, -1, 0, 0) };
        line.Children.Add(new TextBlock { Text = name, FontFamily = display, FontSize = 10.5, FontWeight = FontWeights.SemiBold }
            .Tap(t => t.SetResourceReference(TextBlock.ForegroundProperty, "Muted")));
        f.Duty.FontFamily = display;
        f.Duty.SetResourceReference(TextBlock.ForegroundProperty, "ModeBrush");
        line.Children.Add(f.Duty);
        col.Children.Add(line);
        f.Track.Children.Add(new Border { CornerRadius = new CornerRadius(1) }.Tap(b => b.SetResourceReference(Border.BackgroundProperty, "Track")));
        f.Fill.SetResourceReference(Border.BackgroundProperty, "ModeBrush");
        f.Track.Children.Add(f.Fill);
        col.Children.Add(f.Track);
        Grid.SetColumn(col, 1);
        g.Children.Add(col);
        return g;
    }

    /// <summary>
    /// Where the menu attaches (physical pixels): right edge of the menu button, top / bottom of the
    /// whole widget, so the menu opens above (or below) the widget without covering the fan readings.
    /// </summary>
    public Rect MenuAnchor()
    {
        var root = (FrameworkElement)Content;
        var btnLeft = _menuButton.PointToScreen(new Point(0, 0));
        var btnRight = _menuButton.PointToScreen(new Point(_menuButton.ActualWidth, 0));
        var top = root.PointToScreen(new Point(0, 0));
        var bottom = root.PointToScreen(new Point(0, root.ActualHeight));
        return new Rect(new Point(btnLeft.X, top.Y), new Point(btnRight.X, bottom.Y));
    }

    // ================================================================= state from MainWindow

    public void SetAccent(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        Resources["ModeBrush"] = b;
    }

    /// <summary>Mode colours (Profile order, already picked for the current light/dark theme).</summary>
    public void SetModeColors(IReadOnlyList<Color> colors)
    {
        _modeColors = colors.ToArray();
        SetProfile(_profile);
    }

    public void SetProfile(Profile p)
    {
        _profile = p;
        for (int i = 0; i < 4; i++)
        {
            var c = _modeColors[i];
            if ((Profile)i == p)
            {
                _modeButtons[i].Background = new SolidColorBrush(Color.FromArgb(0x30, c.R, c.G, c.B));
                _modeButtons[i].BorderBrush = new SolidColorBrush(Color.FromArgb(0xD0, c.R, c.G, c.B));
                _modeGlyphs[i].Foreground = new SolidColorBrush(c);
            }
            else
            {
                _modeButtons[i].Background = Brushes.Transparent;
                _modeButtons[i].BorderBrush = Brushes.Transparent;
                _modeGlyphs[i].SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            }
        }
    }

    /// <summary>Show the red "!" only while the app runs without administrator rights.</summary>
    public void SetElevateVisible(bool visible)
    {
        _elevateButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        PlaceStatus();
    }

    /// <summary>null = connected and fine.</summary>
    private bool _statusElevate;

    public void SetStatus(string? text, bool elevate = false)
    {
        _statusElevate = elevate;
        _status.Text = text ?? "";
        _statusBox.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        _hasStatus = text != null;
        UpdateDot();
        _status.ToolTip = text == null ? null : StatusTip();
        PlaceStatus();
    }

    /// <summary>
    /// "No admin rights" while the "!" icon is shown: one line centred over the icon (kept inside the widget)
    /// with a pointer down to it. Any other message: full width, wrapped, as before.
    /// </summary>
    private void PlaceStatus()
    {
        bool overIcon = _statusElevate && _elevateButton.Visibility == Visibility.Visible && _status.Text.Length > 0;
        _pointer.Visibility = overIcon ? Visibility.Visible : Visibility.Collapsed;
        if (!overIcon)
        {
            _status.TextWrapping = TextWrapping.Wrap;
            _status.HorizontalAlignment = HorizontalAlignment.Stretch;
            _status.Margin = new Thickness(0, 6, 4, 0);
            return;
        }
        _status.TextWrapping = TextWrapping.NoWrap;
        _status.HorizontalAlignment = HorizontalAlignment.Left;
        // after layout: the icon position is known only then
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (!_elevateButton.IsVisible || _pointer.Visibility != Visibility.Visible) return;
            double avail = _body.ActualWidth;
            double centre = _elevateButton.TranslatePoint(new Point(_elevateButton.ActualWidth / 2, 0), _body).X;
            _status.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double w = Math.Min(_status.DesiredSize.Width - _status.Margin.Left - _status.Margin.Right, avail);
            double left = Math.Clamp(centre - w / 2, 0, Math.Max(0, avail - w));
            _status.Margin = new Thickness(left, 6, 0, 0);
            _pointer.Margin = new Thickness(centre - 4, 1, 0, -3);
        });
    }

    public void Update(Telemetry t)
    {
        if (!t.Ok) { Clear(); return; }
        for (int i = 0; i < 2; i++)
        {
            var f = t.Fans[i];
            var m = _fans[i];
            m.RpmValue = f.Rpm ?? 0;
            if (m.RpmValue > m.MaxRpm * 0.98) m.MaxRpm = Math.Ceiling(m.RpmValue * 1.1 / 500) * 500;
            m.Target = m.RpmValue / m.MaxRpm;
            m.Rpm.Text = f.Rpm?.ToString() ?? "----";
            m.Duty.Text = f.Requested.HasValue ? $"{f.Requested}%" : f.ManualFlag == 1 && f.Duty.HasValue ? $"{f.Duty}%" : "AUTO";
        }
        _temp.Text = t.ControlTemp?.ToString() ?? "--";
        if (t.Emergency) _temp.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        else _temp.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        if (t.Emergency != _emergency || _tempLabel.Text.Length == 0) { _emergency = t.Emergency; SetTempLabel(); UpdateDot(); }
    }

    /// <summary>Red while there is a problem (status message) or emergency 100 % is on, otherwise green.</summary>
    private void UpdateDot() => _dot.SetResourceReference(Shape.FillProperty, _hasStatus || _emergency ? "Danger" : "Ok");

    private void SetTempLabel()
    {
        string full = _emergency ? Loc.T("緊急 100%") : Loc.T("制御温度");
        _tempLabel.Text = !Loc.IsEnglish ? full : _emergency ? "Emergency" : "Control";
        _tempLabel.ToolTip = full;
    }

    public void Clear()
    {
        foreach (var m in _fans) { m.RpmValue = 0; m.Target = 0; m.Rpm.Text = "----"; m.Duty.Text = ""; }
        _temp.Text = "--";
    }

    /// <summary>Animation frame: spin the blades with the RPM and ease the bars.</summary>
    public void Tick(double dt)
    {
        double k = 1 - Math.Exp(-dt * 6);
        foreach (var m in _fans)
        {
            m.Shown += (m.Target - m.Shown) * k;
            double w = m.Track.ActualWidth * Math.Clamp(m.Shown, 0, 1);
            if (Math.Abs(m.Fill.Width - w) > 0.2) m.Fill.Width = w;
            m.Spin.Angle = (m.Spin.Angle + m.RpmValue * 0.09 * dt) % 360;
        }
    }

    public void Relocalize()
    {
        SetTempLabel();
        for (int i = 0; i < 4; i++) _modeHosts[i].ToolTip = _modeTip((Profile)i);
        _menuButton.ToolTip = Loc.T("メニュー（設定・表示の切り替え・終了）");
        _elevateButton.ToolTip = Loc.T("管理者として再起動（ファンの制御には管理者権限が必要です）");
        if (_statusBox.Visibility == Visibility.Visible) { _status.ToolTip = StatusTip(); PlaceStatus(); }
    }

    private string StatusTip() =>
        Loc.T(_statusElevate ? "クリックで管理者として再起動します" : "クリックで詳細ウィンドウを開きます");

    private void OnThemeChanged() => Glass.SetDark(this, !Theme.IsLight);

    // ================================================================= position

    public void ShowWidget()
    {
        if (!IsVisible)
        {
            _placed = false;
            Show();
            UpdateLayout();
            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                              SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (_settings.CompactLeft is double l && _settings.CompactTop is double t && vs.Contains(new Point(l + 40, t + 20)))
            {
                Left = l; Top = t;
            }
            else
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Right - ActualWidth - 16;
                Top = wa.Bottom - ActualHeight - 16;
            }
            _placed = true;
            KeepOnScreen();
            SavePosition();
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void KeepOnScreen()
    {
        if (!_placed) return;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var source = PresentationSource.FromVisual(this);
        if (hwnd == IntPtr.Zero || source?.CompositionTarget == null) return;
        var px = Native.WorkAreaFromWindow(hwnd);
        var m = source.CompositionTarget.TransformFromDevice;
        var wa = new Rect(m.Transform(new Point(px.Left, px.Top)), m.Transform(new Point(px.Right, px.Bottom)));
        double left = Math.Clamp(Left, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - ActualWidth - 8));
        double top = Math.Clamp(Top, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - ActualHeight - 8));
        if (Math.Abs(left - Left) > 0.5) Left = left;
        if (Math.Abs(top - Top) > 0.5) Top = top;
    }

    private void SavePosition()
    {
        if (!_placed || !IsVisible || WindowState != WindowState.Normal) return;
        _settings.CompactLeft = Left;
        _settings.CompactTop = Top;
    }

    // ================================================================= lifetime

    /// <summary>Close for real (app exit); otherwise closing only hides the widget.</summary>
    public void Destroy()
    {
        _allowClose = true;
        Theme.Changed -= OnThemeChanged;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose) { e.Cancel = true; Hide(); }
        base.OnClosing(e);
    }
}
