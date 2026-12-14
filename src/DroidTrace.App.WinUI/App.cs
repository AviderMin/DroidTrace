using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using static Microsoft.UI.Reactor.Factories;
using DroidTrace.App.WinUI.Pages;
using DroidTrace.App.WinUI.Services;

// DroidTrace：真实可用的多设备安卓抓取客户端（WinUI 3 + Reactor MVU）。
// 高频采集/日志/帧全部在 Services 层，UI 仅节流拉取轻量快照。
ReactorApp.Run<App>("DroidTrace", width: 1440, height: 900);

public sealed class App : Component
{
    public static WorkspaceService Workspace { get; private set; } = null!;

    public App()
    {
        Workspace = new WorkspaceService();
    }

    public override Element Render()
    {
        UseEffect(() =>
        {
            _ = Workspace.InitializeAsync();
            return () => { _ = Workspace.DisposeAsync(); };
        });

        return Component<MainPage>();
    }
}
