using System.Text.Json;
using DroidTrace.App.WinUI.Services;
using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Capture;

namespace DroidTrace.App.WinUI.Components;

public sealed record SettingsDialogProps(Action Close, Action<ElementTheme> OnThemeChanged);

/// <summary>应用设置弹窗：外观主题、默认抓取行为、导出路径与 AI (CLI / MCP) 接入配置。</summary>
public sealed class SettingsDialog : Component<SettingsDialogProps>
{
    private static readonly string[] Presets = ["最大能力全量", "应用闪退精简", "系统底层排查"];

    private static int PresetToIndex(CapturePreset p) => p switch
    {
        CapturePreset.AppCrash => 1,
        CapturePreset.SystemDiagnosis => 2,
        _ => 0,
    };

    private static CapturePreset IndexToPreset(int i) => i switch
    {
        1 => CapturePreset.AppCrash,
        2 => CapturePreset.SystemDiagnosis,
        _ => CapturePreset.MaxCapability,
    };

    private static int ThemeToIndex(string mode) => mode switch
    {
        "Light" => 1,
        "Dark" => 2,
        _ => 0,
    };

    private static string IndexToTheme(int idx) => idx switch
    {
        1 => "Light",
        2 => "Dark",
        _ => "Default",
    };

    public override Element Render()
    {
        var svc = global::App.Workspace;
        var initial = svc.Settings;
        var close = Props.Close;
        var onThemeChanged = Props.OnThemeChanged;

        var (themeIdx, setThemeIdx) = UseState(ThemeToIndex(initial.ThemeMode));
        var (presetIdx, setPresetIdx) = UseState(PresetToIndex(initial.DefaultPreset));
        var (defaultRedact, setDefaultRedact) = UseState(initial.DefaultRedact);
        var (autoRoot, setAutoRoot) = UseState(initial.AutoProbeRootOnConnect);
        var (autoShot, setAutoShot) = UseState(initial.AutoScreenshotOnConnect);
        var (exportDir, setExportDir) = UseState(initial.ExportDirectory);
        var (agentEnabled, setAgentEnabled) = UseState(svc.AgentControlEnabled);
        var (agentShellEnabled, setAgentShellEnabled) = UseState(svc.AgentShellEnabled);
        var agentSnap = svc.Snapshot().Agent;

        var cliExe = ResolveCliExecutablePath();
        var mcpJson = BuildMcpConfigJson(cliExe);
        var cliExample = $"\"{cliExe}\" devices --json\n\"{cliExe}\" capture --duration 15 --preset max --json";

        void SelectTheme(int idx)
        {
            try
            {
                setThemeIdx(idx);
                var mode = IndexToTheme(idx);
                var next = new AppSettingsData(
                    ThemeMode: mode,
                    DefaultPreset: IndexToPreset(presetIdx),
                    DefaultRedact: defaultRedact,
                    AutoProbeRootOnConnect: autoRoot,
                    AutoScreenshotOnConnect: autoShot,
                    ExportDirectory: exportDir);
                svc.UpdateSettings(next);
                onThemeChanged(AppSettings.ToElementTheme(mode));
            }
            catch (Exception ex)
            {
                svc.ShowToast("切换主题失败：" + ex.Message, ToastKind.Error);
            }
        }

        void SaveAll()
        {
            try
            {
                var mode = IndexToTheme(themeIdx);
                var next = new AppSettingsData(
                    ThemeMode: mode,
                    DefaultPreset: IndexToPreset(presetIdx),
                    DefaultRedact: defaultRedact,
                    AutoProbeRootOnConnect: autoRoot,
                    AutoScreenshotOnConnect: autoShot,
                    ExportDirectory: exportDir);
                svc.UpdateSettings(next);
                onThemeChanged(AppSettings.ToElementTheme(mode));
                close();
            }
            catch (Exception ex)
            {
                svc.ShowToast("保存设置失败：" + ex.Message, ToastKind.Error);
            }
        }

        void OpenExportDir()
        {
            try
            {
                var target = string.IsNullOrWhiteSpace(exportDir)
                    ? AppSettingsData.DefaultExportPath
                    : exportDir.Trim();
                Directory.CreateDirectory(target);
                System.Diagnostics.Process.Start("explorer.exe", $"\"{target}\"");
            }
            catch (Exception ex)
            {
                svc.ShowToast("打开目录失败：" + ex.Message, ToastKind.Error);
            }
        }

        void CopyText(string text, string label)
        {
            try
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(text);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
                svc.ShowToast($"已复制 {label} 到剪贴板。", ToastKind.Success);
            }
            catch (Exception ex)
            {
                svc.ShowToast("复制失败：" + ex.Message, ToastKind.Error);
            }
        }

        var logoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Square44x44Logo.scale-200.png");
        Element logoElement = File.Exists(logoPath)
            ? (Image(new Uri(Path.GetFullPath(logoPath)).AbsoluteUri) with { Stretch = "Uniform" })
                .Size(24, 24)
                .AutomationName("DroidTrace 图标")
            : UiKit.Glyph("\uE713", 18);

