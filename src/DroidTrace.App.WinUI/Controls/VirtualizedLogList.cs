using Microsoft.UI.Reactor.Core;
using static Microsoft.UI.Reactor.Factories;
using DroidTrace.App.WinUI.Components;
using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Controls;

/// <summary>封装原生虚拟化 ListView 供日志渲染（仅渲染可视行）。</summary>
public static class VirtualizedLogList
{
    public static Element LogList(IReadOnlyList<LogRow> rows) =>
        ListView<LogRow>(
            rows,
            keySelector: r => r.Seq.ToString(),
            viewBuilder: (r, _) => HStack(6,
                    Caption(r.Time).Width(96),
                    UiKit.LevelChip(r.Level),
                    BodyStrong(r.Tag).Width(150),
                    Body(r.Message))
                .Padding(2, 0, 2, 0));
}
