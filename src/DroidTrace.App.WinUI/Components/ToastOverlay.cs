using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Components;

/// <summary>全局右上角悬浮 Toast 通知层：完全脱离主布局流，避免任何页面或弹窗抖动。</summary>
public static class ToastOverlay
{
    public static Element? Render(IReadOnlyList<ToastItem> toasts, Action<long> onDismiss)
    {
        if (toasts.Count == 0)
            return null;

        var cards = toasts
            .Select(t => RenderCard(t, onDismiss))
            .ToArray();

        return VStack(8, cards)
            .HAlign(HorizontalAlignment.Right)
            .VAlign(VerticalAlignment.Top)
            .Margin(0, 52, 16, 0)
            .Grid(row: 0);
    }

    private static Element RenderCard(ToastItem toast, Action<long> onDismiss)
    {
        var (glyph, accent) = toast.Kind switch
        {
            ToastKind.Success => ("\uE73E", Theme.SystemSuccess),
            ToastKind.Warning => ("\uE7BA", Theme.SystemCaution),
            ToastKind.Error => ("\uEA39", Theme.SystemCritical),
            _ => ("\uE946", Theme.SystemAttention),
        };

        var content = Grid(
            columns: [GridSize.Auto, GridSize.Auto, GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            Border(Empty())
                .Width(3)
                .CornerRadius(2)
                .Background(accent)
                .VAlign(VerticalAlignment.Stretch)
                .Grid(column: 0),
            UiKit.Glyph(glyph, 16)
                .Foreground(accent)
                .VAlign(VerticalAlignment.Top)
                .Margin(0, 2, 0, 0)
                .Grid(column: 1),
            VStack(2,
                BodyStrong(toast.Title)
                    .TextTrimming(TextTrimming.CharacterEllipsis),
                Caption(toast.Message)
                    .Foreground(Theme.SecondaryText)
                    .TextWrapping(TextWrapping.WrapWholeWords))
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 2),
            Button(UiKit.Glyph("\uE711", 11), () => onDismiss(toast.Id))
                .SubtleButton()
                .Padding(6, 4, 6, 4)
                .VAlign(VerticalAlignment.Top)
                .AutomationName($"关闭通知：{toast.Title}")
                .Grid(column: 3))
            .Set(g => g.ColumnSpacing = 10);

        return Border(content)
            .Background(Theme.Ref("AcrylicBackgroundFillColorDefaultBrush"))
            .WithBorder(Theme.Ref("SurfaceStrokeColorFlyoutBrush"), 1)
            .CornerRadius(8)
            .Padding(12, 10, 8, 10)
            .MinWidth(280)
            .MaxWidth(380)
            .Translation(0, 0, 32)
            .Set(b =>
            {
                b.Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow();
                b.BackgroundSizing = BackgroundSizing.InnerBorderEdge;
            })
            .WithKey($"toast_{toast.Id}");
    }
}
