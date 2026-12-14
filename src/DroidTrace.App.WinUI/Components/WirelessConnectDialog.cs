using Microsoft.UI.Reactor.Core;
using DroidTrace.Core.Adb;

namespace DroidTrace.App.WinUI.Components;

public sealed record WirelessDialogProps(Action Close);

/// <summary>无线连接/配对弹窗：mDNS 发现、直连、断开、Android 11+ 配对、USB 一键转无线。</summary>
public sealed class WirelessConnectDialog : Component<WirelessDialogProps>
{
    public override Element Render()
    {
        var svc = global::App.Workspace;
        var close = Props.Close;
        var (host, setHost) = UseState("192.168.1.100");
        var (port, setPort) = UseState("5555");
        var (code, setCode) = UseState("");
        var (status, setStatus) = UseState("可先 mDNS 发现，或输入 IP/端口直连；Android 11+ 无线调试可输入配对码。");
        var (services, setServices) = UseState<IReadOnlyList<MdnsService>>(Array.Empty<MdnsService>());

        async void Discover()
        {
            try { var list = await svc.ListMdnsAsync(); setServices(list); setStatus($"发现 {list.Count} 个无线调试服务"); }
            catch (Exception ex) { setStatus("mDNS 失败：" + ex.Message); }
        }
        async void Connect()
        {
            try { var r = await svc.ConnectWirelessAsync(host, ParsePort(port)); setStatus($"{r.Status}: {r.Message}"); }
            catch (Exception ex) { setStatus("连接失败：" + ex.Message); }
        }
        async void Disconnect()
        {
            try { var r = await svc.DisconnectWirelessAsync(host, ParsePort(port)); setStatus($"{r.Status}: {r.Message}"); }
            catch (Exception ex) { setStatus("断开失败：" + ex.Message); }
        }
        async void Pair()
        {
            try { var r = await svc.PairAsync(host, ParsePort(port), code); setStatus(r.Success ? "配对成功：" + r.Message : "配对失败：" + r.Message); }
            catch (Exception ex) { setStatus("配对失败：" + ex.Message); }
        }
        async void ToTcp()
        {
            try { var r = await svc.EnableTcpIpAsync(5555); setStatus(r is null ? "请先选择一个设备" : $"{r.Status}: {r.Message}"); }
            catch (Exception ex) { setStatus("转无线失败：" + ex.Message); }
        }

        var serviceButtons = services
            .Select(sv => (Element)Button($"{sv.Name}   {sv.Ip}:{sv.Port}", () => { setHost(sv.Ip ?? host); setPort(sv.Port.ToString()); })
                .AutomationName($"选择无线服务 {sv.Name}"))
            .ToArray();

        var body = VStack(10,
            Title("无线连接 / 配对"),
            HStack(8,
                TextBox(host, setHost, "设备 IP").AutomationName("设备 IP").Width(200),
                TextBox(port, setPort, "端口").AutomationName("端口").Width(90),
                TextBox(code, setCode, "配对码(可选)").AutomationName("配对码").Width(120)),
            HStack(8,
                Button("mDNS 发现", Discover),
                Button("直连", Connect),
                Button("断开", Disconnect),
                Button("配对", Pair),
                Button("一键转无线(5555)", ToTcp)),
            Caption(status),
            When(services.Count > 0, () => VStack(4, serviceButtons)),
            HStack(8, Button("关闭", close))
        ).Padding(16);

        return Border(body).Background("#F2202020").CornerRadius(10).MinWidth(560).MaxWidth(820);
    }

    private static int ParsePort(string s) => int.TryParse(s, out var p) ? p : 5555;
}
