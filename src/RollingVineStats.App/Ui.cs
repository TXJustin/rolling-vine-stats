using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RollingVineStats.Core;

namespace RollingVineStats.App;

/// <summary>Small helpers for building the colored stat tiles.</summary>
internal static class Ui
{
    private static SolidColorBrush B(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    // Tinted backgrounds with dark text read well in both light and dark Windows themes.
    private static readonly (Brush Back, Brush Fore, Brush Edge, string Word)[] Palette =
    [
        (B("#F8D7DA"), B("#6E1A22"), B("#C2414E"), "Below minimum"),
        (B("#FFF0C2"), B("#5C4400"), B("#C99A06"), "Cutting it close"),
        (B("#D3EBDD"), B("#0E4A2C"), B("#2E8B57"), "Comfortable"),
    ];

    public static Border Tile(string label, string value, string caption, Rating? rating = null, double width = 200, string? tier = null)
    {
        var p = rating is null ? default : Palette[(int)rating.Value];
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeights.SemiBold, Opacity = 0.85 });
        if (tier is not null)
            stack.Children.Add(new TextBlock { Text = tier, FontSize = 12, FontStyle = FontStyles.Italic, Opacity = 0.75 });
        stack.Children.Add(new TextBlock { Text = value, FontSize = 34, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 2, 0, 2) });
        if (rating is not null)
            stack.Children.Add(new TextBlock { Text = p.Word, FontSize = 12, FontWeight = FontWeights.SemiBold });
        if (caption.Length > 0)
            stack.Children.Add(new TextBlock { Text = caption, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });

        var border = new Border
        {
            Child = stack,
            Width = width,
            Padding = new Thickness(14, 10, 14, 12),
            Margin = new Thickness(0, 0, 12, 12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(rating is null ? 1 : 0, 1, 1, 1),
        };
        if (rating is null)
        {
            border.SetResourceReference(Border.BorderBrushProperty, SystemColors.ControlLightBrushKey);
            border.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        }
        else
        {
            border.Background = p.Back;
            border.BorderBrush = p.Edge;
            border.BorderThickness = new Thickness(5, 1, 1, 1);
            foreach (var tb in stack.Children.OfType<TextBlock>()) tb.Foreground = p.Fore;
        }
        return border;
    }

    /// <summary>A round version of <see cref="Tile"/>, used for projected (not current) numbers.</summary>
    public static Border Circle(string label, string value, string caption, Rating? rating = null, double size = 190, string? tier = null)
    {
        var p = rating is null ? default : Palette[(int)rating.Value];
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = size * 0.74 };
        TextBlock T(string text, double fontSize, FontWeight weight, double opacity = 1) => new()
        {
            Text = text, FontSize = fontSize, FontWeight = weight, Opacity = opacity,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
        };
        stack.Children.Add(T(label, 13, FontWeights.SemiBold, 0.85));
        if (tier is not null) { var t = T(tier, 11, FontWeights.Normal, 0.75); t.FontStyle = FontStyles.Italic; stack.Children.Add(t); }
        stack.Children.Add(T(value, 30, FontWeights.Bold));
        if (rating is not null) stack.Children.Add(T(p.Word, 12, FontWeights.SemiBold));
        if (caption.Length > 0) stack.Children.Add(T(caption, 11, FontWeights.Normal, 0.75));

        var border = new Border
        {
            Child = stack, Width = size, Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Margin = new Thickness(0, 0, 16, 12),
            BorderThickness = new Thickness(rating is null ? 1.5 : 4),
        };
        if (rating is null)
        {
            border.SetResourceReference(Border.BorderBrushProperty, SystemColors.ControlLightBrushKey);
            border.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        }
        else
        {
            border.Background = p.Back;
            border.BorderBrush = p.Edge;
            foreach (var tb in stack.Children.OfType<TextBlock>()) tb.Foreground = p.Fore;
        }
        return border;
    }

    public static TextBlock Heading(string text, double top = 8) =>
        new() { Text = text, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 8) };

    public static string Pct(double? p) => StatsCalculator.FormatPercent(p);

}
