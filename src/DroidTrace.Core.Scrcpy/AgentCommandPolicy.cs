using System.Text;
using System.Text.RegularExpressions;

namespace DroidTrace.Core.Scrcpy;

public sealed record AgentCommandDecision(bool Allowed, string? Reason, string RiskLevel);

/// <summary>
/// AI Agent 执行 ADB Shell 命令与包操作的安全护栏（桌面端 Bridge 与无头 CLI/MCP 强制共用）。
/// 采用强化的破坏性命令检测：拦截递归删根/用户存储、裸写块设备/向 /dev 重定向、分区格式化/刷机、
/// 重启至 bootloader/edl、卸载核心系统包、命令替换（反引号/$( )）与未授权 su 提权。
/// </summary>
public static partial class AgentCommandPolicy
{
    public const int MaxCommandLength = 4096;
    public const int DefaultMaxOutputBytes = 64 * 1024;

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageNameRegex();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+/\.?[A-Za-z0-9_.$]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ComponentNameRegex();

    // dd 写入 /dev/ 设备节点
    [GeneratedRegex(@"\bdd\b[^\n;&|]*\bof\s*=\s*/dev/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousDdRegex();

    // 分区格式化 / 刷写工具
    [GeneratedRegex(@"\b(mkfs(\.[a-z0-9]+)?|mke2fs|make_ext4fs|wipefs|flash_image|fastboot|tune2fs|format\s+/)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousFormatRegex();

    // 重定向（> / >>，含显式 fd 如 1>/2>）写入 /dev 块设备节点（放行 /dev/null 等）
    [GeneratedRegex(@">{1,2}\s*/dev/(?:block|by-name|by-path|mapper|disk|sd[a-z]|mmcblk|loop|ubi)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousRedirectRegex();

    // find ... -delete 或 find ... -exec/-execdir ... rm（无需直接 rm / 即可批量删除）
    [GeneratedRegex(@"\bfind\b[^\n;&|]*(?:-delete\b|-exec(?:dir)?\b[^\n;&|]*\brm\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousFindDeleteRegex();

    // 递归删除根/系统分区/用户主存储（含尾斜杠、//、/./ 与通配符，兼容 -r/-R/--recursive）
    [GeneratedRegex(@"\brm\b[^\n;&|]*\s-[a-zA-Z-]*r[a-zA-Z-]*\b[^\n;&|]*\s+/(?:\s|$|[;&|*/.]|system|vendor|product|odm|data|sdcard|storage|mnt)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousRmRegex();

    // 重启至 bootloader/recovery/fastboot/edl
    [GeneratedRegex(@"\breboot\b[^\n;&|]*\b(bootloader|recovery|fastboot|edl|download)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousRebootRegex();

    // 卸载/停用/清除核心系统包
    [GeneratedRegex(@"\b(pm\s+(uninstall|clear|disable-user|disable)|cmd\s+package\s+(uninstall|clear|disable-user|disable))\b[^\n;&|]*\b(android|com\.android\.systemui|com\.android\.settings|com\.android\.phone|com\.android\.providers\.settings|com\.android\.shell)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousSystemPkgRegex();

    // 恢复出厂 / wipe
    [GeneratedRegex(@"\b(factory_reset|master_clear|recovery\s+--wipe|setprop\s+sys\.powerctl\s+reboot)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DangerousResetRegex();

    // 对规范化后的命令判定 su 提权（已把 / 与引号替换成空格）
    [GeneratedRegex(@"(?:^|\s)su(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RootEscalationRegex();

    public static AgentCommandDecision EvaluateShellCommand(string? command, bool allowRootEscalation = false)
    {
        if (string.IsNullOrWhiteSpace(command))
            return Block("ADB shell 命令不能为空。");

        if (command.Length > MaxCommandLength)
            return Block($"命令长度超过安全上限（{MaxCommandLength} 字符）。");

        if (command.IndexOf('\0') >= 0 || command.IndexOf('\n') >= 0 || command.IndexOf('\r') >= 0)
            return Block("命令包含非法控制字符。");

        // 命令替换/子命令是黑名单绕过的主要手法，直接拒绝。
        if (command.Contains('`') || command.Contains("$(", StringComparison.Ordinal))
            return Block("安全策略拦截：禁止命令替换或子命令（反引号 / $()）。");

        // 统一剥离引号再检测，防止用 rm -rf "/"、dd of="/dev/..."、sh -c 'rm -rf /' 等引号手法绕过。
        var unquoted = command.Replace("\"", "").Replace("'", "");

        if (DangerousDdRegex().IsMatch(unquoted))
            return Block("安全策略拦截：禁止使用 dd 写入 /dev/ 设备节点。");

        if (DangerousFormatRegex().IsMatch(unquoted))
            return Block("安全策略拦截：禁止执行分区格式化或刷写类命令。");

        if (DangerousRedirectRegex().IsMatch(unquoted))
            return Block("安全策略拦截：禁止向 /dev/ 设备节点重定向写入。");

        if (DangerousFindDeleteRegex().IsMatch(unquoted))
            return Block("安全策略拦截：禁止使用 find 批量删除（-delete / -exec rm）。");

        if (DangerousRmRegex().IsMatch(unquoted))
            return Block("安全策略拦截：禁止对根目录、系统分区或用户主存储执行递归删除。");

        if (DangerousRebootRegex().IsMatch(unquoted))
            return Block("安全策略拦截：禁止将设备重启至 bootloader / recovery / fastboot / edl 模式。");

        if (DangerousResetRegex().IsMatch(unquoted))
            return Block("安全策略拦截：禁止触发恢复出厂设置或 wipe 操作。");

        if (DangerousSystemPkgRegex().IsMatch(unquoted))
            return Block("安全策略拦截：禁止卸载、停用或清除核心系统组件。");

        if (!allowRootEscalation && HasRootEscalation(command))
            return Block("安全策略拦截：默认禁止 Agent 通过 run_adb_shell 调用 su 提权，请使用标准 ADB 命令或专用诊断工具。");

        return new AgentCommandDecision(true, null, "safe");
    }

    private static AgentCommandDecision Block(string reason) => new(false, reason, "blocked");

    // 规范化后判定 su（覆盖 busybox su、/system/bin/su、"su -c"、echo;su、true&&su、(su) 等写法）
    private static bool HasRootEscalation(string command)
    {
        var normalized = command
            .Replace('/', ' ')
            .Replace('"', ' ')
            .Replace('\'', ' ')
            .Replace(';', ' ')
            .Replace('&', ' ')
            .Replace('|', ' ')
            .Replace('(', ' ')
            .Replace(')', ' ');
        return RootEscalationRegex().IsMatch(normalized);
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
