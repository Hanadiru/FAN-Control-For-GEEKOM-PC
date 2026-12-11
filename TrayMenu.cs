using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;

namespace FanControl;

/// <summary>
/// Pop-up menu in the same glass style as the widget, used for the tray icon and the compact
/// widget's menu button (replaces the stock WinForms ContextMenuStrip). Built with AddModes /
/// AddItem / AddSeparator, then ShowAt (tray: above the cursor) or ShowNear (next to a button).
/// Closes itself when it loses focus.
/// </summary>
internal sealed class TrayMenu : Window
{
    public sealed record Mode(Profile Profile, string Name, string Hint, Color Color);

    private readonly Border _content = new() { Padding = new Thickness(6) };
    private readonly StackPanel _stack = new() { Width = 252 };
    private readonly TranslateTransform _slide = new(0, 8);
    private bool _closing;

    public TrayMenu(string status)
    {
        Title = "FAN Control";
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)FindResource("Body");
        SetResourceReference(ForegroundProperty, "Ink");
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, GlassFrameThickness = new Thickness(-1), ResizeBorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
        });

        // --- header: name + live status ---
        var head = new StackPanel { Margin = new Thickness(10, 8, 10, 10) };
        head.Children.Add(new TextBlock
        {
            Text = "FAN CONTROL  v" + App.AppVersion, Style = (Style)FindResource("Eyebrow"), FontSize = 11,
        }.Tap(t => t.SetResourceReference(TextBlock.ForegroundProperty, "Ink")));
        head.Children.Add(new TextBlock
        {
            Text = status, FontSize = 11, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
            FontFamily = (FontFamily)FindResource("Display"),
        }.Tap(t => t.SetResourceReference(TextBlock.ForegroundProperty, "Muted")));
        _stack.Children.Add(head);
        _stack.Children.Add(Separator());

        _content.Child = _stack;
        _content.Opacity = 0;
        _content.RenderTransform = _slide;

        var root = new Grid();
        root.Children.Add(new Border().Tap(b => b.SetResourceReference(Border.BackgroundProperty, "MenuTint")));
        root.Children.Add(new Border { IsHitTestVisible = false }.Tap(b => b.SetResourceReference(Border.BackgroundProperty, "Sheen")));
        root.Children.Add(_content);
        Content = root;

        SourceInitialized += (_, _) =>
        {
            if (!Glass.Apply(this)) ((Border)root.Children[0]).SetResourceReference(Border.BackgroundProperty, "TintSolid");
        };
        Deactivated += (_, _) => SafeClose();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) SafeClose(); };
    }

    // ================================================================= building

    public TrayMenu AddModes(IReadOnlyList<Mode> modes, Profile current, Action<Profile> chooseMode)
    {
        _stack.Children.Add(new TextBlock
        {
            Text = Loc.T("モード"), FontSize = 10.5, Margin = new Thickness(10, 8, 10, 4),
        }.Tap(t => t.SetResourceReference(TextBlock.ForegroundProperty, "Muted")));
        foreach (var m in modes)
        {
            bool on = m.Profile == current;
            var dot = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(m.Color), VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = m.Name, FontSize = 12.5, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
            var hint = new TextBlock { Text = m.Hint, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 1, 0, 0) };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var check = new TextBlock
            {
                Text = on ? "" : "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12,
                Foreground = new SolidColorBrush(m.Color), VerticalAlignment = VerticalAlignment.Center,
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(name, 1); Grid.SetColumn(hint, 2); Grid.SetColumn(check, 3);
            g.Children.Add(dot); g.Children.Add(name); g.Children.Add(hint); g.Children.Add(check);
            var selected = on ? new SolidColorBrush(Color.FromArgb(0x24, m.Color.R, m.Color.G, m.Color.B)) : null;
            _stack.Children.Add(Row(g, () => chooseMode(m.Profile), selected));
        }
        return this;
    }

    /// <param name="check">null = no check column; true/false = a check mark is shown / not shown</param>
    public TrayMenu AddItem(string glyph, string text, string? sub, Action action, bool danger = false, bool? check = null)
    {
        _stack.Children.Add(Row(IconText(glyph, text, sub, check), action, danger: danger));
        return this;
    }

    public TrayMenu AddSeparator()
    {
        _stack.Children.Add(Separator());
        return this;
    }

    // ================================================================= showing

    /// <summary>Show next to the tray at the cursor (physical screen pixels): above it, right edges near the cursor.</summary>
    public void ShowAt(PxPoint cursorPx)
    {
        var m = Prepare();
        var wa = WorkAreaDip(cursorPx, m);
        var c = m.Transform(new Point(cursorPx.X, cursorPx.Y));
        double w = ActualWidth, h = ActualHeight;
        Left = Math.Clamp(c.X - w + 16, wa.Left + 8, wa.Right - w - 8);
        Top = Math.Clamp(Math.Min(c.Y - h - 10, wa.Bottom - h - 10), wa.Top + 8, wa.Bottom - h - 8);
        Present();
    }

    /// <summary>
    /// Show attached to a button (its bounds in physical screen pixels): right-aligned with it, above it,
    /// or below it when there is no room above.
    /// </summary>
    public void ShowNear(Rect anchorPx)
    {
        var m = Prepare();
        var wa = WorkAreaDip(new PxPoint((int)anchorPx.X, (int)anchorPx.Y), m);
        var a = new Rect(m.Transform(anchorPx.TopLeft), m.Transform(anchorPx.BottomRight));
        double w = ActualWidth, h = ActualHeight;
        Left = Math.Clamp(a.Right - w, wa.Left + 8, wa.Right - w - 8);
        double top = a.Top - h - 6;
        if (top < wa.Top + 8) top = a.Bottom + 6;
        Top = Math.Clamp(top, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - h - 8));
        Present();
    }

    private Matrix Prepare()
    {
        Left = -32000; Top = -32000;
        Show();
        // SizeToContent over-sizes a WindowChrome window by the (removed) caption; size it to the content exactly
        var root = (FrameworkElement)Content;
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SizeToContent = SizeToContent.Manual;
        Width = Math.Ceiling(root.DesiredSize.Width);
        Height = Math.Ceiling(root.DesiredSize.Height);
        UpdateLayout();
        return PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
    }

    private static Rect WorkAreaDip(PxPoint px, Matrix m)
    {
        var waPx = Native.WorkAreaFromPoint(px);
        return new Rect(m.Transform(new Point(waPx.Left, waPx.Top)), m.Transform(new Point(waPx.Right, waPx.Bottom)));
    }

    private void Present()
    {
        Activate();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
    }

    private void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        Dispatcher.InvokeAsync(Close);
    }

    // ================================================================= rows

    private Border Separator() =>
        new Border { Height = 1, Margin = new Thickness(8, 4, 8, 4) }.Tap(b => b.SetResourceReference(Border.BackgroundProperty, "Hairline"));

    private FrameworkElement IconText(string glyph, string text, string? sub, bool? check)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Tag = "icon" };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(new TextBlock { Text = text, FontSize = 12.5 });
        if (sub != null)
            col.Children.Add(new TextBlock { Text = sub, FontSize = 10.5, Margin = new Thickness(0, 1, 0, 0) }
                .Tap(t => t.SetResourceReference(TextBlock.ForegroundProperty, "Muted")));
        Grid.SetColumn(col, 1);
        g.Children.Add(icon); g.Children.Add(col);
        if (check != null)
        {
            var mark = new TextBlock
            {
                Text = check == true ? "" : "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
            };
            mark.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            Grid.SetColumn(mark, 2);
            g.Children.Add(mark);
        }
        return g;
    }

    /// <summary>A hoverable menu row (a bare Button, so UI Automation can invoke it); the action runs after the menu has closed.</summary>
    private Button Row(FrameworkElement content, Action action, Brush? selected = null, bool danger = false)
    {
        var row = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 7),
            Background = selected ?? Brushes.Transparent, Child = content,
        };
        var button = CompactWidget.PlainButton(row);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var label = (content as Panel)?.Children.OfType<FrameworkElement>()
            .SelectMany(e => e is Panel p ? p.Children.OfType<TextBlock>() : e is TextBlock t ? new[] { t } : Enumerable.Empty<TextBlock>())
            .FirstOrDefault(t => !Equals(t.Tag, "icon") && t.Text.Length > 0 && t.Text[0] < '');
        if (label != null) System.Windows.Automation.AutomationProperties.SetName(button, label.Text);
        var icon = (content as Panel)?.Children.OfType<TextBlock>().FirstOrDefault(t => Equals(t.Tag, "icon"));
        row.MouseEnter += (_, _) =>
        {
            if (selected == null) row.SetResourceReference(Border.BackgroundProperty, "WashHover");
            if (danger && icon != null) icon.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        };
        row.MouseLeave += (_, _) =>
        {
            if (selected == null) row.Background = Brushes.Transparent;
            if (danger && icon != null) icon.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        };
        button.Click += (_, _) =>
        {
            SafeClose();
            Dispatcher.InvokeAsync(action);
        };
        return button;
    }
}

internal static class FluentExtensions
{
    public static T Tap<T>(this T o, Action<T> a) { a(o); return o; }
}
