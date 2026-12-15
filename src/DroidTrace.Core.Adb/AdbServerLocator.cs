namespace DroidTrace.Core.Adb;

/// <summary>定位 adb.exe。优先环境变量 DROIDTRACE_ADB，其次应用内置 tools/adb，再次 PATH 与常见 SDK 目录。</summary>
public static class AdbServerLocator
{
    public static string? Locate() => Locate(AppContext.BaseDirectory);

    public static string? Locate(string? appBaseDirectory)
    {
        var fromEnv = Environment.GetEnvironmentVariable("DROIDTRACE_ADB");
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv))
            return fromEnv;

        var exeName = OperatingSystem.IsWindows() ? "adb.exe" : "adb";

        if (!string.IsNullOrWhiteSpace(appBaseDirectory))
        {
            foreach (var sub in new[] { Path.Combine("tools", "adb"), "adb" })
            {
                try
                {
                    var bundled = Path.Combine(appBaseDirectory, sub, exeName);
                    if (File.Exists(bundled))
                        return bundled;
                }
                catch { /* 非法基目录忽略 */ }
            }
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch { /* 非法 PATH 项忽略 */ }
        }

        var sdkRoots = new[]
        {
            Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
            Environment.GetEnvironmentVariable("ANDROID_HOME"),
            OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk")
                : null,
        };
        foreach (var root in sdkRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            var candidate = Path.Combine(root, "platform-tools", exeName);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }
}
