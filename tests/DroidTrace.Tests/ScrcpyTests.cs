using DroidTrace.Core.Scrcpy;

namespace DroidTrace.Tests;

[TestClass]
public sealed class ScrcpyTests
{
    [TestMethod]
    public void BuildServerArgs_ContainsExpectedKeys()
    {
        var args = ScrcpyArgs.BuildServerArgs(ScrcpyOptions.Crisp1080);
        CollectionAssert.Contains(args.ToArray(), "max_size=1080");
        CollectionAssert.Contains(args.ToArray(), "max_fps=60");
        CollectionAssert.Contains(args.ToArray(), "video_codec=h264");
        CollectionAssert.Contains(args.ToArray(), "audio=false");
        CollectionAssert.Contains(args.ToArray(), "control=true");
    }

    [TestMethod]
    public void BuildLaunchCommand_ContainsVersionAndClass()
    {
        var cmd = ScrcpyArgs.BuildLaunchCommand(ScrcpyOptions.Balanced720);
        StringAssert.Contains(cmd, "CLASSPATH=/data/local/tmp/scrcpy-server");
        StringAssert.Contains(cmd, ScrcpyArgs.ServerMainClass);
        StringAssert.Contains(cmd, ScrcpyArgs.ServerVersion);
        StringAssert.Contains(cmd, "max_size=720");
    }
}
