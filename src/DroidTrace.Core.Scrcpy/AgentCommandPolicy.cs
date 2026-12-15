using System.Text;
using System.Text.RegularExpressions;

namespace DroidTrace.Core.Scrcpy;

public sealed record AgentCommandDecision(bool Allowed, string? Reason, string RiskLevel);

/// <summary>
/// AI Agent 执行 ADB Shell 命令与包操作的安全护栏（桌面端 Bridge 与无头 CLI/MCP 强制共用）。
/// 允许常规诊断、日志、UI、应用启停与调试命令；硬拦截破坏分区、递归删根/用户数据、刷机重启、卸载系统关键包及未授权 su 提权。
/// </summary>
public static partial class AgentCommandPolicy
{
    public const int MaxCommandLength = 4096;
    public const int DefaultMaxOutputBytes = 64 * 1024;

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageNameRegex();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+/\.?[A-Za-z0-9_.$]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ComponentNameRegex();

    [GeneratedRegex(@"\bdd\b[^\n;&|]*\bof\s*=\s*/dev/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousDdRegex();

    [GeneratedRegex(@"\b(mkfs(\.[a-z0-9]+)?|mke2fs|wipefs|flash_image|fastboot|format\s+/)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousFormatRegex();

    [GeneratedRegex(@"\brm\b[^\n;&|]*\s-[a-zA-Z]*r[a-zA-Z]*\b[^\n;&|]*\s+(/(\s|$|[;&|])|/system\b|/vendor\b|/product\b|/odm\b|/data(\s|$|[;&|]|/data\b|/system\b|/app\b|/user\b)|/sdcard(\s|$|[;&|])|/storage(\s|$|[;&|]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousRmRegex();

    [GeneratedRegex(@"\breboot\b[^\n;&|]*\b(bootloader|recovery|fastboot|edl|download)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousRebootRegex();

    [GeneratedRegex(@"\b(pm\s+(uninstall|clear|disable-user|disable)|cmd\s+package\s+uninstall)\b[^\n;&|]*\b(android|com\.android\.systemui|com\.android\.settings|com\.android\.phone|com\.android\.providers\.settings|com\.android\.shell)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousSystemPkgRegex();

    [GeneratedRegex(@"(^|[;&|`(]\s*)su(\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RootEscalationRegex();

    [GeneratedRegex(@"\b(factory_reset|master_clear|recovery\s+--wipe|setprop\s+sys\.powerctl\s+reboot)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousResetRegex();

    public static AgentCommandDecision EvaluateShellCommand(string? command, bool allowRootEscalation = false)
    {
        if (string.IsNullOrWhiteSpace(command))
            return new AgentCommandDecision(false, "ADB shell 命令不能为空。", "blocked");

        if (command.Length > MaxCommandLength)
            return new AgentCommandDecision(false, $"命令长度超过安全上限（{MaxCommandLength} 字符）。", "blocked");

        if (command.IndexOf('\0') >= 0)
            return new AgentCommandDecision(false, "命令包含非法空字节。", "blocked");

        if (DangerousDdRegex().IsMatch(command))
            return new AgentCommandDecision(false, "安全策略拦截：禁止使用 dd 写入 /dev/ 设备节点。", "blocked");

        if (DangerousFormatRegex().IsMatch(command))
            return new AgentCommandDecision(false, "安全策略拦截：禁止执行分区格式化或刷写类命令。", "blocked");

        if (DangerousRmRegex().IsMatch(command))
            return new AgentCommandDecision(false, "安全策略拦截：禁止对根目录、系统分区或用户主存储执行递归删除。", "blocked");

        if (DangerousRebootRegex().IsMatch(command))
            return new AgentCommandDecision(false, "安全策略拦截：禁止将设备重启至 bootloader / recovery / fastboot / edl 模式。", "blocked");

        if (DangerousResetRegex().IsMatch(command))
            return new AgentCommandDecision(false, "安全策略拦截：禁止触发恢复出厂设置或 wipe 操作。", "blocked");

        if (DangerousSystemPkgRegex().IsMatch(command))
            return new AgentCommandDecision(false, "安全策略拦截：禁止卸载、停用或清除核心系统组件。", "blocked");

        if (!allowRootEscalation && RootEscalationRegex().IsMatch(command))
            return new AgentCommandDecision(false, "安全策略拦截：默认禁止 Agent 通过 run_adb_shell 调用 su 提权，请使用标准 ADB 命令或专用诊断工具。", "blocked");

        return new AgentCommandDecision(true, null, "safe");
    }

    public static bool IsValidPackageName(string? packageName)
        => !string.IsNullOrWhiteSpace(packageName) && packageName.Length <= 200 && PackageNameRegex().IsMatch(packageName.Trim());

    public static bool IsValidComponentName(string? component)
        => !string.IsNullOrWhiteSpace(component) && component.Length <= 300 && ComponentNameRegex().IsMatch(component.Trim());

    public static string SanitizeOutput(string? output, int maxBytes = DefaultMaxOutputBytes)
    {
        if (string.IsNullOrEmpty(output))
            return string.Empty;

        var bytes = Encoding.UTF8.GetBytes(output);
        if (bytes.Length <= maxBytes)
            return output;

        var truncated = Encoding.UTF8.GetString(bytes, 0, maxBytes).TrimEnd('\uFFFD');
        return $"{truncated}\n\n... [输出已截断：原始 {bytes.Length:N0} 字节，安全上限 {maxBytes:N0} 字节]";
    }
}
