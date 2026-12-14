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

    /// <summary>
    /// A round version of <see cref="Tile"/>, used for projected (not current) numbers. With a
    /// <paramref name="warning"/>, it's drawn as a starburst with the warning on top.
    /// </summary>
    public static FrameworkElement Circle(string label, string value, string caption, Rating? rating = null, double size = 190,
        string? tier = null, string? warning = null)
    {
        var p = rating is null ? default : Palette[(int)rating.Value];
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = size * 0.74 };
        TextBlock T(string text, double fontSize, FontWeight weight, double opacity = 1) => new()
        {
            Text = text, FontSize = fontSize, FontWeight = weight, Opacity = opacity,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
        };
        if (warning is not null) stack.Children.Add(T(warning, 11.5, FontWeights.Bold));
        stack.Children.Add(T(label, 13, FontWeights.SemiBold, 0.85));
        if (tier is not null) { var t = T(tier, 11, FontWeights.Normal, 0.75); t.FontStyle = FontStyles.Italic; stack.Children.Add(t); }
        stack.Children.Add(T(value, 30, FontWeights.Bold));
        if (rating is not null) stack.Children.Add(T(p.Word, 12, FontWeights.SemiBold));
        if (caption.Length > 0) stack.Children.Add(T(caption, 11, FontWeights.Normal, 0.75));

        if (warning is not null)
        {
            if (rating is not null) foreach (var tb in stack.Children.OfType<TextBlock>()) tb.Foreground = p.Fore;
            var big = size + 30; // the points take room, so the burst is a little bigger than a circle
            return new Grid
            {
                Width = big, Height = big, Margin = new Thickness(-15, -15, 1, -3),
                Children =
                {
                    new System.Windows.Shapes.Path
                    {
                        Data = Burst(big / 2, points: 22, inner: 0.86),
                        Fill = rating is null ? Brushes.Transparent : p.Back,
                        Stroke = rating is null ? Brushes.Gray : p.Edge,
                        StrokeThickness = 3.5, StrokeLineJoin = PenLineJoin.Round,
                    },
                    stack,
                },
            };
        }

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

    /// <summary>A star with many short points, centered in a square of side 2 × <paramref name="radius"/>.</summary>
    private static Geometry Burst(double radius, int points, double inner)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            var outer = radius - 2;
            for (var i = 0; i < points * 2; i++)
            {
                var r = i % 2 == 0 ? outer : outer * inner;
                var a = Math.PI * i / points - Math.PI / 2;
                var pt = new Point(radius + r * Math.Cos(a), radius + r * Math.Sin(a));
                if (i == 0) ctx.BeginFigure(pt, isFilled: true, isClosed: true);
                else ctx.LineTo(pt, isStroked: true, isSmoothJoin: true);
            }
        }
        g.Freeze();
        return g;
    }

    public static TextBlock Heading(string text, double top = 8) =>
        new() { Text = text, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 8) };

    public static string Pct(double? p) => StatsCalculator.FormatPercent(p);

}
