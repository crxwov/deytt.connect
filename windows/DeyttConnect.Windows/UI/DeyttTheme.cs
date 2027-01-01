using Avalonia;
using Avalonia.Controls;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;

namespace DeyttConnect.Windows.UI;

internal static class DeyttTheme
{
    private sealed record Palette(
        Color Background, Color Header, Color Surface, Color Surface2, Color Text, Color Muted,
        Color Line, Color Accent, Color AccentHover, Color Selected, Color SelectedLine,
        Color Good, Color Warning, Color Error, Color MapSurface, Color MapLine,
        Color BlueSurface, Color SkySurface, Color MintSurface);

    private static readonly Palette Dark = new(
        Color.Parse("#050505"), Color.Parse("#101010"), Color.Parse("#101010"), Color.Parse("#171717"),
        Color.Parse("#F5F5F5"), Color.Parse("#A0A0A0"), Color.Parse("#2A2A2A"), Color.Parse("#A0A0A0"),
        Color.Parse("#474747"), Color.Parse("#202020"), Color.Parse("#646464"), Color.Parse("#39E8BD"),
        Color.Parse("#FFC76E"), Color.Parse("#FF8295"), Color.Parse("#050505"), Color.Parse("#2A2A2A"),
        Color.Parse("#202020"), Color.Parse("#171717"), Color.Parse("#17362F"));

    private static readonly Palette Legacy = new(
        Color.Parse("#080D17"), Color.Parse("#0B1220"), Color.Parse("#111A29"), Color.Parse("#162235"),
        Color.Parse("#F2F5FC"), Color.Parse("#B2BED1"), Color.Parse("#27364B"), Color.Parse("#6378F6"),
        Color.Parse("#4558D6"), Color.Parse("#192743"), Color.Parse("#354A71"), Color.Parse("#39E8BD"),
        Color.Parse("#FFC76E"), Color.Parse("#FF8295"), Color.Parse("#080D17"), Color.Parse("#27364B"),
        Color.Parse("#1B2942"), Color.Parse("#192743"), Color.Parse("#17362F"));

    private static readonly Palette Light = new(
        Color.Parse("#F5F5F5"), Colors.White, Colors.White, Color.Parse("#EEEEEE"),
        Color.Parse("#101010"), Color.Parse("#545454"), Color.Parse("#D9D9D9"), Color.Parse("#474747"),
        Color.Parse("#383838"), Color.Parse("#E5E5E5"), Color.Parse("#767676"), Color.Parse("#117A68"),
        Color.Parse("#986300"), Color.Parse("#B4233B"), Color.Parse("#F5F5F5"), Color.Parse("#D9D9D9"),
        Color.Parse("#E5E5E5"), Color.Parse("#EEEEEE"), Color.Parse("#E1F2ED"));

    private static readonly Palette MaterialDark = new(
        Color.Parse("#15131D"), Color.Parse("#15131D"), Color.Parse("#27232F"), Color.Parse("#332E40"),
        Color.Parse("#F3EDFC"), Color.Parse("#CCC3DB"), Color.Parse("#50485F"), Color.Parse("#CFBCFF"),
        Color.Parse("#B79EEB"), Color.Parse("#44365F"), Color.Parse("#CFBCFF"), Color.Parse("#8EE2C2"),
        Color.Parse("#F7C985"), Color.Parse("#FFB2C0"), Color.Parse("#332E40"), Color.Parse("#50485F"),
        Color.Parse("#44365F"), Color.Parse("#332E40"), Color.Parse("#173E35"));