        var header = Grid(
            columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            logoElement.VAlign(VerticalAlignment.Center).Grid(column: 0),
            Subtitle("应用设置").VAlign(VerticalAlignment.Center).Grid(column: 1),
            Button(UiKit.Glyph("\uE711"), close)
                .SubtleButton()
                .AutomationName("关闭设置弹窗")
                .Grid(column: 2))
            .Set(g => g.ColumnSpacing = 12);

        var appearanceSection = Border(
            VStack(8,
                BodyStrong("外观主题"),
                Caption("切换全局浅色 / 深色 / 跟随 Windows 系统主题（立即生效）")
                    .Foreground(Theme.SecondaryText),
                SelectorBar(
                    [
                        SelectorBarItem("跟随系统"),
                        SelectorBarItem("浅色模式"),
                        SelectorBarItem("深色模式"),
                    ],
                    themeIdx,
                    SelectTheme)))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(12);

        var behaviorSection = Border(
            VStack(12,
                BodyStrong("默认连接与采集行为"),
                Grid(
                    columns: [GridSize.Star(), GridSize.Auto],
                    rows: [GridSize.Auto],
                    VStack(2,
                        Body("默认抓取范围预设"),
                        Caption("启动应用后默认选中的采集方案").Foreground(Theme.SecondaryText))
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 0),
                    ComboBox(Presets, presetIdx, setPresetIdx)
                        .Width(152)
                        .Height(32)
                        .VAlign(VerticalAlignment.Center)
                        .VerticalContentAlignment(VerticalAlignment.Center)
                        .Set(cb =>
                        {
                            cb.VerticalAlignment = VerticalAlignment.Center;
                            cb.VerticalContentAlignment = VerticalAlignment.Center;
                            cb.Padding = new Thickness(12, 4, 0, 4);
                        })
                        .AutomationName("选择默认抓取范围预设")
                        .Grid(column: 1))
                    .Set(g => g.ColumnSpacing = 12),
                Grid(
                    columns: [GridSize.Star(), GridSize.Auto],
                    rows: [GridSize.Auto],
                    VStack(2,
                        Body("默认启用隐私脱敏"),
                        Caption("导出 ZIP 时自动替换序列号、手机号、公网 IP 与 Token").Foreground(Theme.SecondaryText))
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 0),
                    ToggleSwitch(defaultRedact, setDefaultRedact, "开启", "关闭")
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 1))
                    .Set(g => g.ColumnSpacing = 12),
                Grid(
                    columns: [GridSize.Star(), GridSize.Auto],
                    rows: [GridSize.Auto],
                    VStack(2,
                        Body("设备连上自动尝试 su 探测 ROOT"),
                        Caption("连接设备后自动检查 id -u / su，在设备卡片显示授权状态").Foreground(Theme.SecondaryText))
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 0),
                    ToggleSwitch(autoRoot, setAutoRoot, "开启", "关闭")
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 1))
                    .Set(g => g.ColumnSpacing = 12),
                Grid(
                    columns: [GridSize.Star(), GridSize.Auto],
                    rows: [GridSize.Auto],
                    VStack(2,
                        Body("设备连上自动截取首帧画面"),
                        Caption("首次连接在线设备时自动预览当前屏幕").Foreground(Theme.SecondaryText))
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 0),
                    ToggleSwitch(autoShot, setAutoShot, "开启", "关闭")
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 1))
                    .Set(g => g.ColumnSpacing = 12)))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(12);

        var storageSection = Border(
            VStack(8,
                BodyStrong("诊断包导出目录"),
                Grid(
                    columns: [GridSize.Star(), GridSize.Auto],
                    rows: [GridSize.Auto],
                    TextBox(exportDir, setExportDir, "选择或输入导出目录路径")
                        .AutomationName("诊断包导出目录")
                        .Grid(column: 0),
                    Button(HStack(8, UiKit.Glyph("\uE838"), TextBlock("打开目录")), OpenExportDir)
                        .AutomationName("打开导出目录")
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 1))
                    .Set(g => g.ColumnSpacing = 8)))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(12);

        var targetLabel = string.IsNullOrWhiteSpace(agentSnap.TargetModel)
            ? "未连接在线设备"
            : $"{agentSnap.TargetModel} (tid={agentSnap.TargetTransportId})" + (agentSnap.TargetLocked ? " · 专属锁定" : " · 跟随当前选中设备");
        var auditLines = agentSnap.RecentAudit.Count == 0
            ? "暂无 Agent 操作记录"
            : string.Join("\n", agentSnap.RecentAudit.Take(4).Select(a =>
                $"{a.Timestamp:HH:mm:ss} [{a.Status}] {a.DeviceModel} · {a.Summary}"));

        var aiSection = Border(
            VStack(10,
                BodyStrong("AI Agent 接入与安全策略（CLI + 标准 MCP Server）"),
                Caption($"当前控制目标：{targetLabel} · 状态：{agentSnap.State}")
                    .Foreground(Theme.AccentText)
                    .TextWrapping(TextWrapping.WrapWholeWords),
                Grid(
                    columns: [GridSize.Star(), GridSize.Auto],
                    rows: [GridSize.Auto],
                    VStack(2,
                        Body("允许 AI Agent 介入操控手机"),
                        Caption("关闭后将拒绝一切 Agent 触控、应用启停与 ADB 命令（随时可在左侧投屏栏切换）").Foreground(Theme.SecondaryText))
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 0),
                    ToggleSwitch(agentEnabled, v => { setAgentEnabled(v); svc.SetAgentControlEnabled(v); }, "允许", "暂停")
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 1))
                    .Set(g => g.ColumnSpacing = 12),
                Grid(
                    columns: [GridSize.Star(), GridSize.Auto],
                    rows: [GridSize.Auto],
                    VStack(2,
                        Body("允许 Agent 执行受控 ADB Shell 命令"),
                        Caption("内置安全护栏：自动拦截格式化、删除根目录/系统分区、刷机重启、卸载核心系统包及未授权 su 提权").Foreground(Theme.SecondaryText))
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 0),
                    ToggleSwitch(agentShellEnabled, v => { setAgentShellEnabled(v); svc.SetAgentShellEnabled(v); }, "允许", "禁用")
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 1))
                    .Set(g => g.ColumnSpacing = 12),
                Caption($"CLI / MCP 可执行路径：{cliExe}")
                    .FontFamily(UiKit.MonoFont)
                    .Foreground(Theme.SecondaryText)
                    .TextWrapping(TextWrapping.WrapWholeWords),
                Border(
                    Caption(auditLines)
                        .FontFamily(UiKit.MonoFont)
                        .Foreground(Theme.SecondaryText)
                        .TextWrapping(TextWrapping.WrapWholeWords))
                    .Background(Theme.CardBackground)
                    .WithBorder(Theme.CardStroke, 1)
                    .CornerRadius(6)
                    .Padding(8),
                HStack(8,
                    Button(HStack(8, UiKit.Glyph("\uE8C8"), TextBlock("复制 MCP 配置 JSON")),
                        () => CopyText(mcpJson, "MCP Server 配置 JSON"))
                        .AccentButton()
                        .AutomationName("复制 MCP Server 配置 JSON"),
                    Button(HStack(8, UiKit.Glyph("\uE756"), TextBlock("复制 CLI 示例命令")),
                        () => CopyText(cliExample, "CLI 示例命令"))
                        .AutomationName("复制 CLI 示例命令"))))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(12);

        var bodyScroll = ScrollView(
            VStack(12,
                appearanceSection,
                behaviorSection,
                storageSection,
                aiSection))
            .MaxHeight(520);

        var footer = Grid(
            columns: [GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            Caption($"配置文件：{AppSettings.SettingsFilePath}")
                .Foreground(Theme.TertiaryText)
                .TextTrimming(TextTrimming.CharacterEllipsis)
                .ToolTip(AppSettings.SettingsFilePath)
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 0),
            HStack(8,
                Button("保存设置", SaveAll).AccentButton(),
                Button("取消", close))
                .Grid(column: 1))
            .Set(g => g.ColumnSpacing = 12);

        var rootContent = VStack(12,
            header,
            UiKit.HorizontalDivider(),
            bodyScroll,
            UiKit.HorizontalDivider(),
            footer)
            .Padding(20);

        return Border(rootContent)
            .Background(Theme.Ref("AcrylicBackgroundFillColorDefaultBrush"))
            .WithBorder(Theme.Ref("SurfaceStrokeColorFlyoutBrush"), 1)
            .CornerRadius(8)
            .MinWidth(640)
            .MaxWidth(800)
            .Translation(0, 0, 32)
            .Set(b =>
            {
                b.Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow();
                b.BackgroundSizing = BackgroundSizing.InnerBorderEdge;
            });
    }

    private static string ResolveCliExecutablePath()
    {
        var sameDir = Path.Combine(AppContext.BaseDirectory, "droidtrace.exe");
        if (File.Exists(sameDir))
            return sameDir;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
        {
            var debugExe = Path.Combine(dir.FullName, "src", "DroidTrace.Cli", "bin", "Debug", "net10.0", "droidtrace.exe");
            if (File.Exists(debugExe))
                return debugExe;
            var releaseExe = Path.Combine(dir.FullName, "src", "DroidTrace.Cli", "bin", "Release", "net10.0", "droidtrace.exe");
            if (File.Exists(releaseExe))
                return releaseExe;
        }

        return Path.Combine(AppContext.BaseDirectory, "droidtrace.exe");
    }

    private static string BuildMcpConfigJson(string cliExe)
    {
        var payload = new
        {
            mcpServers = new
            {
                droidtrace = new
                {
                    command = cliExe,
                    args = new[] { "mcp" },
                },
            },
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }
}
