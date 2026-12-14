using Microsoft.UI.Reactor.Core;
using static Microsoft.UI.Reactor.Factories;

namespace DroidTrace.App.WinUI.Components;

/// <summary>小型视觉构件：徽章、级别芯片、胶囊。</summary>
public static class UiKit
{
    public static Element Badge(string text, string background = "#33808080") =>
        Border(Caption(text)).Background(background).CornerRadius(4).Padding(6, 1, 6, 1);

    public static Element LevelChip(string level)
    {
        var bg = level switch
        {
            "E" or "F" or "A" => "#33D13438",
            "W" => "#33FFB900",
            "I" => "#330078D4",
            "D" => "#33808080",
            _ => "#22808080",
        };
        return Border(Caption(string.IsNullOrEmpty(level) ? "?" : level))
            .Background(bg).CornerRadius(3).Padding(5, 0, 5, 0).Width(24);
    }

    public static Element Pill(bool active, string text) =>
        Border(BodyStrong(text))
            .Background(active ? "#33D13438" : "#22808080")
            .CornerRadius(12).Padding(10, 3, 10, 3);
}
