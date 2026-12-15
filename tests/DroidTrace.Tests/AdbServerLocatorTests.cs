using DroidTrace.Core.Adb;

namespace DroidTrace.Tests;

[TestClass]
public sealed class AdbServerLocatorTests
{
    [TestMethod]
    public void Locate_FindsBundledAdbUnderToolsAdb_AndRespectsEnvOverride()
    {
        var exeName = OperatingSystem.IsWindows() ? "adb.exe" : "adb";
        var root = Path.Combine(Path.GetTempPath(), $"dt_adb_loc_{Guid.NewGuid():N}");
        var bundledDir = Path.Combine(root, "tools", "adb");
        var bundledExe = Path.Combine(bundledDir, exeName);
        var overrideExe = Path.Combine(root, "override", exeName);
        var previousEnv = Environment.GetEnvironmentVariable("DROIDTRACE_ADB");

        try
        {
            Directory.CreateDirectory(bundledDir);
            Directory.CreateDirectory(Path.GetDirectoryName(overrideExe)!);
            File.WriteAllText(bundledExe, string.Empty);
            File.WriteAllText(overrideExe, string.Empty);

            Environment.SetEnvironmentVariable("DROIDTRACE_ADB", null);
            var located = AdbServerLocator.Locate(root);
            Assert.AreEqual(bundledExe, located);

            Environment.SetEnvironmentVariable("DROIDTRACE_ADB", overrideExe);
            var overridden = AdbServerLocator.Locate(root);
            Assert.AreEqual(overrideExe, overridden);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DROIDTRACE_ADB", previousEnv);
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