    private static readonly Palette MaterialLight = new(
        Color.Parse("#F4EFFA"), Color.Parse("#F4EFFA"), Color.Parse("#FFFFFF"), Color.Parse("#EAE2F7"),
        Color.Parse("#282137"), Color.Parse("#60576D"), Color.Parse("#D6CDE4"), Color.Parse("#655096"),
        Color.Parse("#513D7F"), Color.Parse("#DED0FC"), Color.Parse("#655096"), Color.Parse("#196554"),
        Color.Parse("#805215"), Color.Parse("#A82D46"), Color.Parse("#EAE2F7"), Color.Parse("#D6CDE4"),
        Color.Parse("#DED0FC"), Color.Parse("#EAE2F7"), Color.Parse("#BDEEDD"));

    public static bool IsMaterial { get; set; }
    public static Color OnPrimary => IsMaterial && IsDark ? Color.Parse("#352359") : Colors.White;
    public static Color OnSelected => Text;
    private static Palette _palette = Dark;
    public static bool IsDark { get; private set; } = true;
    public static bool ReduceMotion { get; set; }
    public static void SetDark(bool isDark, bool useLegacy = false)
    {
        IsDark = isDark;
        _palette = IsMaterial ? (isDark ? MaterialDark : MaterialLight) : useLegacy ? Legacy : isDark ? Dark : Light;
    }

    public static Color Background => _palette.Background;
    public static Color Header => _palette.Header;
    public static Color Surface => _palette.Surface;
    public static Color Surface2 => _palette.Surface2;
    public static Color Line => _palette.Line;
    public static Color Text => _palette.Text;
    public static Color Muted => _palette.Muted;
    public static Color Blue => _palette.Accent;
    public static Color BlueDeep => _palette.AccentHover;
    public static Color Sky => _palette.Accent;
    public static Color Mint => _palette.Good;
    public static Color Coral => _palette.Error;
    public static Color Amber => _palette.Warning;
    public static Color MapSurface => _palette.MapSurface;
    public static Color MapLine => _palette.MapLine;
    public static Color Selected => _palette.Selected;
    public static Color SelectedLine => _palette.SelectedLine;
    public static Color BlueSurface => _palette.BlueSurface;
    public static Color SkySurface => _palette.SkySurface;
    public static Color MintSurface => _palette.MintSurface;
    public static Color DialogAccent => IsMaterial ? Blue : Color.Parse("#38BDF8");
    public static Color DialogActionTop => IsMaterial ? Blue : Color.Parse("#454545");
    public static Color DialogActionBottom => DialogActionTop;
    public static Color DialogSelected => IsMaterial ? Selected : IsDark ? Color.Parse("#2439E8BD") : Color.Parse("#24117A68");
    public static Color DialogSelectionLine => IsMaterial ? Blue : Color.FromArgb(125, Mint.R, Mint.G, Mint.B);
    public static Color DialogLine => IsMaterial ? Line : IsDark ? Color.Parse("#2EFFFFFF") : Color.Parse("#283B5877");
    public static Brush DialogSurface => Brush(Surface2);
    public static Brush DialogActionFill => Brush(DialogActionTop);

    public static FontFamily InterTight { get; } = new("fonts:DEYTT#Inter Tight");
    public static FontFamily Unbounded { get; } = new("fonts:DEYTT#Unbounded");
    public static FontFamily JetBrainsMono { get; } = new("fonts:DEYTT#JetBrains Mono");

    public static SolidColorBrush Brush(Color color) => new(color);

    public static TextBlock TextBlock(
        string value,
        double size = 16,
        Color? color = null,
        FontWeight? weight = null,
        FontFamily? family = null,
        bool wrap = true)
    {
        return CreateTextBlock(value.ToLowerInvariant(), size, color, weight, family, wrap);
    }

    public static TextBlock RawTextBlock(
        string value,
        double size = 16,
        Color? color = null,
        FontWeight? weight = null,
        FontFamily? family = null,
        bool wrap = true) => CreateTextBlock(value, size, color, weight, family, wrap);

