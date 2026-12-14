using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Privilege;

namespace DroidTrace.App.WinUI.Components;

public sealed record RootGuideDialogProps(DeviceVm Device, Action Close);

/// <summary>ROOT (su) 授权引导与一键重测弹窗（覆盖 Magisk 与 KernelSU）。</summary>
public sealed class RootGuideDialog : Component<RootGuideDialogProps>
{
    public override Element Render()
    {
        var svc = global::App.Workspace;
        var d = Props.Device;
        var close = Props.Close;
        var (probing, setProbing) = UseState(false);
        var (result, setResult) = UseState<RootProbeResult?>(null);

        var currentStatus = result?.Status ?? d.RootStatus;
        var currentDetail = result?.Detail ?? d.RootDetail ?? "尚未通过 su 权限探测（当前以标准 ADB 权限运行）。";

        async void RetryProbe()
        {
            if (probing) return;
            setProbing(true);
            try
            {
                var r = await svc.ProbeRootForDeviceAsync(d.ActiveTransportId, notifyOnResult: true);
                setResult(r);
            }
            catch (Exception ex)
            {
                setResult(new RootProbeResult(RootProbeStatus.Denied, ex.Message));
            }
            finally
            {
                setProbing(false);
            }
        }

        var header = Grid(
            columns: [GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            HStack(8,
                UiKit.Glyph(currentStatus == RootProbeStatus.Granted ? "\uE73E" : "\uE7BA", 18)
                    .Foreground(currentStatus == RootProbeStatus.Granted ? Theme.SystemSuccess : Theme.SecondaryText)
                    .VAlign(VerticalAlignment.Center),
                Subtitle($"ROOT 权限状态 · {d.Model}").VAlign(VerticalAlignment.Center))
                .Grid(column: 0),
            Button(UiKit.Glyph("\uE711"), close)
                .SubtleButton()
                .AutomationName("关闭 ROOT 引导窗口")
                .Grid(column: 1))
            .Set(g => g.ColumnSpacing = 12);

        var severity = currentStatus == RootProbeStatus.Granted
            ? InfoBarSeverity.Success
            : InfoBarSeverity.Warning;

        var statusBanner = InfoBar(
            currentStatus == RootProbeStatus.Granted ? "已获得 ROOT (uid=0) 权限" : "当前未获得 ROOT (su) 权限",
            currentDetail)
            .Severity(severity)
            .IsClosable(false);

        var magiskCard = Border(
            VStack(6,
                BodyStrong("方案一：Magisk 用户（点击允许弹窗）"),
                Caption("1. 解锁手机屏幕，点击下方「重新检测 Root (尝试 su)」。\n" +
                        "2. 手机屏幕弹出 Magisk 超级用户请求时，点击「允许」。\n" +
                        "3. 若未弹窗，请打开 Magisk → 底部「超级用户」→ 找到「Shell」并开启授权。")
                    .Foreground(Theme.SecondaryText)
                    .TextWrapping(TextWrapping.WrapWholeWords)))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(12);

        var ksuCard = Border(
            VStack(6,
                BodyStrong("方案二：KernelSU / APatch 用户（给 Shell 授权）"),
                Caption("KernelSU 默认不会向 ADB Shell 弹出授权框：\n" +
                        "1. 打开手机上的 KernelSU 管理器 → 进入「超级用户」页面。\n" +
                        "2. 在列表中找到「com.android.shell」（Shell / UID 2000）。\n" +
                        "3. 打开它的「超级用户 / Root 权限」开关后，点击下方「重新检测 Root」。")
                    .Foreground(Theme.SecondaryText)
                    .TextWrapping(TextWrapping.WrapWholeWords)))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(12);

        var actions = HStack(8,
            Button(
                probing
                    ? HStack(8, ProgressRing().IsActive(true).Size(14, 14), TextBlock("正在尝试 su（请在手机上确认）…"))
                    : HStack(8, UiKit.Glyph("\uE72C"), TextBlock("重新检测 Root (尝试 su)")),
                RetryProbe)
                .AccentButton()
                .IsEnabled(!probing)
                .AutomationName("重新检测当前设备的 Root 权限"),
            Button("关闭", close));

        var body = VStack(12,
            header,
            UiKit.HorizontalDivider(),
            statusBanner,
            magiskCard,
            ksuCard,
            actions)
            .Padding(20);

        return Border(body)
            .Background(Theme.Ref("AcrylicBackgroundFillColorDefaultBrush"))
            .WithBorder(Theme.Ref("SurfaceStrokeColorFlyoutBrush"), 1)
            .CornerRadius(8)
            .MinWidth(560)
            .MaxWidth(720)
            .Translation(0, 0, 32)
            .Set(b =>
            {
                b.Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow();
                b.BackgroundSizing = BackgroundSizing.InnerBorderEdge;
            });
    }
}
