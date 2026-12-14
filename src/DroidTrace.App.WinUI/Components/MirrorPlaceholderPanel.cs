using Microsoft.UI.Reactor.Core;
using static Microsoft.UI.Reactor.Factories;

namespace DroidTrace.App.WinUI.Components;

/// <summary>投屏区占位（Sprint 3 接入 scrcpy 硬解）+ 快捷操作条与截图提示。</summary>
public static class MirrorPlaceholderPanel
{
    public static Element Render(string? lastShot, Action onScreenshot, Action<string> onKey)
    {
        var keys = HStack(8,
            Button("截屏预览", onScreenshot),
            Button("电源", () => onKey("power")),
            Button("返回", () => onKey("back")),
            Button("主页", () => onKey("home")),
            Button("最近任务", () => onKey("recents")));

        var canvas = Border(
            VStack(8,
                Body("实时投屏画布（Sprint 3 接入 scrcpy 硬解 / SwapChainPanel）"),
                Caption(lastShot is null ? "尚无截图" : $"最近截图：{lastShot}")
            ).Center()
        ).Background("#11808080").CornerRadius(8).Flex(grow: 1, basis: 0);

        return FlexColumn(
            HStack(8, Title("投屏 / 反控").VAlign(VerticalAlignment.Center), keys).Padding(8),
            canvas
        ).FlexPadding(8);
    }
}
