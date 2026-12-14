using Microsoft.UI.Reactor.Core;
using DroidTrace.App.WinUI.Controls;
using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Components;

/// <summary>右侧实时日志流面板：级别筛选、关键词过滤、暂停 + 虚拟化列表。</summary>
public static class LogViewerPanel
{
    private static readonly string[] Levels = { "ALL", "V", "D", "I", "W", "E", "F" };

    public static Element Render(
        IReadOnlyList<LogRow> logs,
        string level,
        string keyword,
        bool paused,
        Action<string> setLevel,
        Action<string> setKeyword,
        Action<bool> setPaused)
    {
        var index = Math.Max(0, Array.IndexOf(Levels, level));
        var header = HStack(8,
            Title("实时日志").VAlign(VerticalAlignment.Center),
            ComboBox(Levels, index, i => setLevel(Levels[i])),
            TextBox(keyword, setKeyword, "关键字过滤").AutomationName("日志关键字过滤").Width(200),
            ToggleButton("暂停", paused, setPaused)
        ).Padding(8);

        return FlexColumn(
            header.Flex(shrink: 0),
            Border(VirtualizedLogList.LogList(logs)).Flex(grow: 1, basis: 0)
        ).FlexPadding(8);
    }
}