    private static TextBlock CreateTextBlock(
        string value, double size, Color? color, FontWeight? weight, FontFamily? family, bool wrap)
    {
        return new TextBlock
        {
            Text = value,
            FontFamily = family ?? InterTight,
            FontSize = Math.Max(13, size),
            FontWeight = weight ?? FontWeight.Normal,
            Foreground = Brush(color ?? Text),
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
    }

    public static Border Card(
        Control child,
        Color? fill = null,
        Color? stroke = null,
        double radius = 22,
        Thickness? padding = null)
    {
        return new Border
        {
            Background = Brush(fill ?? Surface),
            BorderBrush = Brush(stroke ?? Line),
            BorderThickness = new Thickness(IsMaterial && stroke is null ? 0 : 1),
            CornerRadius = new CornerRadius(radius),
            Padding = padding ?? new Thickness(18),
            Child = child,
        };
    }

    public static Border DialogCard(Control child, double radius = 22, Thickness? padding = null)
    {
        return new Border
        {
            Background = Brush(Surface2),
            BorderBrush = Brush(Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(radius),
            Padding = padding ?? new Thickness(18),
            BoxShadow = new BoxShadows(new BoxShadow
            {
                Blur = 34,
                Spread = 1,
                OffsetY = 12,
                Color = Color.Parse(IsDark ? "#72000000" : "#22000000"),
            }),
            Child = child,
        };
    }

    public static Border DialogPrimaryButton(Control label, Action onClick)
    {
        label.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        if (label is TextBlock text)
        {
            text.TextAlignment = TextAlignment.Center;
            text.Foreground = Brush(IsMaterial ? OnPrimary : Text);
        }
        var button = new Button
        {
            Content = label,
            Background = Brush(Colors.Transparent),
            BorderBrush = Brush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(24),
            Padding = new Thickness(16, 0),
            MinHeight = 48,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            FocusAdorner = null,
        };
        button.Classes.Add("deytt-button");
        button.Click += (_, _) => onClick();
        var surface = new Border
        {
            MinHeight = 48,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(24),
            ClipToBounds = true,
            Child = button,
        };
        StyleDialogPrimarySurface(surface);
        button.PointerEntered += (_, _) => surface.Opacity = 0.92;
        button.PointerExited += (_, _) => surface.Opacity = 1;
        button.PointerPressed += (_, _) => surface.Opacity = 0.84;
        button.PointerReleased += (_, _) => surface.Opacity = button.IsPointerOver ? 0.92 : 1;
        return surface;
    }

    public static void StyleDialogPrimarySurface(Border surface)
    {
        if (IsMaterial)
        {
            surface.Background = DialogActionFill;
            surface.BorderThickness = new Thickness(0);
            surface.BoxShadow = default;
            return;
        }
        surface.Background = Brush(Surface2);
        surface.BorderBrush = Brush(SelectedLine);
        surface.BorderThickness = new Thickness(1);
        surface.BoxShadow = new BoxShadows(new BoxShadow
        {
            Blur = 18,
            OffsetY = 5,
            Color = Color.Parse(IsDark ? "#4D040A14" : "#20000000"),
        });
    }

    public static Border DialogPanel(Control child, double radius = 16, Thickness? padding = null) => new()
    {
        Child = child,
        Background = DialogSurface,
        BorderBrush = Brush(DialogLine),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(radius),
        Padding = padding ?? new Thickness(16),
    };

    public static void StyleDialogButton(Button button, bool primary = false)
    {
        button.Classes.Add("deytt-button");
        button.FontFamily = InterTight;
        button.FontSize = 14;
        button.FontWeight = FontWeight.SemiBold;
        button.MinHeight = 40;
        button.Padding = new Thickness(IsMaterial ? 16 : 14, 8);
        button.CornerRadius = new CornerRadius(IsMaterial ? 20 : 12);
        button.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        button.Background = primary ? DialogActionFill : DialogSurface;
        button.Foreground = Brush(primary ? OnPrimary : Text);
        button.BorderBrush = Brush(DialogLine);
        button.BorderThickness = new Thickness(1);
    }

    public static void StyleDialogInput(TextBox input)
    {
        input.Classes.Add("glass-input");
        input.FontFamily = InterTight;
        input.FontSize = 14;
        input.MinHeight = 42;
        input.Padding = new Thickness(14, 10);
        input.CornerRadius = new CornerRadius(12);
        input.Background = DialogSurface;
        input.Foreground = Brush(Text);
        input.BorderBrush = Brush(DialogLine);
        input.BorderThickness = new Thickness(1);
        input.SelectionBrush = Brush(DialogSelectionLine);
        input.CaretBrush = Brush(DialogAccent);
    }

    public static Button DialogChoice(Control labels, bool selected, Action onClick)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
        row.Children.Add(labels);
        var mark = TextBlock(selected ? "✓" : "○", 18, selected ? (IsMaterial ? Blue : Mint) : Muted, FontWeight.SemiBold, wrap: false);
        Grid.SetColumn(mark, 1);
        row.Children.Add(mark);
        var surface = DialogPanel(row, padding: new Thickness(18, 16));
        if (selected)
        {
            surface.Background = Brush(DialogSelected);
            surface.BorderBrush = Brush(DialogSelectionLine);
        }
        var button = Action(surface, onClick);
        button.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        button.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
        button.VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
        return button;
    }

    public static Button Action(Control child, Action onClick)
    {
        var button = new Button
        {
            Content = child,
            Background = Brush(Colors.Transparent),
            BorderBrush = Brush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(0),
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        button.Classes.Add("deytt-button");
        var scale = new ScaleTransform(1, 1)
        {
            Transitions = new Transitions
            {
                new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(140), Easing = new CubicEaseOut() },
                new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = TimeSpan.FromMilliseconds(140), Easing = new CubicEaseOut() },
            },
        };
        button.RenderTransform = scale;
        void SetScale(double value) => scale.ScaleX = scale.ScaleY = ReduceMotion ? 1 : value;
        button.PointerEntered += (_, _) => SetScale(1.012);
        button.PointerExited += (_, _) => SetScale(1);
        button.PointerPressed += (_, _) => SetScale(.975);
        button.PointerReleased += (_, _) => SetScale(button.IsPointerOver ? 1.012 : 1);
        button.PointerCaptureLost += (_, _) => SetScale(button.IsPointerOver ? 1.012 : 1);
        button.Click += (_, _) => onClick();
        return button;
    }

