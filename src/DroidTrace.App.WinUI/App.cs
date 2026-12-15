using DroidTrace.App.WinUI.Pages;
using DroidTrace.App.WinUI.Services;

// DroidTrace：多设备安卓系统级抓包与日志诊断桌面端（WinUI 3 + Reactor MVU）。
// 高频采集/日志尾随在 Services 层独立线程运行，UI 仅定时读取轻量快照。
var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
ReactorApp.RegisterAllBuiltIns();
ReactorApp.Run<App>(new WindowSpec
{
    Title = "DroidTrace",
    Width = 1440,
    Height = 900,
    MinWidth = 1040,
    MinHeight = 680,
    StartPosition = WindowStartPosition.CenterOnCurrent,
    Icon = File.Exists(iconPath) ? WindowIcon.FromPath(iconPath) : null,
});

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
