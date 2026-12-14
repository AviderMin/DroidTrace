using DroidTrace.App.WinUI.Components;
using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Controls;

/// <summary>原生虚拟化 Logcat 日志列表：固定列对齐、等宽字体、语义错误高亮与零滞后滚动。</summary>
public static class VirtualizedLogList
{
    [ThreadStatic]
    private static Style? t_stretchItemStyle;

    public static Element LogList(IReadOnlyList<LogRow> rows) =>
        ListView<LogRow>(
            rows,
            keySelector: r => r.Seq.ToString(),
            viewBuilder: (r, _) => BuildRow(r))
            .Set(lv =>
            {
                t_stretchItemStyle ??= CreateItemStyle();
                if (!ReferenceEquals(lv.ItemContainerStyle, t_stretchItemStyle))
                    lv.ItemContainerStyle = t_stretchItemStyle;
            });

    private static Element BuildRow(LogRow r)
    {
        var isCritical = r.Level is "E" or "F" or "A";
        var isWarning = r.Level == "W";

        var messageText = Caption(r.Message)
            .FontFamily(UiKit.MonoFont)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .ToolTip(r.Message)
            .VAlign(VerticalAlignment.Center);

        if (isCritical)
            messageText = messageText.Foreground(Theme.SystemCritical);
        else if (isWarning)
            messageText = messageText.Foreground(Theme.SystemCaution);

        var rowGrid = Grid(
            columns: [GridSize.Px(88), GridSize.Px(36), GridSize.Px(148), GridSize.Star()],
            rows: [GridSize.Auto],
            UiKit.TabularText(
                Caption(r.Time)
                    .Foreground(Theme.SecondaryText)
                    .FontFamily(UiKit.MonoFont))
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
                .ToolTip(string.IsNullOrEmpty(r.Tag) ? "无 Tag" : r.Tag)
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 2),
            messageText.Grid(column: 3))
            .Set(g => g.ColumnSpacing = 8);

        var border = Border(rowGrid)
            .CornerRadius(4)
            .Padding(8, 4, 8, 4);

        if (isCritical)
            border = border.Background(Theme.SystemCriticalBackground);
        else if (isWarning)
            border = border.Background(Theme.SystemCautionBackground);

        return border.WithKey(r.Seq.ToString());
    }

    private static Style CreateItemStyle()
    {
        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0d));
        return style;
    }
}
