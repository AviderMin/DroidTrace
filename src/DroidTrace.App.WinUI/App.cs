using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Layout;
using Microsoft.UI.Xaml;
using static Microsoft.UI.Reactor.Factories;
using DroidTrace.Core.Privilege;

// DroidTrace 主工作流（最小可运行壳）：选设备与模式 → 一键开始复现 → 停止并导出。
// 说明：本壳聚焦 MVU 状态隔离与布局演示；投屏 SwapChainPanel 硬解、日志虚拟化列表、
// 计时/体积统计等由后续媒体层与采集管线接入（见各处 TODO）。
ReactorApp.Run<App>("DroidTrace");

/// <summary>设备条上的设备卡片模型。</summary>
public sealed record DeviceCard(string Model, string Android, int Battery, CaptureMode Mode);

/// <summary>界面状态。注意：高频日志/投屏帧不进入此处，仅保留节流后的少量预览行。</summary>
public sealed record ShellState(
    bool Capturing,
    IReadOnlyList<DeviceCard> Devices,
    int SelectedDevice,
    IReadOnlyList<string> Preview,
    int Markers);

public abstract record ShellMessage;
public sealed record ToggleCapture : ShellMessage;
public sealed record AddMarker : ShellMessage;
public sealed record SelectDevice(int Index) : ShellMessage;

public sealed class App : Component
{
    private static ShellState Seed() => new(
        Capturing: false,
        Devices: new[]
        {
            new DeviceCard("Pixel 7", "Android 14", 82, CaptureMode.Adb),
            new DeviceCard("Xiaomi 14", "HyperOS 1.0", 64, CaptureMode.Shizuku),
            new DeviceCard("Galaxy S23", "One UI 6", 47, CaptureMode.Root),
        },
        SelectedDevice: 0,
        Preview: new[]
        {
            "I/ActivityManager: Start proc com.example.app",
            "D/WindowManager: relayout Window{...}",
            "W/Choreographer: Skipped 3 frames!",
            "E/AndroidRuntime: FATAL EXCEPTION: main",
        },
        Markers: 0);

    private static ShellState Update(ShellState state, ShellMessage message) => message switch
    {
        ToggleCapture => state with { Capturing = !state.Capturing },
        AddMarker => state with { Markers = state.Markers + 1 },
        SelectDevice sel => state with { SelectedDevice = sel.Index },
        _ => state,
    };

    public override Element Render()
    {
        var (state, dispatch) = UseReducer<ShellState, ShellMessage>(Update, Seed());

        var titleBar = TitleBar("DroidTrace").Flex(shrink: 0);
        var deviceBar = BuildDeviceBar(state, dispatch);
        var main = HStack(12,
            Border(BuildPreviewPane(state, dispatch)).Flex(grow: 1, basis: 1),
            Border(BuildLogPane(state)).Flex(grow: 1, basis: 1)
        ).Flex(grow: 1, basis: 0);
        var control = BuildControlBar(state, dispatch).Flex(shrink: 0);

        return FlexColumn(titleBar, deviceBar, main, control).Backdrop(BackdropKind.Mica);
    }

    private static Element BuildDeviceBar(ShellState state, Action<ShellMessage> dispatch)
    {
        var cards = state.Devices
            .Select((d, i) => (Element)Button(
                    VStack(2,
                        BodyStrong(d.Model),
                        Body($"{d.Android} · 电量 {d.Battery}% · {d.Mode.Badge()}")
                    ),
                    () => dispatch(new SelectDevice(i)))
                .Padding(12)
                .AutomationName($"选择设备 {d.Model}"))
            .ToArray();

        return HStack(8, cards).Padding(12, 8, 12, 8);
    }

    private static Element BuildPreviewPane(ShellState state, Action<ShellMessage> dispatch)
    {
        var current = state.Devices[state.SelectedDevice];
        return VStack(8,
            Title("投屏 / 反控"),
            Body($"{current.Model} · 模式 {current.Mode.Badge()}"),
            Body("SwapChainPanel 宿主（scrcpy 视频流）"),
            Body("TODO：硬解渲染 + 键鼠注入"),
            Body("常用物理键：电源 / 音量 / 返回 / 截屏")
        ).Padding(16);
    }

    private static Element BuildLogPane(ShellState state)
    {
        var lines = state.Preview.Select(line => (Element)Body(line)).ToArray();
        var children = new[] { (Element)Title("实时日志 (预览)") }.Concat(lines).ToArray();
        return VStack(4, children).Padding(16);
    }

    private static Element BuildControlBar(ShellState state, Action<ShellMessage> dispatch)
    {
        var record = Button(Body(state.Capturing ? "停止并导出" : "开始复现"),
            () => dispatch(new ToggleCapture())).AutomationName("开始或停止抓取");
        var marker = Button(Body($"打点 (F9){state.Markers}"), () => dispatch(new AddMarker()))
            .AutomationName("时间轴打点 F9");
        var status = Body(state.Capturing
            ? $"录制中 · 打点 {state.Markers} · 预估包体 —"
            : "待机 · 选择设备与模式后开始");

        return HStack(12, record, marker, status).Padding(12, 8, 12, 8);
    }
}
