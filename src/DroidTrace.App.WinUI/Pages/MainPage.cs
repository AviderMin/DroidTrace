using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Layout;
using Microsoft.UI.Xaml;
using Windows.System;
using static Microsoft.UI.Reactor.Factories;
using DroidTrace.App.WinUI.Components;
using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Pages;

/// <summary>主工作区：设备条 / 投屏+日志分屏 / 控制栏，外加无线与导出弹窗浮层。</summary>
public sealed class MainPage : Component
{
    public override Element Render()
    {
        var svc = global::App.Workspace;
        var (snap, setSnap) = UseState(svc.Snapshot());
        var (level, setLevel) = UseState("ALL");
        var (keyword, setKeyword) = UseState("");
        var (paused, setPaused) = UseState(false);
        var (showWireless, setShowWireless) = UseState(false);
        var (export, setExport) = UseState<ExportVm?>(null);

        UseEffect(() =>
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            timer.Tick += (_, _) =>
            {
                if (paused)
                    return;
                svc.Poll();
                setSnap(svc.Snapshot());
            };
            timer.Start();
            return () => timer.Stop();
        }, paused);

        async void Toggle()
        {
            try
            {
                if (snap.Capturing)
                {
                    var e = await svc.StopCaptureAsync();
                    if (e is not null)
                        setExport(e);
                }
                else
                {
                    await svc.StartCaptureAsync(svc.Preset);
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

        var logs = svc.FilterLogs(level, keyword);

        var content = FlexColumn(
            TitleBar("DroidTrace").Flex(shrink: 0),
            DeviceStrip.Render(snap,
                tid => { svc.SelectDevice(tid); setSnap(svc.Snapshot()); },
                () => setShowWireless(true)).Flex(shrink: 0),
            HStack(12,
                Border(MirrorPlaceholderPanel.Render(snap.LastScreenshot, Shot, key => { _ = svc.SendKeyAsync(key); }))
                    .Flex(grow: 1, basis: 1),
                Border(LogViewerPanel.Render(logs, level, keyword, paused, setLevel, setKeyword, setPaused))
                    .Flex(grow: 1, basis: 1)
            ).Flex(grow: 1, basis: 0),
            CaptureControlBar.Render(snap, svc.Preset, svc.RedactEnabled, p => { svc.Preset = p; }, r => { svc.RedactEnabled = r; }, Toggle, Marker).Flex(shrink: 0)
        ).OnKeyDown((s, e) =>
        {
            if (e.Key == VirtualKey.F9)
            {
                e.Handled = true;
                Marker();
            }
        });

        Element Overlay(Element child) =>
            Border(child.HAlign(HorizontalAlignment.Center).VAlign(VerticalAlignment.Center))
                .Background("#66000000");

        var overlayChildren = new Element[]
        {
            content.Grid(row: 0, column: 0),
            When(showWireless, () => Overlay(Component<WirelessConnectDialog, WirelessDialogProps>(
                    new WirelessDialogProps(() => setShowWireless(false))))
                .Grid(row: 0, column: 0)),
            When(export is not null, () => Overlay(Component<ExportResultDialog, ExportDialogProps>(
                    new ExportDialogProps(export!, () => setExport(null))))
                .Grid(row: 0, column: 0)),
        };

        return Grid([GridSize.Star()], [GridSize.Star()], overlayChildren)
            .Backdrop(BackdropKind.Mica);
    }
}
