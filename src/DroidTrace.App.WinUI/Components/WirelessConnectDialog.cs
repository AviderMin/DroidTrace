using DroidTrace.Core.Adb;

namespace DroidTrace.App.WinUI.Components;

public sealed record WirelessDialogProps(Action Close);

/// <summary>无线连接/配对弹窗：mDNS 发现、IP 直连/配对、USB 一键转无线（Acrylic 浮层）。</summary>
public sealed class WirelessConnectDialog : Component<WirelessDialogProps>
{
    public override Element Render()
    {
        var svc = global::App.Workspace;
        var close = Props.Close;
        var (host, setHost) = UseState("192.168.1.100");
        var (port, setPort) = UseState("5555");
        var (code, setCode) = UseState("");
        var (scanning, setScanning) = UseState(false);
        var (busy, setBusy) = UseState(false);
        var (status, setStatus) = UseState("可先扫描局域网 mDNS 服务，或直接输入设备 IP/端口连接；Android 11+ 请先输入配对码。");
        var (severity, setSeverity) = UseState(InfoBarSeverity.Informational);
        var (services, setServices) = UseState<IReadOnlyList<MdnsService>>(Array.Empty<MdnsService>());

        async void Discover()
        {
            if (scanning) return;
            setScanning(true);
            try
            {
                var list = await svc.ListMdnsAsync();
                setServices(list);
                setSeverity(list.Count > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Informational);
                setStatus(list.Count > 0
                    ? $"发现 {list.Count} 个无线调试服务，点击下方任意条目可自动填入 IP 与端口。"
                    : "未扫描到广播中的无线调试服务，请确认手机与电脑处于同一局域网并开启「无线调试」。");
            }
            catch (Exception ex)
            {
                setSeverity(InfoBarSeverity.Error);
                setStatus("mDNS 扫描失败：" + ex.Message);
            }
            finally
            {
                setScanning(false);
            }
        }

        async void Connect()
        {
            if (busy) return;
            setBusy(true);
            try
            {
                var r = await svc.ConnectWirelessAsync(host.Trim(), ParsePort(port));
                setSeverity(r.IsSuccess ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
                setStatus($"{r.Status}: {r.Message}");
            }
            catch (Exception ex)
            {
                setSeverity(InfoBarSeverity.Error);
                setStatus("连接失败：" + ex.Message);
            }
            finally
            {
                setBusy(false);
            }
        }

        async void Disconnect()
        {
            if (busy) return;
            setBusy(true);
            try
            {
                var r = await svc.DisconnectWirelessAsync(host.Trim(), ParsePort(port));
                setSeverity(r.IsSuccess ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
                setStatus($"{r.Status}: {r.Message}");
            }
            catch (Exception ex)
            {
                setSeverity(InfoBarSeverity.Error);
                setStatus("断开失败：" + ex.Message);
            }
            finally
            {
                setBusy(false);
            }
        }

        async void Pair()
        {
            if (busy) return;
            setBusy(true);
            try
            {
                var r = await svc.PairAsync(host.Trim(), ParsePort(port), code.Trim());
                setSeverity(r.Success ? InfoBarSeverity.Success : InfoBarSeverity.Error);
                setStatus(r.Success ? "配对成功：" + r.Message : "配对失败：" + r.Message);
            }
            catch (Exception ex)
            {
                setSeverity(InfoBarSeverity.Error);
                setStatus("配对失败：" + ex.Message);
            }
            finally
            {
                setBusy(false);
            }
        }

        async void ToTcp()
        {
            if (busy) return;
            setBusy(true);
            try
            {
                var r = await svc.EnableTcpIpAsync(5555);
                if (r is null)
                {
                    setSeverity(InfoBarSeverity.Warning);
                    setStatus("请先在主界面选中一台已通过 USB 连接的设备。");
                }
                else
                {
                    setSeverity(r.IsSuccess ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
                    setStatus($"{r.Status}: {r.Message}");
                }
            }
            catch (Exception ex)
            {
                setSeverity(InfoBarSeverity.Error);
                setStatus("转无线失败：" + ex.Message);
            }
            finally
            {
                setBusy(false);
            }
        }

        var header = Grid(
            columns: [GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            HStack(8,
                UiKit.Glyph("\uE701", 18).Foreground(Theme.AccentText).VAlign(VerticalAlignment.Center),
                Subtitle("无线连接与配对").VAlign(VerticalAlignment.Center))
                .Grid(column: 0),
            Button(UiKit.Glyph("\uE711"), close)
                .SubtleButton()
                .AutomationName("关闭无线连接窗口")
                .Grid(column: 1))
            .Set(g => g.ColumnSpacing = 12);

        var serviceButtons = services
            .Select(sv =>
            {
                var isPair = sv.Type.Contains("pairing", StringComparison.OrdinalIgnoreCase);
                return (Element)Button(
                    Grid(
                        columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto],
                        rows: [GridSize.Auto],
                        UiKit.Badge(
                            isPair ? "配对端口" : "调试端口",
                            isPair ? Theme.SystemCautionBackground : Theme.SystemAttentionBackground,
                            isPair ? Theme.SystemCaution : Theme.SystemAttention)
                            .Grid(column: 0),
                        BodyStrong(sv.Name)
                            .TextTrimming(TextTrimming.CharacterEllipsis)
                            .ToolTip(sv.Name)
                            .VAlign(VerticalAlignment.Center)
                            .Grid(column: 1),
                        Caption($"{sv.Ip}:{sv.Port}")
                            .Foreground(Theme.SecondaryText)
                            .FontFamily(UiKit.MonoFont)
                            .VAlign(VerticalAlignment.Center)
                            .Grid(column: 2))
                        .Set(g => g.ColumnSpacing = 8),
                    () =>
                    {
                        setHost(sv.Ip ?? host);
                        setPort(sv.Port.ToString());
                    })
                    .HAlign(HorizontalAlignment.Stretch)
                    .HorizontalContentAlignment(HorizontalAlignment.Stretch)
                    .AutomationName($"填入无线服务 {sv.Name}")
                    .WithKey($"{sv.Name}_{sv.Port}");
            })
            .ToArray();

        var mdnsSection = VStack(8,
            Grid(
                columns: [GridSize.Star(), GridSize.Auto],
                rows: [GridSize.Auto],
                VStack(4,
                    BodyStrong("1. 局域网 mDNS 自动发现"),
                    Caption("在手机「开发者选项 -> 无线调试」中开启后点击扫描")
                        .Foreground(Theme.SecondaryText))
                    .Grid(column: 0),
                Button(
                    scanning
                        ? HStack(8, ProgressRing().IsActive(true).Size(12, 12), TextBlock("扫描中…"))
                        : HStack(8, UiKit.Glyph("\uE721"), TextBlock("扫描服务")),
                    Discover)
                    .IsEnabled(!scanning)
                    .AutomationName("扫描局域网 mDNS 无线调试服务")
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 1))
                .Set(g => g.ColumnSpacing = 12),
            services.Count > 0
                ? Border(ScrollView(VStack(4, serviceButtons)).MaxHeight(136))
                    .Background(Theme.LayerFill)
                    .WithBorder(Theme.SurfaceStroke, 1)
                    .CornerRadius(8)
                    .Padding(8)
                : null);

        var manualSection = VStack(8,
            BodyStrong("2. 手动直连 / Android 11+ 配对"),
            Grid(
                columns: [GridSize.Star(2), GridSize.Star(), GridSize.Star()],
                rows: [GridSize.Auto],
                TextBox(host, setHost, "192.168.1.100", "设备 IP")
                    .AutomationName("设备 IP")
                    .Grid(column: 0),
                TextBox(port, setPort, "5555", "端口")
                    .AutomationName("端口")
                    .Grid(column: 1),
                TextBox(code, setCode, "6 位数字", "配对码 (可选)")
                    .AutomationName("配对码")
                    .Grid(column: 2))
                .Set(g => g.ColumnSpacing = 8),
            HStack(8,
                Button("连接设备", Connect).AccentButton().IsEnabled(!busy),
                Button("配对设备", Pair).IsEnabled(!busy && !string.IsNullOrWhiteSpace(code)),
                Button("断开连接", Disconnect).IsEnabled(!busy)));

        var usbSection = Grid(
            columns: [GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            VStack(4,
                BodyStrong("3. USB 一键转无线调试"),
                Caption("对当前选中设备开启 tcpip:5555 并尝试自动建立无线链路")
                    .Foreground(Theme.SecondaryText))
                .Grid(column: 0),
            Button("一键转无线 (5555)", ToTcp)
                .IsEnabled(!busy)
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 1))
            .Set(g => g.ColumnSpacing = 12);

        var body = VStack(12,
            header,
            UiKit.HorizontalDivider(),
            mdnsSection,
            UiKit.HorizontalDivider(),
            manualSection,
            UiKit.HorizontalDivider(),
            usbSection,
            InfoBar("状态", status).Severity(severity).IsClosable(false)
        ).Padding(20);

        return Border(body)
            .Background(Theme.Ref("AcrylicBackgroundFillColorDefaultBrush"))
            .WithBorder(Theme.Ref("SurfaceStrokeColorFlyoutBrush"), 1)
            .CornerRadius(8)
            .MinWidth(600)
            .MaxWidth(760)
            .Translation(0, 0, 32)
            .Set(b =>
            {
                b.Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow();
                b.BackgroundSizing = BackgroundSizing.InnerBorderEdge;
            });
    }

    private static int ParsePort(string s) => int.TryParse(s, out var p) ? p : 5555;
}
