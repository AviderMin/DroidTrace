namespace DroidTrace.Core.Scrcpy;

/// <summary>
/// 统一查找随项目预置或用户指定的 <c>scrcpy-server</c> 二进制。
/// 优先级：环境变量 <c>DROIDTRACE_SCRCPY_SERVER</c> &gt; 应用目录 <c>tools/scrcpy/scrcpy-server</c>
/// &gt; 应用根目录 <c>scrcpy-server</c> &gt; 源码仓库 <c>packaging/vendor/scrcpy/scrcpy-server</c>。
/// </summary>
public static class ScrcpyServerLocator
{
    public static string? Resolve(string? baseDirectory = null)
    {
        var env = Environment.GetEnvironmentVariable("DROIDTRACE_SCRCPY_SERVER");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return Path.GetFullPath(env);

        var root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        if (!string.IsNullOrWhiteSpace(root))
        {
            var bundled = Path.Combine(root, "tools", "scrcpy", "scrcpy-server");
            if (File.Exists(bundled))
                return Path.GetFullPath(bundled);

            var flat = Path.Combine(root, "scrcpy-server");
            if (File.Exists(flat))
                return Path.GetFullPath(flat);

            var dir = new DirectoryInfo(root);
            for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
            {
                var repoVendor = Path.Combine(dir.FullName, "packaging", "vendor", "scrcpy", "scrcpy-server");
                if (File.Exists(repoVendor))
                    return Path.GetFullPath(repoVendor);
            }
        }

        return null;
    }
}
