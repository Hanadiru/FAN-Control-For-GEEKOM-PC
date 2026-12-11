using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FanControl;

/// <summary>Temperature → duty curve with draggable points.</summary>
internal sealed class CurveEditor : Canvas
{
    private const int TMin = 30, TMax = 100;
    private const double PadL = 30, PadR = 16, PadT = 8, PadB = 20;

    private readonly Path _area = new() { IsHitTestVisible = false };
    private readonly Polyline _line = new() { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
    private readonly Line _marker = new() { StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 3 }, IsHitTestVisible = false };
    private readonly Ellipse _markerDot = new() { Width = 9, Height = 9, IsHitTestVisible = false };
    private readonly Border _tag = new() { CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2, 6, 2), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TextBlock _tagText = new() { FontSize = 11 };
    private readonly TextBlock _empty = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Width = 260, TextAlignment = TextAlignment.Center };
    private readonly List<Ellipse> _handles = new();
    private readonly List<UIElement> _gridVisuals = new();

    private List<CurvePoint> _points = new();
    private int _dragIndex = -1;
    private int? _currentTemp;
    private bool _editable;

    /// <summary>Raised while dragging (live) and once more on release with final=true.</summary>
    public event Action<List<CurvePoint>, bool>? CurveEdited;

    public CurveEditor()
    {
        Height = 150;
        ClipToBounds = true;
        Background = Brushes.Transparent;
        var accent = new Color { A = 0xFF, R = 0xF2, G = 0x9B, B = 0x6C };

        _area.SetResourceReference(Shape.FillProperty, "ModeBrush");
        _area.Opacity = 0.13;
        _line.SetResourceReference(Shape.StrokeProperty, "ModeBrush");
        _marker.Stroke = new SolidColorBrush(accent);
        _markerDot.Fill = new SolidColorBrush(accent);
        _tag.SetResourceReference(Border.BackgroundProperty, "Popup");
        _tag.SetResourceReference(Border.BorderBrushProperty, "Hairline");
        _tag.BorderThickness = new Thickness(1);
        _tag.Child = _tagText;
        _tagText.FontFamily = (FontFamily)Application.Current.Resources["Display"];
        _tagText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "Faint");

        SizeChanged += (_, _) => Rebuild();
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        LostMouseCapture += (_, _) => EndDrag();
    }

    private double PlotW => Math.Max(10, ActualWidth - PadL - PadR);
    private double PlotH => Math.Max(10, ActualHeight - PadT - PadB);
    private double X(double t) => PadL + (Math.Clamp(t, TMin, TMax) - TMin) / (TMax - TMin) * PlotW;
    private double Y(double d) => PadT + (1 - Math.Clamp(d, 0, 100) / 100) * PlotH;

    public void SetCurve(IEnumerable<CurvePoint>? points, bool editable, string? emptyText = null)
    {
        _editable = editable;
        _points = points?.Select(p => p.Clone()).OrderBy(p => p.Temp).ToList() ?? new();
        _empty.Text = emptyText ?? "";
        if (_dragIndex < 0) Rebuild();
    }

    public void SetCurrentTemp(int? t)
    {
        if (_currentTemp == t) return;
        _currentTemp = t;
        UpdateMarker();
    }

    private void Rebuild()
    {
        Children.Clear();
        _handles.Clear();
        _gridVisuals.Clear();
        if (ActualWidth <= 0) return;

        var font = (FontFamily)Application.Current.Resources["Display"];
        Line Hair(double x1, double y1, double x2, double y2)
        {
            var l = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, StrokeThickness = 1 };
            l.SetResourceReference(Shape.StrokeProperty, "GridLine");
            return l;
        }
        TextBlock Label(string text)
        {
            var tb = new TextBlock { Text = text, FontSize = 10, FontFamily = font };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
            return tb;
        }
        for (int d = 0; d <= 100; d += 25)
        {
            Children.Add(Hair(PadL, Y(d), PadL + PlotW, Y(d)));
            var tb = Label($"{d}");
            SetLeft(tb, 2); SetTop(tb, Y(d) - 7);
            Children.Add(tb);
        }
        for (int t = 40; t <= 100; t += 10)
        {
            Children.Add(Hair(X(t), PadT, X(t), PadT + PlotH));
            var tb = Label($"{t}°");
            SetLeft(tb, X(t) - 9); SetTop(tb, PadT + PlotH + 4);
            Children.Add(tb);
        }

        if (_points.Count == 0)
        {
            SetLeft(_empty, (ActualWidth - _empty.Width) / 2);
            SetTop(_empty, ActualHeight / 2 - 20);
            Children.Add(_empty);
            Children.Add(_marker); Children.Add(_markerDot);
            UpdateMarker();
            return;
        }

        Children.Add(_area);
        Children.Add(_line);
        Children.Add(_marker);
        Children.Add(_markerDot);

        for (int i = 0; i < _points.Count; i++)
        {
            var h = new Ellipse
            {
                Width = 13, Height = 13, StrokeThickness = 2, Cursor = _editable ? Cursors.SizeAll : Cursors.Arrow,
                Tag = i,
            };
            h.SetResourceReference(Shape.FillProperty, "HandleFill");
            h.SetResourceReference(Shape.StrokeProperty, "ModeBrush");
            if (_editable) h.MouseLeftButtonDown += OnHandleDown;
            _handles.Add(h);
            Children.Add(h);
        }
        Children.Add(_tag);
        Layout();
        UpdateMarker();
    }

    private void Layout()
    {
        var pts = new PointCollection { new(PadL, Y(_points[0].Duty)) };
        foreach (var p in _points) pts.Add(new Point(X(p.Temp), Y(p.Duty)));
        pts.Add(new Point(PadL + PlotW, Y(_points[^1].Duty)));
        _line.Points = pts;

        var fig = new PathFigure { StartPoint = new Point(PadL, PadT + PlotH), IsClosed = true };
        foreach (var p in pts) fig.Segments.Add(new LineSegment(p, false));
        fig.Segments.Add(new LineSegment(new Point(PadL + PlotW, PadT + PlotH), false));
        _area.Data = new PathGeometry(new[] { fig });

        for (int i = 0; i < _handles.Count; i++)
        {
            SetLeft(_handles[i], X(_points[i].Temp) - 6.5);
            SetTop(_handles[i], Y(_points[i].Duty) - 6.5);
        }
    }

    private void UpdateMarker()
    {
        bool show = _currentTemp.HasValue && ActualWidth > 0;
        _marker.Visibility = _markerDot.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        double x = X(_currentTemp!.Value);
        _marker.X1 = _marker.X2 = x;
        _marker.Y1 = PadT; _marker.Y2 = PadT + PlotH;
        if (_points.Count > 0)
        {
            int duty = FanService.EvaluateCurve(_points, _currentTemp.Value);
            SetLeft(_markerDot, x - 4.5); SetTop(_markerDot, Y(duty) - 4.5);
            _markerDot.Visibility = Visibility.Visible;
        }
        else _markerDot.Visibility = Visibility.Collapsed;
    }

    private void OnHandleDown(object sender, MouseButtonEventArgs e)
    {
        _dragIndex = (int)((FrameworkElement)sender).Tag;
        CaptureMouse();
        ShowTag();
        e.Handled = true; // don't start a window drag
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragIndex < 0) return;
        var pos = e.GetPosition(this);
        int lo = _dragIndex == 0 ? TMin : _points[_dragIndex - 1].Temp + 1;
        int hi = _dragIndex == _points.Count - 1 ? TMax : _points[_dragIndex + 1].Temp - 1;
        int temp = (int)Math.Round(TMin + (pos.X - PadL) / PlotW * (TMax - TMin));
        int duty = (int)Math.Round((1 - (pos.Y - PadT) / PlotH) * 100);
        _points[_dragIndex].Temp = Math.Clamp(temp, lo, Math.Max(lo, hi));
        _points[_dragIndex].Duty = Math.Clamp(duty, 0, 100);
        Layout();
        UpdateMarker();
        ShowTag();
        CurveEdited?.Invoke(_points.Select(p => p.Clone()).ToList(), false);
    }

    private void ShowTag()
    {
        var p = _points[_dragIndex];
        _tagText.Text = $"{p.Temp}°C  ·  {p.Duty}%";
        _tag.Visibility = Visibility.Visible;
        _tag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double x = Math.Clamp(X(p.Temp) - _tag.DesiredSize.Width / 2, PadL, PadL + PlotW - _tag.DesiredSize.Width);
        double y = Y(p.Duty) - 30;
        if (y < 0) y = Y(p.Duty) + 12;
        SetLeft(_tag, x); SetTop(_tag, y);
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragIndex >= 0) ReleaseMouseCapture();
    }

    private void EndDrag()
    {
        if (_dragIndex < 0) return;
        _dragIndex = -1;
        _tag.Visibility = Visibility.Collapsed;
        CurveEdited?.Invoke(_points.Select(p => p.Clone()).ToList(), true);
    }
}
