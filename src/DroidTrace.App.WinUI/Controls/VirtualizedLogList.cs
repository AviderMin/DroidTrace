using DroidTrace.App.WinUI.Components;
using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Controls;

/// <summary>基于固定行高 VirtualList (ItemsRepeater) 的高性能虚拟化 Logcat 列表，筛选切换零卡顿。</summary>
public static class VirtualizedLogList
{
    public static Element LogList(IReadOnlyList<LogRow> rows) =>
        VirtualList(
                itemCount: rows.Count,
                renderItem: i => i >= 0 && i < rows.Count ? BuildRow(rows[i]) : Empty(),
                getItemKey: i => i >= 0 && i < rows.Count ? rows[i].Seq.ToString() : i.ToString(),
                itemHeight: 28,
                spacing: 2)
            .HAlign(HorizontalAlignment.Stretch)
            .VAlign(VerticalAlignment.Stretch);

    private static Element BuildRow(LogRow r)
    {
        var isCritical = r.Level is "E" or "F" or "A";
        var isWarning = r.Level == "W";

        var messageText = Caption(r.Message)
            .FontFamily(UiKit.MonoFont)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .VAlign(VerticalAlignment.Center);

        if (isCritical)
            messageText = messageText.Foreground(Theme.SystemCritical);
        else if (isWarning)
            messageText = messageText.Foreground(Theme.SystemCaution);

        var rowGrid = Grid(
            columns: [GridSize.Px(88), GridSize.Px(36), GridSize.Px(148), GridSize.Star()],
            rows: [GridSize.Auto],
            Caption(r.Time)
                .Foreground(Theme.SecondaryText)
                .FontFamily(UiKit.MonoFont)
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 0),
            UiKit.LevelChip(r.Level)
                .HAlign(HorizontalAlignment.Center)
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 1),
            Caption(string.IsNullOrEmpty(r.Tag) ? "—" : r.Tag)
                .SemiBold()
                .FontFamily(UiKit.MonoFont)
                .TextTrimming(TextTrimming.CharacterEllipsis)
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 2),
            messageText.Grid(column: 3))
            .Set(g => g.ColumnSpacing = 8);

        var border = Border(rowGrid)
            .CornerRadius(4)
            .Padding(8, 4, 8, 4)
            .Height(28);

        if (isCritical)
            border = border.Background(Theme.SystemCriticalBackground);
        else if (isWarning)
            border = border.Background(Theme.SystemCautionBackground);

        return border;
    }
}
