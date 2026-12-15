using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Adb;
using Microsoft.UI.Xaml.Media.Imaging;

namespace DroidTrace.App.WinUI.Components;

public sealed record WirelessDialogProps(Action Close);

/// <summary>
/// 无线调试连接与配对弹窗（三栏清晰分离）：
/// 1. 扫码配对（Android 11+：标准 WIFI:T:ADB 二维码 + 后台 mDNS 自动配对并自动直连）
/// 2. 配对码配对（独立的 配对 IP + 配对端口 + 6 位配对码，支持粘贴 ip:port 自动拆分）
/// 3. IP 直连 / USB 转无线（独立的 调试 IP + 调试端口、局域网调试设备一键直连、tcpip:5555）
/// </summary>
public sealed class WirelessConnectDialog : Component<WirelessDialogProps>
{
    private sealed record QrSession(string ServiceName, string Password, string Payload, bool[,] Matrix);

    private static QrSession CreateQrSession()
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant();
        var password = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
        var service = $"ADB_WIFI_DroidTrace_{id}";
        var payload = QrCodeEncoder.BuildAdbPairingPayload(service, password);
        var matrix = QrCodeEncoder.Encode(payload);
        return new QrSession(service, password, payload, matrix);
    }

    public override Element Render()
    {
        var svc = global::App.Workspace;
        var close = Props.Close;

        // 0 = 扫码配对, 1 = 配对码配对, 2 = IP 直连
        var (tab, setTab) = UseState(0);

        // 扫码配对会话（仅在首次挂载时生成，避免每次重绘重新生成二维码）
        var qrInitRef = UseRef<QrSession?>(null);
        qrInitRef.Current ??= CreateQrSession();
        var (qrSession, setQrSession) = UseState(qrInitRef.Current);
        var (qrStage, setQrStage) = UseState("正在监听局域网设备扫码…");
        var (qrBusy, setQrBusy) = UseState(false);

        // 配对码配对独立表单（新 IP + 新配对端口 + 6 位配对码）
        var (pairHost, setPairHost) = UseState("");
        var (pairPort, setPairPort) = UseState("");
        var (pairCode, setPairCode) = UseState("");

        // 调试直连独立表单（无线调试主页显示的 IP + 调试端口）
        var (connHost, setConnHost) = UseState("");
        var (connPort, setConnPort) = UseState("");

        // mDNS 发现列表（自动区分 配对服务 与 调试连接服务）
        var (scanning, setScanning) = UseState(false);
        var (busy, setBusy) = UseState(false);
        var (services, setServices) = UseState<IReadOnlyList<MdnsService>>(Array.Empty<MdnsService>());

        var tabRef = UseRef(tab);
        var qrRef = UseRef(qrSession);
        var qrWorkingRef = UseRef(false);
        var disposedRef = UseRef(false);
        tabRef.Current = tab;
        qrRef.Current = qrSession;

        // 打开弹窗时自动扫描一次，并在「扫码配对」页持续轻量轮询 mDNS 监听手机扫码
        UseEffect(() =>
        {
            disposedRef.Current = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };

            async Task PollMdnsAsync()
            {
                if (disposedRef.Current || qrWorkingRef.Current)
                    return;

                try
                {
                    var list = await svc.ListMdnsAsync();
                    if (disposedRef.Current)
                        return;
                    setServices(list);

                    if (tabRef.Current != 0)
                        return;

                    var currentQr = qrRef.Current;
                    var pairingTarget = list.FirstOrDefault(s =>
                        IsPairingService(s)
                        && !string.IsNullOrWhiteSpace(s.Ip)
                        && s.Port > 0
                        && s.Name.Contains(currentQr.ServiceName, StringComparison.OrdinalIgnoreCase));

                    if (pairingTarget is null)
                        return;

                    qrWorkingRef.Current = true;
                    setQrBusy(true);
                    setQrStage($"检测到手机扫码（{pairingTarget.Ip}:{pairingTarget.Port}），正在自动配对…");

                    try
                    {
                        var pairRes = await svc.PairAsync(pairingTarget.Ip!, pairingTarget.Port, currentQr.Password);
                        if (disposedRef.Current)
                            return;

                        if (!pairRes.Success)
                        {
                            setQrStage($"配对失败：{pairRes.Message}，可点击刷新二维码重试。");
                            svc.ShowToast($"扫码配对失败：{pairRes.Message}", ToastKind.Error);
                            return;
                        }

                        setQrStage("配对成功！正在自动查找调试端口并建立连接…");
                        var connected = await TryAutoConnectByIpAsync(svc, pairingTarget.Ip!, () => disposedRef.Current);
                        if (disposedRef.Current)
                            return;

                        if (connected is { } endpoint)
                        {
                            setQrStage($"已配对并连接 {endpoint}");
                            svc.ShowToast($"扫码配对并成功连接设备 {endpoint}！", ToastKind.Success);
                            close();
                        }
                        else
                        {
                            setConnHost(pairingTarget.Ip!);
                            setTab(2);
                            svc.ShowToast("扫码配对成功！请输入手机「无线调试」主页显示的调试端口完成连接。", ToastKind.Success);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!disposedRef.Current)
                        {
                            setQrStage($"扫码配对异常：{ex.Message}");
                            svc.ShowToast($"扫码配对失败：{ex.Message}", ToastKind.Error);
                        }
                    }
                    finally
                    {
                        qrWorkingRef.Current = false;
                        if (!disposedRef.Current)
                            setQrBusy(false);
                    }
                }
                catch
                {
                    // 轮询 mDNS 瞬时异常忽略，避免刷屏
                }
            }

            _ = PollMdnsAsync();
            timer.Tick += (_, _) => _ = PollMdnsAsync();
            timer.Start();

            return () =>
            {
                disposedRef.Current = true;
                timer.Stop();
            };
        });

        async void ManualDiscover()
        {
            if (scanning) return;
            setScanning(true);
            try
            {
                var list = await svc.ListMdnsAsync();
                setServices(list);
                svc.ShowToast(
                    list.Count > 0
                        ? $"已发现 {list.Count} 个局域网无线调试服务。"
                        : "未发现广播中的无线调试服务，请确认手机开启「无线调试」且与电脑在同一局域网。",
                    list.Count > 0 ? ToastKind.Success : ToastKind.Warning);
            }
            catch (Exception ex)
            {
                svc.ShowToast($"mDNS 扫描失败：{ex.Message}", ToastKind.Error);
            }
            finally
            {
                setScanning(false);
            }
        }

        void RefreshQr()
        {
            if (qrBusy) return;
            var next = CreateQrSession();
            qrRef.Current = next;
            setQrSession(next);
            setQrStage("二维码已刷新，正在监听局域网设备扫码…");
        }

        // 支持粘贴 "192.168.8.203:37123" 自动拆入 IP 与端口框
        void UpdatePairHost(string value)
        {
            if (TrySplitHostPort(value, out var h, out var p))
            {
                setPairHost(h);
                setPairPort(p);
            }
            else
            {
                setPairHost(value);
            }
        }

        void UpdateConnHost(string value)
        {
            if (TrySplitHostPort(value, out var h, out var p))
            {
                setConnHost(h);
                setConnPort(p);
            }
            else
            {
                setConnHost(value);
            }
        }

        async void PairWithCode()
        {
            if (busy) return;
            var ip = pairHost.Trim();
            if (string.IsNullOrWhiteSpace(ip))
            {
                svc.ShowToast("请输入配对弹窗中显示的设备 IP 地址。", ToastKind.Warning);
                return;
            }
            if (!TryParseValidPort(pairPort, out var port))
            {
                svc.ShowToast("请输入有效的配对端口（1~65535），注意不是主界面的调试端口。", ToastKind.Warning);
                return;
            }
            var code = pairCode.Trim();
            if (string.IsNullOrWhiteSpace(code))
            {
                svc.ShowToast("请输入 6 位无线配对码。", ToastKind.Warning);
                return;
            }

            setBusy(true);
            try
            {
                var r = await svc.PairAsync(ip, port, code);
                if (!r.Success)
                {
                    svc.ShowToast($"配对失败：{r.Message}", ToastKind.Error);
                    return;
                }

                svc.ShowToast("配对成功，正在尝试自动发现并连接调试端口…", ToastKind.Info);
                var endpoint = await TryAutoConnectByIpAsync(svc, ip, () => disposedRef.Current);
                if (endpoint is not null)
                {
                    svc.ShowToast($"配对并成功连接设备 {endpoint}！", ToastKind.Success);
                    close();
                }
                else
                {
                    // 自动把 IP 带入「IP 直连」页并切换，用户只需填手机主页的调试端口即可
                    setConnHost(ip);
                    setPairCode("");
                    setTab(2);
                    svc.ShowToast("配对成功！请填入手机「无线调试」主页显示的调试端口并点击连接。", ToastKind.Success);
                }
            }
            catch (Exception ex)
            {
                svc.ShowToast($"配对失败：{ex.Message}", ToastKind.Error);
            }
            finally
            {
                setBusy(false);
            }
        }

        async void ConnectManual(string targetHost, string targetPort)
        {
            if (busy) return;
            var ip = targetHost.Trim();
            if (string.IsNullOrWhiteSpace(ip))
            {
                svc.ShowToast("请输入设备 IP 地址。", ToastKind.Warning);
                return;
            }
            if (!TryParseValidPort(targetPort, out var port))
            {
                svc.ShowToast("请输入手机「无线调试」主页显示的调试端口（1~65535）。", ToastKind.Warning);
                return;
            }

            setBusy(true);
            try
            {
                var r = await svc.ConnectWirelessAsync(ip, port);
                svc.ShowToast($"{r.Status}: {r.Message}", r.IsSuccess ? ToastKind.Success : ToastKind.Warning);
                if (r.IsSuccess)
                    close();
            }
            catch (Exception ex)
            {
                svc.ShowToast($"连接失败：{ex.Message}", ToastKind.Error);
            }
            finally
            {
                setBusy(false);
            }
        }

        async void DisconnectManual()
        {
            if (busy) return;
            var ip = connHost.Trim();
            if (string.IsNullOrWhiteSpace(ip) || !TryParseValidPort(connPort, out var port))
            {
                svc.ShowToast("请输入要断开的设备 IP 与调试端口。", ToastKind.Warning);
                return;
            }

            setBusy(true);
            try
            {
                var r = await svc.DisconnectWirelessAsync(ip, port);
                svc.ShowToast($"{r.Status}: {r.Message}", r.IsSuccess ? ToastKind.Success : ToastKind.Warning);
            }
            catch (Exception ex)
            {
                svc.ShowToast($"断开失败：{ex.Message}", ToastKind.Error);
            }
            finally
            {
                setBusy(false);
            }
        }

        async void ToTcpIp()
        {
            if (busy) return;
            setBusy(true);
            try
            {
                var r = await svc.EnableTcpIpAsync(5555);
                if (r is null)
                {
                    svc.ShowToast("请先在主界面选中一台已通过 USB 连接的设备。", ToastKind.Warning);
                }
                else
                {
                    svc.ShowToast($"{r.Status}: {r.Message}", r.IsSuccess ? ToastKind.Success : ToastKind.Warning);
                    if (r.IsSuccess)
                        close();
                }
            }
            catch (Exception ex)
            {
                svc.ShowToast($"USB 转无线失败：{ex.Message}", ToastKind.Error);
            }
            finally
            {
                setBusy(false);
            }
        }

        var pairingServices = services.Where(IsPairingService).ToArray();
        var connectServices = services.Where(s => !IsPairingService(s)).ToArray();

        // 顶栏
        var header = Grid(
            columns: [GridSize.Star(), GridSize.Auto, GridSize.Auto],
            rows: [GridSize.Auto],
            HStack(8,
                UiKit.Glyph("\uE701", 18).Foreground(Theme.AccentText).VAlign(VerticalAlignment.Center),
                Subtitle("无线调试连接与配对").VAlign(VerticalAlignment.Center))
                .Grid(column: 0),
            Button(
                scanning
                    ? HStack(6, ProgressRing().IsActive(true).Size(12, 12), Caption("扫描中"))
                    : HStack(6, UiKit.Glyph("\uE72C", 12), Caption("刷新局域网")),
                ManualDiscover)
                .SubtleButton()
                .IsEnabled(!scanning)
                .AutomationName("扫描局域网 mDNS 无线调试服务")
                .Grid(column: 1),
            Button(UiKit.Glyph("\uE711"), close)
                .SubtleButton()
                .AutomationName("关闭无线连接窗口")
                .Grid(column: 2))
            .Set(g => g.ColumnSpacing = 8);

        var tabBar = SelectorBar(
            [
                SelectorBarItem("扫码配对（推荐）"),
                SelectorBarItem("配对码配对"),
                SelectorBarItem("IP 端口直连"),
            ],
            tab,
            setTab);

        Element tabContent = tab switch
        {
            0 => BuildQrTab(qrSession, qrStage, qrBusy, RefreshQr, () => setTab(1)),
            1 => BuildPairCodeTab(pairHost, pairPort, pairCode, busy, pairingServices, UpdatePairHost, setPairPort, setPairCode, PairWithCode),
            _ => BuildDirectConnectTab(connHost, connPort, busy, connectServices, UpdateConnHost, setConnPort, ConnectManual, DisconnectManual, ToTcpIp),
        };

        var body = VStack(12,
            header,
            tabBar,
            UiKit.HorizontalDivider(),
            tabContent)
            .Padding(20);

        return Border(body)
            .Background(Theme.Ref("AcrylicBackgroundFillColorDefaultBrush"))
            .WithBorder(Theme.Ref("SurfaceStrokeColorFlyoutBrush"), 1)
            .CornerRadius(8)
            .Width(600)
            .Translation(0, 0, 32)
            .Set(b =>
            {
                b.Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow();
                b.BackgroundSizing = BackgroundSizing.InnerBorderEdge;
            });
    }

    // ---------------- Tab 1：Android 11+ 扫码配对 ----------------

    private static Element BuildQrTab(
        QrSession qr,
        string stage,
        bool qrBusy,
        Action onRefreshQr,
        Action switchToCodeTab)
    {
        var qrImage = Border(Empty())
            .Size(204, 204)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(4)
            .Center()
            .WithKey("wireless_qr_host")
            .Set(border =>
            {
                if (border.Child is not Microsoft.UI.Xaml.Controls.Image img)
                {
                    img = new Microsoft.UI.Xaml.Controls.Image
                    {
                        Width = 196,
                        Height = 196,
                        Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                    };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(img, "Android 无线调试配对二维码");
                    border.Child = img;
                }
                if (!Equals(img.Tag, qr.Payload))
                {
                    img.Tag = qr.Payload;
                    img.Source = RenderQrBitmap(qr.Matrix, modulePixels: 6, quietZoneModules: 4);
                }
            });

        var guideCol = VStack(10,
            BodyStrong("用手机扫码，免输 IP 与端口"),
            VStack(6,
                Caption("1. 打开手机「设置 → 开发者选项 → 无线调试」。").Foreground(Theme.SecondaryText),
                Caption("2. 点击「使用二维码配对设备」，对准左侧二维码。").Foreground(Theme.SecondaryText),
                Caption("3. 扫码后自动完成配对并尝试直连调试端口。").Foreground(Theme.SecondaryText))
                .Padding(0, 2, 0, 2),
            Border(
                HStack(8,
                    qrBusy
                        ? ProgressRing().IsActive(true).Size(14, 14).VAlign(VerticalAlignment.Center)
                        : UiKit.Glyph("\uE701", 14).Foreground(Theme.AccentText).VAlign(VerticalAlignment.Center),
                    Caption(stage)
                        .Foreground(Theme.PrimaryText)
                        .TextWrapping(TextWrapping.WrapWholeWords)
                        .VAlign(VerticalAlignment.Center)))
                .Background(Theme.LayerFill)
                .WithBorder(Theme.SurfaceStroke, 1)
                .CornerRadius(6)
                .Padding(10, 8, 10, 8),
            HStack(8,
                Button(HStack(6, UiKit.Glyph("\uE72C", 12), TextBlock("刷新二维码")), onRefreshQr)
                    .AutomationName("刷新配对二维码")
                    .IsEnabled(!qrBusy),
                Button("改用配对码", switchToCodeTab)
                    .SubtleButton()),
            Caption("如电脑防火墙或路由器隔离导致 mDNS 不可见，请改用「配对码配对」。")
                .Foreground(Theme.TertiaryText)
                .TextWrapping(TextWrapping.WrapWholeWords))
            .VAlign(VerticalAlignment.Center);

        return Grid(
            columns: [GridSize.Auto, GridSize.Star()],
            rows: [GridSize.Auto],
            qrImage.Grid(column: 0),
            guideCol.Grid(column: 1))
            .Set(g => g.ColumnSpacing = 20)
            .MinHeight(248);
    }

    // ---------------- Tab 2：Android 11+ 配对码配对（新 IP + 新配对端口 + 配对码） ----------------

    private static Element BuildPairCodeTab(
        string pairHost,
        string pairPort,
        string pairCode,
        bool busy,
        MdnsService[] pairingServices,
        Action<string> onHostChanged,
        Action<string> onPortChanged,
        Action<string> onCodeChanged,
        Action onPair)
    {
        var discoveredBlock = pairingServices.Length > 0
            ? Border(
                VStack(6,
                    Caption($"已发现 {pairingServices.Length} 个正在等待配对的设备（点击自动填入配对 IP 与配对端口）：")
                        .Foreground(Theme.SecondaryText),
                    VStack(4, pairingServices.Select(sv => (Element)Button(
                        Grid(
                            columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto],
                            rows: [GridSize.Auto],
                            UiKit.Badge("配对端口", Theme.SystemCautionBackground, Theme.SystemCaution).Grid(column: 0),
                            BodyStrong(sv.Name).TextTrimming(TextTrimming.CharacterEllipsis).VAlign(VerticalAlignment.Center).Grid(column: 1),
                            Caption($"{sv.Ip}:{sv.Port}").FontFamily(UiKit.MonoFont).Foreground(Theme.SecondaryText).VAlign(VerticalAlignment.Center).Grid(column: 2))
                            .Set(g => g.ColumnSpacing = 8),
                        () =>
                        {
                            onHostChanged(sv.Ip ?? "");
                            onPortChanged(sv.Port.ToString());
                        })
                        .HAlign(HorizontalAlignment.Stretch)
                        .HorizontalContentAlignment(HorizontalAlignment.Stretch)
                        .AutomationName($"填入配对设备 {sv.Name} {sv.Ip}:{sv.Port}")
                        .WithKey($"pair_{sv.Name}_{sv.Port}")).ToArray())))
                .Background(Theme.LayerFill)
                .WithBorder(Theme.SurfaceStroke, 1)
                .CornerRadius(8)
                .Padding(10)
            : null;

        return VStack(12,
            VStack(4,
                BodyStrong("输入手机「使用配对码配对设备」弹窗中的新端口与配对码"),
                Caption("提示：配对端口仅用于首次配对（与主界面的调试端口不同）；支持在 IP 框直接粘贴「IP:端口」自动拆分。")
                    .Foreground(Theme.SecondaryText)
                    .TextWrapping(TextWrapping.WrapWholeWords)),
            discoveredBlock,
            Grid(
                columns: [GridSize.Star(2), GridSize.Star(), GridSize.Star()],
                rows: [GridSize.Auto],
                TextBox(pairHost, onHostChanged, "如 192.168.8.203 或 IP:端口", "配对 IP 地址")
                    .AutomationName("配对 IP 地址")
                    .Grid(column: 0),
                TextBox(pairPort, onPortChanged, "如 37123", "配对端口（新）")
                    .AutomationName("配对端口")
                    .Grid(column: 1),
                TextBox(pairCode, onCodeChanged, "6 位数字", "WLAN 配对码")
                    .AutomationName("WLAN 配对码")
                    .Grid(column: 2))
                .Set(g => g.ColumnSpacing = 8),
            HStack(8,
                Button(
                    busy
                        ? HStack(6, ProgressRing().IsActive(true).Size(12, 12), TextBlock("正在配对…"))
                        : HStack(6, UiKit.Glyph("\uE8D7", 13), TextBlock("配对并自动连接")),
                    onPair)
                    .AccentButton()
                    .AutomationName("配对并自动连接")
                    .IsEnabled(!busy && !string.IsNullOrWhiteSpace(pairHost) && !string.IsNullOrWhiteSpace(pairPort) && !string.IsNullOrWhiteSpace(pairCode)),
                Caption("配对成功后会自动搜索调试端口直连，或自动带你前往「IP 端口直连」。")
                    .Foreground(Theme.TertiaryText)
                    .VAlign(VerticalAlignment.Center)))
            .MinHeight(248);
    }

    // ---------------- Tab 3：IP + 调试端口直连 / 局域网一键连 / USB 转无线 ----------------

    private static Element BuildDirectConnectTab(
        string connHost,
        string connPort,
        bool busy,
        MdnsService[] connectServices,
        Action<string> onHostChanged,
        Action<string> onPortChanged,
        Action<string, string> onConnect,
        Action onDisconnect,
        Action onUsbToTcpIp)
    {
        var discoveredBlock = connectServices.Length > 0
            ? Border(
                VStack(6,
                    Caption($"局域网在线无线调试设备（{connectServices.Length} 个 · 点击直接连接）：")
                        .Foreground(Theme.SecondaryText),
                    ScrollView(
                        VStack(4, connectServices.Select(sv => (Element)Grid(
                            columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto, GridSize.Auto],
                            rows: [GridSize.Auto],
                            UiKit.Badge("调试端口", Theme.SystemAttentionBackground, Theme.SystemAttention).VAlign(VerticalAlignment.Center).Grid(column: 0),
                            BodyStrong(sv.Name).TextTrimming(TextTrimming.CharacterEllipsis).VAlign(VerticalAlignment.Center).Grid(column: 1),
                            Caption($"{sv.Ip}:{sv.Port}").FontFamily(UiKit.MonoFont).Foreground(Theme.SecondaryText).VAlign(VerticalAlignment.Center).Grid(column: 2),
                            Button("一键连接", () =>
                            {
                                onHostChanged(sv.Ip ?? "");
                                onPortChanged(sv.Port.ToString());
                                onConnect(sv.Ip ?? "", sv.Port.ToString());
                            })
                                .AccentButton()
                                .IsEnabled(!busy && !string.IsNullOrWhiteSpace(sv.Ip))
                                .Padding(10, 4, 10, 4)
                                .Grid(column: 3))
                            .Set(g => g.ColumnSpacing = 8)
                            .WithKey($"conn_{sv.Name}_{sv.Port}")).ToArray()))
                        .MaxHeight(104)))
                .Background(Theme.LayerFill)
                .WithBorder(Theme.SurfaceStroke, 1)
                .CornerRadius(8)
                .Padding(10)
            : null;

        return VStack(12,
            VStack(4,
                BodyStrong("输入手机「无线调试」主页显示的 IP 地址和调试端口"),
                Caption("已配对过的设备或已开启 tcpip 的设备直接输入即可连接；支持粘贴「IP:端口」自动拆分。")
                    .Foreground(Theme.SecondaryText)),
            discoveredBlock,
            Grid(
                columns: [GridSize.Star(2), GridSize.Star()],
                rows: [GridSize.Auto],
                TextBox(connHost, onHostChanged, "如 192.168.8.203 或 IP:端口", "设备 IP 地址")
                    .AutomationName("设备 IP 地址")
                    .Grid(column: 0),
                TextBox(connPort, onPortChanged, "如 42775 或 5555", "调试端口")
                    .AutomationName("调试端口")
                    .Grid(column: 1))
                .Set(g => g.ColumnSpacing = 8),
            HStack(8,
                Button(
                    busy
                        ? HStack(6, ProgressRing().IsActive(true).Size(12, 12), TextBlock("连接中…"))
                        : HStack(6, UiKit.Glyph("\uE701", 13), TextBlock("连接设备")),
                    () => onConnect(connHost, connPort))
                    .AccentButton()
                    .AutomationName("连接设备")
                    .IsEnabled(!busy && !string.IsNullOrWhiteSpace(connHost) && !string.IsNullOrWhiteSpace(connPort)),
                Button("断开连接", onDisconnect)
                    .IsEnabled(!busy && !string.IsNullOrWhiteSpace(connHost) && !string.IsNullOrWhiteSpace(connPort))),
            UiKit.HorizontalDivider(),
            Grid(
                columns: [GridSize.Star(), GridSize.Auto],
                rows: [GridSize.Auto],
                VStack(2,
                    BodyStrong("USB 一键转无线（旧版 Android / 免配对）"),
                    Caption("为当前已通过 USB 连接的选中设备开启 tcpip:5555 并自动建立无线连接")
                        .Foreground(Theme.SecondaryText))
                    .Grid(column: 0),
                Button("一键转无线 (5555)", onUsbToTcpIp)
                    .IsEnabled(!busy)
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 1))
                .Set(g => g.ColumnSpacing = 12))
            .MinHeight(248);
    }

    // ---------------- 辅助工具：QR 位图渲染 / 自动连接 / IP:端口 拆分 ----------------

    private static WriteableBitmap RenderQrBitmap(bool[,] matrix, int modulePixels, int quietZoneModules)
    {
        var size = matrix.GetLength(0);
        var totalModules = size + quietZoneModules * 2;
        var pxSize = totalModules * modulePixels;
        var wb = new WriteableBitmap(pxSize, pxSize);
        var pixels = new byte[pxSize * pxSize * 4];
        // 纯白背景（BGRA = FF FF FF FF）
        Array.Fill(pixels, (byte)0xFF);

        for (var my = 0; my < size; my++)
        {
            for (var mx = 0; mx < size; mx++)
            {
                if (!matrix[my, mx])
                    continue;
                var startX = (mx + quietZoneModules) * modulePixels;
                var startY = (my + quietZoneModules) * modulePixels;
                for (var dy = 0; dy < modulePixels; dy++)
                {
                    var rowOff = (startY + dy) * pxSize * 4;
                    for (var dx = 0; dx < modulePixels; dx++)
                    {
                        var off = rowOff + (startX + dx) * 4;
                        pixels[off] = 0x18;     // B
                        pixels[off + 1] = 0x18; // G
                        pixels[off + 2] = 0x18; // R
                        pixels[off + 3] = 0xFF; // A
                    }
                }
            }
        }

        using var stream = wb.PixelBuffer.AsStream();
        stream.Write(pixels, 0, pixels.Length);
        wb.Invalidate();
        return wb;
    }

    private static async Task<string?> TryAutoConnectByIpAsync(
        Services.WorkspaceService svc,
        string ip,
        Func<bool> isCancelled)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (isCancelled())
                return null;
            try
            {
                var list = await svc.ListMdnsAsync();
                var conn = list.FirstOrDefault(s =>
                    !IsPairingService(s)
                    && string.Equals(s.Ip, ip, StringComparison.OrdinalIgnoreCase)
                    && s.Port > 0);
                if (conn is not null)
                {
                    var r = await svc.ConnectWirelessAsync(conn.Ip!, conn.Port);
                    if (r.IsSuccess)
                        return $"{conn.Ip}:{conn.Port}";
                }
            }
            catch { }

            await Task.Delay(900);
        }
        return null;
    }

    private static bool IsPairingService(MdnsService s)
        => s.Type.Contains("pairing", StringComparison.OrdinalIgnoreCase)
           || s.Name.Contains("pairing", StringComparison.OrdinalIgnoreCase);

    internal static bool TrySplitHostPort(string raw, out string host, out string port)
    {
        host = raw;
        port = "";
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim();
        var colon = trimmed.LastIndexOf(':');
        if (colon <= 0 || colon >= trimmed.Length - 1)
            return false;

        var portPart = trimmed[(colon + 1)..];
        if (!int.TryParse(portPart, out var p) || p is < 1 or > 65535)
            return false;

        host = trimmed[..colon].Trim('[', ']');
        port = portPart;
        return !string.IsNullOrWhiteSpace(host);
    }

    private static bool TryParseValidPort(string raw, out int port)
        => int.TryParse(raw.Trim(), out port) && port is >= 1 and <= 65535;
}
