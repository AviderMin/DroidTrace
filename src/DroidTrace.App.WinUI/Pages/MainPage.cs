using Windows.System;
using DroidTrace.App.WinUI.Components;
using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Capture;

namespace DroidTrace.App.WinUI.Pages;

/// <summary>主工作区：Mica 窗口骨架 / 设备聚合卡片 / 画面与日志双栏 / 底部控制栏 / F9 全局快捷键。</summary>
public sealed class MainPage : Component
{
    public override Element Render()
    {
        var svc = global::App.Workspace;
        var (snap, setSnap) = UseState(svc.Snapshot());
        var (activeTab, setActiveTab) = UseState(0);
        var (level, setLevel) = UseState("ALL");
        var (keyword, setKeyword) = UseState("");
        var (paused, setPaused) = UseState(false);
        var (frozenLogs, setFrozenLogs) = UseState<IReadOnlyList<LogRow>>(Array.Empty<LogRow>());
        var (preset, setPreset) = UseState(svc.Preset);
        var (redact, setRedact) = UseState(svc.RedactEnabled);
        var (mirrorCollapsed, setMirrorCollapsed) = UseState(false);
        var (showWireless, setShowWireless) = UseState(false);
        var (export, setExport) = UseState<ExportVm?>(null);
        var (themeMode, setThemeMode) = UseState(ElementTheme.Default);

        // 轻量 UI 快照定时器：仅拉取快照，不直接读取磁盘；日志暂停时仅冻结日志列表。
        UseEffect(() =>
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            timer.Tick += (_, _) =>
            {
                svc.Poll();
                setSnap(svc.Snapshot());
            };
            timer.Start();
            return () => timer.Stop();
        });

        async void ToggleCapture()
        {
            try
            {
                if (snap.Capturing)
                {
                    var result = await svc.StopCaptureAsync();
                    if (result is not null)
                        setExport(result);
                }
                else
                {
                    setPaused(false);
                    await svc.StartCaptureAsync(preset);
                }
            }
            finally
            {
                svc.Poll();
                setSnap(svc.Snapshot());
            }
        }

        async void Marker()
        {
            await svc.AddMarkerAsync("复现打点");
            svc.Poll();
            setSnap(svc.Snapshot());
        }

        async void Shot()
        {
            await svc.CaptureScreenshotAsync();
            setSnap(svc.Snapshot());
        }

        async void RefreshDevices()
        {
            await svc.RefreshDevicesAsync();
            setSnap(svc.Snapshot());
        }

        void SelectLink(int tid)
        {
            svc.SelectLink(tid);
            svc.Poll();
            var next = svc.Snapshot();
            setSnap(next);
            if (paused)
                setFrozenLogs(svc.FilterLogs(level, keyword));
        }

        void UpdateLevel(string nextLevel)
        {
            setLevel(nextLevel);
            if (paused)
                setFrozenLogs(svc.FilterLogs(nextLevel, keyword));
        }

        void UpdateKeyword(string nextKeyword)
        {
            setKeyword(nextKeyword);
            if (paused)
                setFrozenLogs(svc.FilterLogs(level, nextKeyword));
        }

        void TogglePaused(bool nextPaused)
        {
            if (nextPaused)
                setFrozenLogs(svc.FilterLogs(level, keyword));
            setPaused(nextPaused);
        }

        void ClearLogs()
        {
            svc.ClearLogs();
            if (paused)
                setFrozenLogs(Array.Empty<LogRow>());
            setSnap(svc.Snapshot());
        }

        void JumpToErrors()
        {
            setPaused(false);
            setActiveTab(0);
            setLevel("E");
            setKeyword("");
        }

        void PreviewScreenshot(string path)
        {
            svc.PreviewScreenshot(path);
            setMirrorCollapsed(false);
            setSnap(svc.Snapshot());
        }

        void CycleTheme()
        {
            setThemeMode(themeMode switch
            {
                ElementTheme.Default => ElementTheme.Light,
                ElementTheme.Light => ElementTheme.Dark,
                _ => ElementTheme.Default,
            });
        }

        var (themeGlyph, themeLabel) = themeMode switch
        {
            ElementTheme.Light => ("\uE706", "浅色"),
            ElementTheme.Dark => ("\uE708", "深色"),
            _ => ("\uE790", "自动"),
        };

        var displayedLogs = paused ? frozenLogs : svc.FilterLogs(level, keyword);
        var hasDevice = snap.Devices.Count > 0;

