using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Capture;

namespace DroidTrace.App.WinUI.Components;

/// <summary>底部悬浮控制栏：启停主按钮、实时遥测与崩溃跳转、严格垂直居中对齐的预设/脱敏/打点。</summary>
public static class CaptureControlBar
{
    private static readonly string[] Presets = ["最大能力全量", "应用闪退精简", "系统底层排查"];

    private static CapturePreset ToPreset(int i) => i switch
    {
        1 => CapturePreset.AppCrash,
        2 => CapturePreset.SystemDiagnosis,
        _ => CapturePreset.MaxCapability,
    };

    private static int ToIndex(CapturePreset p) => p switch
    {
        CapturePreset.AppCrash => 1,
        CapturePreset.SystemDiagnosis => 2,
        _ => 0,
    };

    public static Element Render(
        UiSnapshot s,
        CapturePreset preset,
        bool redact,
        Action<CapturePreset> setPreset,
        Action<bool> setRedact,
        Action toggle,
        Action marker,
        Action jumpToErrors)
    {
        var hasDevice = s.Devices.Count > 0;

        Element primaryAction;
        if (s.IsBusy)
        {
            primaryAction = Button(
                HStack(8,
                    ProgressRing().IsActive(true).Size(16, 16),
                    BodyStrong(s.BusyText ?? "处理中…")),
                () => { })
                .IsEnabled(false)
                .MinWidth(156)
                .MinHeight(40)
                .AutomationName(s.BusyText ?? "正在处理");
        }
        else if (s.Capturing)
        {
            primaryAction = UiKit.DangerButton(
                HStack(8,
                    UiKit.Glyph("\uE71A"),
                    BodyStrong("停止并打包")),
                toggle,
                "停止采集并打包诊断报告")
                .MinWidth(156)
                .MinHeight(40)
                .ToolTip("结束当前设备采集并生成可直接分享的诊断 ZIP");
        }
        else
        {
            primaryAction = Button(
                HStack(8,
                    UiKit.Glyph("\uE768"),
                    BodyStrong("开始抓取")),
                toggle)
                .AccentButton()
                .IsEnabled(hasDevice)
                .MinWidth(156)
                .MinHeight(40)
                .AutomationName("开始抓取")
                .ToolTip(hasDevice ? "探测最大可用权限并开始抓取" : "请先连接一台 Android 设备");
        }

        var anomalyControl = s.AnomalyCount > 0
            ? (Element)Button(
                HStack(8,
                    UiKit.Glyph("\uE7BA", 12).Foreground(Theme.SystemCritical),
                    BodyStrong($"已捕获崩溃 ×{s.AnomalyCount} · 查看").Foreground(Theme.SystemCritical)),
                jumpToErrors)
                .Resources(r => r
                    .Set("ButtonBackground", Theme.SystemCriticalBackground)
                    .Set("ButtonBackgroundPointerOver", Theme.SystemCriticalBackground)
                    .Set("ButtonBackgroundPressed", Theme.SystemCriticalBackground)
                    .Set("ButtonBorderBrush", Theme.SystemCritical)
                    .Set("ButtonBorderBrushPointerOver", Theme.SystemCritical)
                    .Set("ButtonBorderBrushPressed", Theme.SystemCritical))
                .CornerRadius(8)
                .Padding(12, 4, 12, 4)
                .AutomationName("查看捕获到的崩溃日志")
                .ToolTip("点击自动切换至 E 级错误日志视图")
            : UiKit.StatusPill("\uE73E", "异常 0", Theme.SystemNeutralBackground, Theme.SecondaryText);

        var telemetry = FlexRow(
            HStack(4,
                UiKit.Glyph("\uE823", 12).Foreground(Theme.SecondaryText).VAlign(VerticalAlignment.Center),
                UiKit.TabularText(BodyStrong(CaptureFormat.Elapsed(s.ElapsedSec))).VAlign(VerticalAlignment.Center)),
            HStack(4,
                UiKit.Glyph("\uE896", 12).Foreground(Theme.SecondaryText).VAlign(VerticalAlignment.Center),
                UiKit.TabularText(Body(CaptureFormat.Bytes(s.BytesCaptured)).Foreground(Theme.SecondaryText)).VAlign(VerticalAlignment.Center)),
            s.Jobs.Count > 0
                ? UiKit.TabularText(Caption($"任务 {s.Jobs.Count(j => j.Status == "Succeeded")}/{s.Jobs.Count}")
                    .Foreground(Theme.SecondaryText))
                : null,
            anomalyControl) with
        {
            ColumnGap = 12,
            RowGap = 8,
            AlignItems = FlexAlign.Center,
            Wrap = FlexWrap.Wrap,
        };

        var markerLabel = s.MarkerCount > 0 ? $"打点 F9 ({s.MarkerCount})" : "打点 F9";
        var rightControls = Grid(
            columns: [GridSize.Auto, GridSize.Auto, GridSize.Auto],
            rows: [GridSize.Auto],
            ComboBox(Presets, ToIndex(preset), i => setPreset(ToPreset(i)))
                .IsEnabled(!s.Capturing && !s.IsBusy)
                .Width(152)
                .Height(32)
                .VAlign(VerticalAlignment.Center)
                .VerticalContentAlignment(VerticalAlignment.Center)
                .Margin(0)
                .Set(cb =>
                {
                    cb.VerticalAlignment = VerticalAlignment.Center;
                    cb.VerticalContentAlignment = VerticalAlignment.Center;
                    cb.Padding = new Thickness(12, 4, 0, 4);
                })
                .AutomationName("选择采集场景预设")
                .ToolTip("选择诊断预设方案（开始抓取前切换生效）")
                .Grid(column: 0),
            CheckBox(redact, setRedact, "隐私脱敏")
                .IsEnabled(!s.IsBusy)
                .MinWidth(0)
                .Height(32)
                .VAlign(VerticalAlignment.Center)
                .VerticalContentAlignment(VerticalAlignment.Center)
                .Set(cb => cb.Padding = new Thickness(8, 0, 0, 0))
                .ToolTip("打包时自动脱敏序列号、手机号、公网 IP 与 Token")
                .Grid(column: 1),
            Button(
                HStack(6,
                    UiKit.Glyph("\uE7C1"),
                    BodyStrong(markerLabel)),
                marker)
                .IsEnabled(s.Capturing && !s.IsBusy)
                .Height(32)
                .VAlign(VerticalAlignment.Center)
                .Padding(12, 0, 12, 0)
                .AutomationName("时间轴打点 F9")
                .ToolTip("快捷键 F9：记录复现节点并自动截取真机屏幕")
                .Grid(column: 2))
            .Set(g => g.ColumnSpacing = 12)
            .VAlign(VerticalAlignment.Center);

        return UiKit.PanelCard(
            Grid(
                columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto],
                rows: [GridSize.Auto],
                primaryAction.VAlign(VerticalAlignment.Center).Grid(column: 0),
                telemetry.VAlign(VerticalAlignment.Center).Grid(column: 1),
                rightControls.VAlign(VerticalAlignment.Center).Grid(column: 2))
                .Set(g => g.ColumnSpacing = 16),
            padding: 12);
    }
}
