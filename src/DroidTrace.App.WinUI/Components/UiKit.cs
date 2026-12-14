namespace DroidTrace.App.WinUI.Components;

/// <summary>Fluent Design 2 基础构件与语义样式助手（全量使用 WinUI Theme token）。</summary>
public static class UiKit
{
    public const string MonoFont = "Cascadia Mono, Consolas";
    public const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";

    public static FontIconData GlyphData(string glyph, double size = 14) =>
        FontIcon(glyph, fontFamily: IconFont, fontSize: size);

    public static Element Glyph(string glyph, double size = 14) =>
        Icon(GlyphData(glyph, size));

    public static Element Badge(string text, ThemeRef bg, ThemeRef fg) =>
        Border(Caption(text).SemiBold().Foreground(fg))
            .Background(bg)
            .CornerRadius(4)
            .Padding(8, 4, 8, 4);

    public static Element StatusPill(string glyph, string text, ThemeRef bg, ThemeRef fg) =>
        Border(
            HStack(4,
                Glyph(glyph, 12).Foreground(fg).VAlign(VerticalAlignment.Center),
                Caption(text).SemiBold().Foreground(fg).VAlign(VerticalAlignment.Center)))
            .Background(bg)
            .CornerRadius(8)
            .Padding(8, 4, 8, 4);

    public static Element LevelChip(string level)
    {
        var (bg, fg) = level switch
        {
            "E" or "F" or "A" => (Theme.SystemCriticalBackground, Theme.SystemCritical),
            "W" => (Theme.SystemCautionBackground, Theme.SystemCaution),
            "I" => (Theme.SystemAttentionBackground, Theme.SystemAttention),
            _ => (Theme.SystemNeutralBackground, Theme.SecondaryText),
        };

        return Border(
            Caption(string.IsNullOrEmpty(level) ? "?" : level)
                .SemiBold()
                .Foreground(fg)
                .FontFamily(MonoFont)
                .HAlign(HorizontalAlignment.Center))
            .Background(bg)
            .CornerRadius(4)
            .Padding(4, 0, 4, 0)
            .Width(28);
    }

    public static ButtonElement DangerButton(Element content, Action onClick, string automationName) =>
        Button(content, onClick)
            .Resources(r => r
                .Set("ButtonBackground", Theme.SystemCritical)
                .Set("ButtonBackgroundPointerOver", Theme.SystemCritical)
                .Set("ButtonBackgroundPressed", Theme.SystemCritical)
                .Set("ButtonBackgroundDisabled", Theme.ControlFillDisabled)
                .Set("ButtonForeground", Theme.Ref("TextOnAccentFillColorPrimaryBrush"))
                .Set("ButtonForegroundPointerOver", Theme.Ref("TextOnAccentFillColorPrimaryBrush"))
                .Set("ButtonForegroundPressed", Theme.Ref("TextOnAccentFillColorSecondaryBrush"))
                .Set("ButtonBorderBrush", Theme.SystemCritical)
                .Set("ButtonBorderBrushPointerOver", Theme.SystemCritical)
                .Set("ButtonBorderBrushPressed", Theme.SystemCritical))
            .AutomationName(automationName);

    public static Element HorizontalDivider() =>
        Border(Empty()).Height(1).Background(Theme.DividerStroke);

    public static BorderElement PanelCard(Element content, double padding = 12) =>
        Border(content)
            .Background(Theme.CardBackground)
            .WithBorder(Theme.CardStroke, 1)
            .CornerRadius(8)
            .Padding(padding);

    public static TextBlockElement TabularText(TextBlockElement tb) =>
        tb.Set(t => Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular));
}
