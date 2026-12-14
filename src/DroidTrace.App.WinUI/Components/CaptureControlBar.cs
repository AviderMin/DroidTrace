using Microsoft.UI.Reactor.Core;
using DroidTrace.Core.Capture;
using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Components;

/// <summary>底部悬浮控制栏：录制启停、实时耗时/字节、异常预警胶囊、打点。</summary>
public static class CaptureControlBar
{
    public static Element Render(UiSnapshot s, Action toggle, Action marker)
    {
        var record = Button(s.Capturing ? "■ 停止并打包" : "● 开始抓取", toggle)
            .AutomationName("开始或停止抓取");
        var time = Body($"耗时 {CaptureFormat.Elapsed(s.ElapsedSec)}");
        var bytes = Body($"已抓 {CaptureFormat.Bytes(s.BytesCaptured)}");
        var anomaly = s.AnomalyCount > 0
            ? UiKit.Pill(true, $"已捕获崩溃现场 ×{s.AnomalyCount}")
            : UiKit.Pill(false, "异常 0");
        var mark = Button($"打点 (F9) ×{s.MarkerCount}", marker).AutomationName("时间轴打点");

        return HStack(12, record, time, bytes, anomaly, mark).Padding(12, 8, 12, 8);
    }
}
