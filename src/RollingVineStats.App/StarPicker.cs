using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RollingVineStats.App;

/// <summary>Five clickable stars. Clicking the current rating again clears it.</summary>
public sealed class StarPicker : StackPanel
{
    private readonly Button[] _buttons = new Button[5];
    private int? _value;

    public StarPicker()
    {
        Orientation = Orientation.Horizontal;
        for (var i = 0; i < 5; i++)
        {
            var star = i + 1;
            var b = new Button
            {
                Content = "☆", FontSize = 24, Padding = new Thickness(2, -4, 2, 0), Margin = new Thickness(0, 0, 2, 0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                ToolTip = $"{star} star{(star == 1 ? "" : "s")}",
            };
            b.Click += (_, _) => { Value = Value == star ? null : star; ValueChanged?.Invoke(this, EventArgs.Empty); };
            _buttons[i] = b;
            Children.Add(b);
        }
    }

    /// <summary>Raised when the user clicks a star (not when <see cref="Value"/> is set in code).</summary>
    public event EventHandler? ValueChanged;

    public int? Value
    {
        get => _value;
        set
        {
            _value = value;
            for (var i = 0; i < 5; i++) _buttons[i].Content = _value > i ? "★" : "☆";
        }
    }
}
