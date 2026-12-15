using Windows.System;
using DroidTrace.App.WinUI.Components;
using DroidTrace.App.WinUI.Services;
using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Pages;

/// <summary>主工作区：Mica 窗口骨架 / 精简顶栏 / 设备聚合卡片 / 画面与日志双栏 / 底部控制栏 / F9 全局快捷键。</summary>
public sealed class MainPage : Component
{
    public override Element Render()
    {
        var svc = global::App.Workspace;
        var window = UseWindow();
        var systemScheme = UseColorScheme();
        var (snap, setSnap) = UseState(svc.Snapshot());
        var (logTick, setLogTick) = UseState(svc.LogVersion);
        var (perfTick, setPerfTick) = UseState(svc.PerfVersion);
        var (activeTab, setActiveTab) = UseState(0);
        var (level, setLevel) = UseState("ALL");
        var (keyword, setKeyword) = UseState("");
        var (paused, setPaused) = UseState(false);
        var (perfPaused, setPerfPaused) = UseState(false);
        var (frozenLogs, setFrozenLogs) = UseState<IReadOnlyList<LogRow>>(Array.Empty<LogRow>());
        var (frozenPerf, setFrozenPerf) = UseState(PerfSnapshotVm.Empty);
        var (preset, setPreset) = UseState(svc.Preset);
        var (redact, setRedact) = UseState(svc.RedactEnabled);
        var (mirrorCollapsed, setMirrorCollapsed) = UseState(false);
        var (showWireless, setShowWireless) = UseState(false);
        var (showSettings, setShowSettings) = UseState(false);
        var (rootGuideDevice, setRootGuideDevice) = UseState<DeviceVm?>(null);
        var (export, setExport) = UseState<ExportVm?>(null);
        var (themeMode, setThemeMode) = UseState(AppSettings.ToElementTheme(svc.Settings.ThemeMode));

        var matchesSystem = themeMode == ElementTheme.Default
            || (themeMode == ElementTheme.Dark && systemScheme == ColorScheme.Dark)
            || (themeMode == ElementTheme.Light && systemScheme == ColorScheme.Light);

        var lastStateVer = UseRef(-1L);
        var lastLogVer = UseRef(-1L);
        var lastPerfVer = UseRef(-1L);
        var lastTickSec = UseRef(-1L);
        var capturingRef = UseRef(snap.Capturing);
        var pausedRef = UseRef(paused);
        var perfPausedRef = UseRef(perfPaused);
        var activeTabRef = UseRef(activeTab);
        var mirrorDownX = UseRef(double.NaN);
        var mirrorDownY = UseRef(double.NaN);
        var mirrorDownTick = UseRef(0L);
        capturingRef.Current = snap.Capturing;
        pausedRef.Current = paused;
        perfPausedRef.Current = perfPaused;
        activeTabRef.Current = activeTab;

        void MirrorDown(double nx, double ny)
        {
            mirrorDownX.Current = nx;
            mirrorDownY.Current = ny;
            mirrorDownTick.Current = Environment.TickCount64;
        }

        void MirrorUp(double nx, double ny)
        {
            if (double.IsNaN(mirrorDownX.Current))
                return;

            var sx = mirrorDownX.Current;
            var sy = mirrorDownY.Current;
            var elapsed = Environment.TickCount64 - mirrorDownTick.Current;
            mirrorDownX.Current = double.NaN;

            var dx = nx - sx;
            var dy = ny - sy;
            if (dx * dx + dy * dy < 0.0004)
                svc.TapNormalized(nx, ny);
            else
                svc.SwipeNormalized(sx, sy, nx, ny, (int)Math.Clamp(elapsed, 80, 2000));
        }

        // 同步 WinUI 窗口根主题与系统标题栏主题（修复深色模式三键与弹层不一致问题）
        UseEffect(() =>
        {
            var win = window ?? ReactorApp.PrimaryWindow;
            if (win?.NativeWindow.Content is FrameworkElement rootFe)
                rootFe.RequestedTheme = themeMode;

            try
            {
                if (win?.AppWindow.TitleBar is { } titleBar)
                {
                    titleBar.PreferredTheme = themeMode switch
                    {
                        ElementTheme.Light => Microsoft.UI.Windowing.TitleBarTheme.Light,
                        ElementTheme.Dark => Microsoft.UI.Windowing.TitleBarTheme.Dark,
                        _ => Microsoft.UI.Windowing.TitleBarTheme.UseDefaultAppMode,
                    };
                }
            }
            catch
            {
                // 避免特定窗口初始化时序下 PreferredTheme 抛出 E_INVALIDARG
            }
        }, themeMode);

        // 版本号驱动的轻量 UI 刷新定时器：无状态/日志变更且未录制时零重绘。
        UseEffect(() =>
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (_, _) =>
            {
                svc.Poll();
                var sv = svc.StateVersion;
                var lv = svc.LogVersion;
                var pv = svc.PerfVersion;
                var nowSec = DateTimeOffset.Now.ToUnixTimeSeconds();

                var stateChanged = sv != lastStateVer.Current
                                   || (capturingRef.Current && nowSec != lastTickSec.Current);
                var logsChanged = !pausedRef.Current && lv != lastLogVer.Current;
                var perfChanged = activeTabRef.Current == 3 && !perfPausedRef.Current && pv != lastPerfVer.Current;

                if (stateChanged || logsChanged)
                {
                    lastStateVer.Current = sv;
                    lastTickSec.Current = nowSec;
                    setSnap(svc.Snapshot());
                }

                if (logsChanged)
                {
                    lastLogVer.Current = lv;
                    setLogTick(lv);
                }

                if (perfChanged)
                {
                    lastPerfVer.Current = pv;
                    setPerfTick(pv);
                }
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
            catch (Exception ex)
            {
                svc.SetNotice($"操作失败：{ex.Message}", isError: true);
            }
            finally
            {
                svc.Poll();
                setSnap(svc.Snapshot());
            }
        }

        async void Marker()
        {
            try
            {
                await svc.AddMarkerAsync("复现打点");
                svc.Poll();
                setSnap(svc.Snapshot());
            }
            catch (Exception ex)
            {
                svc.SetNotice($"打点失败：{ex.Message}", isError: true);
            }
        }

        async void Shot()
        {
            try
            {
                await svc.CaptureScreenshotAsync();
                setSnap(svc.Snapshot());
            }
            catch (Exception ex)
            {
                svc.SetNotice($"截屏失败：{ex.Message}", isError: true);
            }
        }

        async void RefreshDevices()
        {
            try
            {
                await svc.RefreshDevicesAsync();
                setSnap(svc.Snapshot());
            }
            catch (Exception ex)
            {
                svc.SetNotice($"刷新设备失败：{ex.Message}", isError: true);
            }
        }

        void SelectLink(int tid)
        {
            svc.SelectLink(tid);
            svc.Poll();
            setSnap(svc.Snapshot());
            if (paused)
                setFrozenLogs(svc.FilterLogs(level, keyword));
            if (perfPaused)
                setFrozenPerf(svc.GetPerfSnapshot());
        }

        void ClickDeviceModel(DeviceVm device)
        {
            svc.SelectLink(device.ActiveTransportId);
            svc.Poll();
            try
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(device.CopySummaryText);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
                svc.SetNotice($"已选中并复制 {device.Model} 基本信息到剪贴板。");
            }
            catch (Exception ex)
            {
                svc.SetNotice($"已选中 {device.Model}，但复制到剪贴板失败：{ex.Message}", isError: true);
            }
            setSnap(svc.Snapshot());
            if (paused)
                setFrozenLogs(svc.FilterLogs(level, keyword));
            if (perfPaused)
                setFrozenPerf(svc.GetPerfSnapshot());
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

        void SelectWorkspaceTab(int nextTab)
        {
            setActiveTab(nextTab);
            if (nextTab == 3 && !perfPaused)
            {
                var pv = svc.PerfVersion;
                lastPerfVer.Current = pv;
                setPerfTick(pv);
            }
        }

        void TogglePerfPaused(bool nextPaused)
        {
            if (nextPaused)
                setFrozenPerf(svc.GetPerfSnapshot());
            setPerfPaused(nextPaused);
        }

        void ClearPerf()
        {
            svc.ClearPerfSamples();
            var pv = svc.PerfVersion;
            lastPerfVer.Current = pv;
            setPerfTick(pv);
            if (perfPaused)
                setFrozenPerf(svc.GetPerfSnapshot());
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

        var liveFilteredLogs = UseMemo(
            () => svc.FilterLogs(level, keyword),
            snap.SelectedTransportId ?? -1,
            logTick,
            level,
            keyword);
        var displayedLogs = paused ? frozenLogs : liveFilteredLogs;
        var livePerf = UseMemo(
            () => svc.GetPerfSnapshot(),
            snap.SelectedTransportId ?? -1,
            perfTick);
        var displayedPerf = perfPaused ? frozenPerf : livePerf;
        var hasDevice = snap.Devices.Count > 0;

        var titleBar = (TitleBar("DroidTrace") with
        {
            Subtitle = snap.StatusText,
            RightHeader = HStack(4,
                Button(UiKit.Glyph("\uE701", 14), () => setShowWireless(true))
                    .SubtleButton()
                    .AutomationName("无线连接与配对")
                    .ToolTip("无线连接与配对（mDNS / IP 直连 / 配对码）"),
                Button(UiKit.Glyph("\uE72C", 14), RefreshDevices)
                    .SubtleButton()
                    .IsEnabled(!snap.IsBusy)
                    .AutomationName("刷新设备列表")
                    .ToolTip("重新扫描已连接的 ADB 设备"),
                Button(UiKit.Glyph("\uE713", 14), () => setShowSettings(true))
                    .SubtleButton()
                    .AutomationName("打开应用设置")
                    .ToolTip("外观主题、默认采集行为、导出路径与 AI (CLI / MCP) 接入"))
                .Padding(0, 0, 8, 0),
        }).Grid(row: 0);

        var workspaceColumns = mirrorCollapsed
            ? new[] { GridSize.Auto, GridSize.Star() }
            : new[] { GridSize.Px(356), GridSize.Star() };

        var mainWorkspace = Grid(
            columns: workspaceColumns,
            rows: [GridSize.Star()],
            MirrorPlaceholderPanel.Render(
                hasDevice,
                snap.IsBusy,
                snap.ScreenshotLoading,
                snap.LastScreenshot,
                snap.ScreenshotError,
                snap.LiveMirrorFrame,
                snap.LiveMirrorWidth,
                snap.LiveMirrorHeight,
                snap.LiveMirrorVersion,
                MirrorDown,
                MirrorUp,
                mirrorCollapsed,
                () => setMirrorCollapsed(!mirrorCollapsed),
                Shot,
                err =>
                {
                    svc.ReportScreenshotRenderError($"画面解码失败：{err}");
                    setSnap(svc.Snapshot());
                }).Grid(column: 0),
            LogViewerPanel.Render(
                snap,
                displayedLogs,
                displayedPerf,
                activeTab,
                level,
                keyword,
                paused,
                perfPaused,
                SelectWorkspaceTab,
                UpdateLevel,
                UpdateKeyword,
                TogglePaused,
                TogglePerfPaused,
                ClearLogs,
                ClearPerf,
                PreviewScreenshot).Grid(column: 1))
            .Set(g => g.ColumnSpacing = 12)
            .Padding(12, 4, 12, 8)
            .Grid(row: 2);

        var baseShell = Grid(
            columns: [GridSize.Star()],
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Star(), GridSize.Auto],
            titleBar,
            DeviceStrip.Render(
                snap,
                ClickDeviceModel,
                SelectLink,
                d => setRootGuideDevice(d),
                RefreshDevices).Grid(row: 1),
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
                .Grid(row: 3));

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
            When(showSettings, () => BuildOverlay(
                Component<SettingsDialog, SettingsDialogProps>(
                    new SettingsDialogProps(
                        () =>
                        {
                            setShowSettings(false);
                            setPreset(svc.Preset);
                            setRedact(svc.RedactEnabled);
                            setSnap(svc.Snapshot());
                        },
                        setThemeMode)),
                () => setShowSettings(false))),
            When(rootGuideDevice is not null, () =>
            {
                var latest = snap.Devices.FirstOrDefault(x => x.SerialNo == rootGuideDevice!.SerialNo) ?? rootGuideDevice!;
                return BuildOverlay(
                    Component<RootGuideDialog, RootGuideDialogProps>(
                        new RootGuideDialogProps(latest, () =>
                        {
                            setRootGuideDevice(null);
                            setSnap(svc.Snapshot());
                        })),
                    () =>
                    {
                        setRootGuideDevice(null);
                        setSnap(svc.Snapshot());
                    });
            }),
            When(export is not null, () => BuildOverlay(
                Component<ExportResultDialog, ExportDialogProps>(
                    new ExportDialogProps(export!, () => setExport(null))),
                () => setExport(null))),
            ToastOverlay.Render(snap.Toasts, id =>
            {
                svc.DismissToast(id);
                setSnap(svc.Snapshot());
            }))
            .RequestedTheme(themeMode)
            .WithKey($"theme_{themeMode}");

        // 应用主题与系统主题不一致时，用 SolidBackground 遮盖系统 Mica 底色，避免深色白字透出浅色桌面云母
        if (!matchesSystem)
            rootLayers = rootLayers.Background(Theme.SolidBackground);

        var markerCommand = new Command
        {
            Label = "时间轴打点",
            Execute = Marker,
            CanExecute = snap.Capturing && !snap.IsBusy,
            Accelerator = Accelerator(VirtualKey.F9),
        };

        return CommandHost([markerCommand], rootLayers)
            .Backdrop(BackdropKind.Mica);
    }
}
