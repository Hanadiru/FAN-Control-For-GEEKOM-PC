using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FanControl;

/// <summary>‹ value › picker — a compact replacement for ComboBox / NumericUpDown in the glass theme.</summary>
internal sealed class Stepper : Grid
{
    private readonly Func<IReadOnlyList<string>> _labels;
    private IReadOnlyList<string> _options;
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, FontSize = 13 };
    private int _index;

    public event Action<int>? IndexChanged;

    /// <param name="options">Labels (Japanese source text; shown through Loc.T).</param>
    public Stepper(IReadOnlyList<string> options, int index, double width = 150) : this(() => options, index, width) { }

    /// <param name="labels">Builds the labels; called again when the UI language changes.</param>
    public Stepper(Func<IReadOnlyList<string>> labels, int index, double width = 150)
    {
        _labels = labels;
        _options = labels();
        Loc.Changed += () => { _options = _labels(); Index = _index; };
        Width = width;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var style = (Style)Application.Current.Resources["IconButton"];
        var prev = new Button { Content = "", Style = style, Width = 24 };
        var next = new Button { Content = "", Style = style, Width = 24 };
        SetColumn(next, 2);
        SetColumn(_text, 1);
        _text.FontFamily = (FontFamily)Application.Current.Resources["Display"];
        Children.Add(prev); Children.Add(_text); Children.Add(next);

        prev.Click += (_, _) => Move(-1);
        next.Click += (_, _) => Move(+1);
        Index = index;
    }

    public int Index
    {
        get => _index;
        set { _index = Math.Clamp(value, 0, _options.Count - 1); _text.Text = Loc.T(_options[_index]); }
    }

    private void Move(int d)
    {
        int n = Math.Clamp(_index + d, 0, _options.Count - 1);
        if (n == _index) return;
        Index = n;
        IndexChanged?.Invoke(n);
    }
}