        var titleBar = (TitleBar("DroidTrace") with
        {
            Subtitle = snap.StatusText,
            RightHeader = HStack(4,
                Button(HStack(4, UiKit.Glyph(themeGlyph, 12), Caption(themeLabel)), CycleTheme)
                    .SubtleButton()
                    .AutomationName("切换界面主题")
                    .ToolTip("切换主题：跟随系统 / 浅色 / 深色"),
                Button(UiKit.Glyph("\uE72C", 12), RefreshDevices)
                    .SubtleButton()
                    .IsEnabled(!snap.IsBusy)
                    .AutomationName("刷新设备列表")
                    .ToolTip("重新扫描已连接的 ADB 设备"),
                Button(UiKit.Glyph("\uE701", 12), () => setShowWireless(true))
                    .SubtleButton()
                    .AutomationName("打开无线连接与配对")
                    .ToolTip("无线连接与配对"))
                .Padding(0, 0, 8, 0),
        }).Grid(row: 0);

        var noticeBanner = !string.IsNullOrWhiteSpace(snap.NoticeText)
            ? InfoBar(snap.NoticeIsError ? "提示" : "状态", snap.NoticeText)
                .Severity(snap.NoticeIsError ? InfoBarSeverity.Error : InfoBarSeverity.Informational)
                .IsClosable(true)
                .Closed(() =>
                {
                    svc.DismissNotice();
                    setSnap(svc.Snapshot());
                })
                .Margin(12, 4, 12, 4)
                .Grid(row: 2)
            : null;

        var workspaceColumns = mirrorCollapsed
            ? new[] { GridSize.Auto, GridSize.Star() }
            : new[] { GridSize.Px(356), GridSize.Star() };

        var mainWorkspace = Grid(
            columns: workspaceColumns,
            rows: [GridSize.Star()],
            MirrorPlaceholderPanel.Render(
                hasDevice,
                snap.IsBusy,
                snap.LastScreenshot,
                mirrorCollapsed,
                () => setMirrorCollapsed(!mirrorCollapsed),
                Shot,
                key => { _ = svc.SendKeyAsync(key); }).Grid(column: 0),
            LogViewerPanel.Render(
                snap,
                displayedLogs,
                activeTab,
                level,
                keyword,
                paused,
                setActiveTab,
                UpdateLevel,
                UpdateKeyword,
                TogglePaused,
                ClearLogs,
                PreviewScreenshot).Grid(column: 1))
            .Set(g => g.ColumnSpacing = 12)
            .Padding(12, 4, 12, 8)
            .Grid(row: 3);

        var baseShell = Grid(
            columns: [GridSize.Star()],
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Auto, GridSize.Star(), GridSize.Auto],
            titleBar,
            DeviceStrip.Render(snap, SelectLink, () => setShowWireless(true), RefreshDevices).Grid(row: 1),
            noticeBanner,
            mainWorkspace,
            CaptureControlBar.Render(
                snap,
                preset,
                redact,
                p => { svc.Preset = p; setPreset(p); },
                r => { svc.RedactEnabled = r; setRedact(r); },
                ToggleCapture,
                Marker,
                JumpToErrors)
                .Margin(12, 0, 12, 12)
                .Grid(row: 4));

        Element BuildOverlay(Element dialog, Action onDismiss) =>
            Grid(
                columns: [GridSize.Star()],
                rows: [GridSize.Star()],
                Border(Empty())
                    .Background(Theme.SmokeFill)
                    .OnPointerPressed((_, _) => onDismiss())
                    .Grid(row: 0),
                Border(dialog)
                    .Center()
                    .Padding(16)
                    .Grid(row: 0))
                .Grid(row: 0);

        var rootLayers = Grid(
            columns: [GridSize.Star()],
            rows: [GridSize.Star()],
            baseShell.Grid(row: 0),
            When(showWireless, () => BuildOverlay(
                Component<WirelessConnectDialog, WirelessDialogProps>(
                    new WirelessDialogProps(() => setShowWireless(false))),
                () => setShowWireless(false))),
            When(export is not null, () => BuildOverlay(
                Component<ExportResultDialog, ExportDialogProps>(
                    new ExportDialogProps(export!, () => setExport(null))),
                () => setExport(null))));

        var markerCommand = new Command
        {
            Label = "时间轴打点",
            Execute = Marker,
            CanExecute = snap.Capturing && !snap.IsBusy,
            Accelerator = Accelerator(VirtualKey.F9),
        };

        return CommandHost([markerCommand], rootLayers)
            .Backdrop(BackdropKind.Mica)
            .RequestedTheme(themeMode);
    }
}