    public static Border PrimaryButton(string label, Action onClick)
    {
        var labelText = TextBlock(label, 18, OnPrimary, FontWeight.SemiBold, wrap: false);
        labelText.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        labelText.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        labelText.TextAlignment = TextAlignment.Center;
        var button = Action(
            labelText,
            onClick);
        button.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        button.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        return new Border
        {
            MinHeight = 48,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            Background = Brush(IsMaterial ? Blue : BlueDeep),
            CornerRadius = new CornerRadius(IsMaterial ? 24 : 12),
            Child = button,
        };
    }

    public static Border IconTile(string glyph, double size = 56, Color? color = null)
    {
        var icon = TextBlock(glyph, size <= 44 ? 18 : 22,
            color ?? Sky, FontWeight.SemiBold, JetBrainsMono, wrap: false);
        icon.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        icon.TextAlignment = TextAlignment.Center;
        return new Border
        {
            Width = size,
            Height = size,
            Background = Brush(Surface2),
            BorderBrush = Brush(Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(17),
            Child = icon,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
    }

    public static Border Spacer(double height) => new() { Height = height };

    public static TextBlock SectionLabel(string label) => TextBlock(
        label.ToLowerInvariant(), 11, Muted, FontWeight.SemiBold, JetBrainsMono, wrap: false);

    public static Border Hairline(double left = 0) => new()
    {
        Height = 1,
        Margin = new Thickness(left, 0, 0, 0),
        Background = Brush(Line),
    };
}
