using Microsoft.UI.Reactor.Core;
using static Microsoft.UI.Reactor.Factories;
using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Components;

/// <summary>顶部多设备卡片栏（物理聚合，含录制红点与链路徽章）。</summary>
public static class DeviceStrip
{
    public static Element Render(UiSnapshot s, Action<int> select, Action openWireless)
    {
        var cards = new List<Element?>();
        foreach (var d in s.Devices)
        {
            var tid = (d.Links.FirstOrDefault(l => l.IsActive) ?? d.Links.FirstOrDefault())?.TransportId ?? -1;
            cards.Add(BuildCard(d, tid, select));
        }
        cards.Add(Button("+ 无线连接", openWireless).Padding(10));
        return HStack(8, cards.ToArray()).Padding(12, 8, 12, 8);
    }

    private static Element BuildCard(DeviceVm d, int tid, Action<int> select)
    {
        var linkBadges = d.Links
            .Select(l => (Element)UiKit.Badge(l.Badge, l.IsActive ? "#330078D4" : "#22808080"))
            .ToArray();
        var titleRow = HStack(6,
            BodyStrong(d.Model),
            d.IsRecording ? UiKit.Badge("● REC", "#33D13438") : Empty());
        var meta = Caption($"{d.Android} · {(d.IsSelected ? "已选中" : "点击选择")}");
        var badges = HStack(4,
            new[] { (Element)UiKit.Badge(d.ModeBadge, d.ModeBadge == "ROOT" ? "#33D13438" : "#33616161") }
                .Concat(linkBadges).ToArray());

        return Button(VStack(3, titleRow, meta, badges), () =>
            {
                if (tid >= 0)
                    select(tid);
            })
            .Padding(10)
            .AutomationName($"选择设备 {d.Model}")
            .WithKey(d.SerialNo);
    }
}
