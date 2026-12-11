using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FanControl;

/// <summary>270° arc gauge with a slowly spinning blade watermark behind the RPM readout.</summary>
internal sealed class FanGauge : StackPanel
{
    private const double Dim = 148, Stroke = 6, Radius = (Dim - Stroke) / 2 - 4;
    private const double StartAngle = 135, Sweep = 270;

    private readonly Path _value = new() { StrokeThickness = Stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    private readonly RotateTransform _spin = new();
    private readonly Path _blades;
    private readonly TextBlock _rpm = new() { Text = "----", FontSize = 32, FontWeight = FontWeights.Light, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _duty = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _sub = new() { FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };

    private double _shownFraction, _targetFraction, _rpmValue, _maxRpm = 5000;

    public FanGauge(string name)
    {
        var display = (FontFamily)Application.Current.Resources["Display"];
        T Res<T>(T e, DependencyProperty p, string key) where T : FrameworkElement { e.SetResourceReference(p, key); return e; }
        _rpm.FontFamily = display;
        _duty.FontFamily = display;
        _sub.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
        _value.SetResourceReference(Shape.StrokeProperty, "ModeBrush");

        var dial = new Grid { Width = Dim, Height = Dim };

        var track = Res(new Path
        {
            StrokeThickness = Stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Data = Arc(1.0),
        }, Shape.StrokeProperty, "Track");
        // fine ticks every 10 %
        var ticks = Res(new Path { StrokeThickness = 1 }, Shape.StrokeProperty, "Tick");
        var tg = new GeometryGroup();
        for (int i = 0; i <= 10; i++)
        {
            double a = (StartAngle + Sweep * i / 10.0) * Math.PI / 180;
            double r1 = Radius - 9, r2 = Radius - (i % 5 == 0 ? 14 : 12);
            tg.Children.Add(new LineGeometry(
                new Point(Dim / 2 + r1 * Math.Cos(a), Dim / 2 + r1 * Math.Sin(a)),
                new Point(Dim / 2 + r2 * Math.Cos(a), Dim / 2 + r2 * Math.Sin(a))));
        }
        ticks.Data = tg;

        _blades = new Path
        {
            Data = BladeGeometry(),
            Width = 84, Height = 84, Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = _spin,
        };

        _blades.SetResourceReference(Shape.FillProperty, "Ghost");

        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        center.Children.Add(_rpm);
        center.Children.Add(Res(new TextBlock
        {
            Text = "RPM", FontFamily = display, FontSize = 10, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -2, 0, 0),
        }, TextBlock.ForegroundProperty, "Muted"));

        dial.Children.Add(_blades);
        dial.Children.Add(track);
        dial.Children.Add(ticks);
        dial.Children.Add(_value);
        dial.Children.Add(center);
        Children.Add(dial);

        var label = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -10, 0, 0) };
        label.Children.Add(Res(new TextBlock { Text = name, FontFamily = display, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 0) },
                               TextBlock.ForegroundProperty, "Muted"));
        _duty.SetResourceReference(TextBlock.ForegroundProperty, "ModeBrush");
        label.Children.Add(_duty);
        Children.Add(label);
        Children.Add(_sub);
    }

    private static Geometry Arc(double fraction)
    {
        fraction = Math.Clamp(fraction, 0, 0.9999);
        if (fraction <= 0.001) return Geometry.Empty;
        double c = Dim / 2;
        Point P(double deg) => new(c + Radius * Math.Cos(deg * Math.PI / 180), c + Radius * Math.Sin(deg * Math.PI / 180));
        double end = StartAngle + Sweep * fraction;
        var fig = new PathFigure { StartPoint = P(StartAngle), IsClosed = false };
        fig.Segments.Add(new ArcSegment(P(end), new Size(Radius, Radius), 0, Sweep * fraction > 180, SweepDirection.Clockwise, true));
        var g = new PathGeometry(new[] { fig });
        g.Freeze();
        return g;
    }

    internal static Geometry BladeGeometry()
    {
        var blade = Geometry.Parse("M 0,0 C 8,-10 26,-22 40,-14 C 34,-6 18,0 0,0 Z");
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (int i = 0; i < 5; i++)
        {
            var b = blade.Clone();
            b.Transform = new RotateTransform(i * 72);
            group.Children.Add(b);
        }
        group.Children.Add(new EllipseGeometry(new Point(0, 0), 7, 7));
        group.Freeze();
        return group;
    }

    /// <param name="duty">duty this app requests (null = EC auto)</param>
    public void Update(int? rpm, int? target, int? duty, int? ecFlag, int? ecDuty)
    {
        _rpmValue = rpm ?? 0;
        if (_rpmValue > _maxRpm * 0.98) _maxRpm = Math.Ceiling(_rpmValue * 1.1 / 500) * 500;
        _targetFraction = _rpmValue / _maxRpm;
        _rpm.Text = rpm?.ToString() ?? "----";

        _duty.Text = duty.HasValue ? $"{duty}%" : ecFlag == 1 && ecDuty.HasValue ? $"{ecDuty}%" : "AUTO";
        _sub.Text = target.HasValue && target > 0 ? Loc.F("目標 {0}", target) : " ";
    }

    public void Clear()
    {
        _rpmValue = 0; _targetFraction = 0;
        _rpm.Text = "----"; _duty.Text = ""; _sub.Text = " ";
    }

    /// <summary>Per-frame animation: ease the arc and spin the blades proportionally to RPM.</summary>
    public void Tick(double dt)
    {
        double k = 1 - Math.Exp(-dt * 6);
        double next = _shownFraction + (_targetFraction - _shownFraction) * k;
        if (Math.Abs(next - _shownFraction) > 0.0005 || _value.Data == null)
        {
            _shownFraction = next;
            _value.Data = Arc(_shownFraction);
        }
        // 3000 rpm -> one visual turn every ~1.3 s (slowed so it reads as motion, not strobe)
        _spin.Angle = (_spin.Angle + _rpmValue * 0.09 * dt) % 360;
    }
}
