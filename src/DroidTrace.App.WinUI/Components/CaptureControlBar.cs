using Microsoft.UI.Reactor.Core;
using DroidTrace.Core.Capture;
using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Components;

/// <summary>底部悬浮控制栏：录制启停、耗时/字节、任务成功数、异常预警、场景预设、脱敏开关、打点。</summary>
public static class CaptureControlBar
{
    private static readonly string[] Presets = { "最大能力全量", "应用闪退", "底层排查" };
    private static CapturePreset ToPreset(int i) => i switch { 1 => CapturePreset.AppCrash, 2 => CapturePreset.SystemDiagnosis, _ => CapturePreset.MaxCapability };
    private static int ToIndex(CapturePreset p) => p switch { CapturePreset.AppCrash => 1, CapturePreset.SystemDiagnosis => 2, _ => 0 };

    public static Element Render(
        UiSnapshot s,
        CapturePreset preset,
        bool redact,
        Action<CapturePreset> setPreset,
        Action<bool> setRedact,
        Action toggle,
        Action marker)
    {
        var record = Button(s.Capturing ? "■ 停止并打包" : "● 开始抓取", toggle).AutomationName("开始或停止抓取");
        var time = Body($"耗时 {CaptureFormat.Elapsed(s.ElapsedSec)}");
        var bytes = Body($"已抓 {CaptureFormat.Bytes(s.BytesCaptured)}");
        var jobs = s.Jobs.Count > 0
            ? Body($"任务 {s.Jobs.Count(j => j.Status == "Succeeded")}/{s.Jobs.Count} 成功")
            : Empty();
        var anomaly = s.AnomalyCount > 0 ? UiKit.Pill(true, $"已捕获崩溃现场 ×{s.AnomalyCount}") : UiKit.Pill(false, "异常 0");
        var presetBox = ComboBox(Presets, ToIndex(preset), i => setPreset(ToPreset(i)));
        var redactBox = CheckBox(redact, setRedact, "脱敏打包");
        var mark = Button($"打点 (F9) ×{s.MarkerCount}", marker).AutomationName("时间轴打点");

        return HStack(12, record, time, bytes, jobs, anomaly, presetBox, redactBox, mark).Padding(12, 8, 12, 8);
    }
}
