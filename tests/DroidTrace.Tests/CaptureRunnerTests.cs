using DroidTrace.Core.Adb;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Privilege;

namespace DroidTrace.Tests;

[TestClass]
public sealed class CaptureRunnerTests
{
    [TestMethod]
    public async Task FailedJob_IsRecorded_AndLeavesNoEmptyFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dt_run_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // 指向未监听端口 → 连接被拒，任务应记为 Failed
            var client = new AdbClient("127.0.0.1", 1);
            var plan = new CapturePlan(new[]
            {
                new CaptureJob("props", CaptureKind.Props, "dumps/props.txt", new ExecOutCommand("getprop")),
            });
            var runner = new CaptureRunner(client, 999, dir);

            await runner.RunAsync(plan, null, CancellationToken.None);

            Assert.HasCount(1, runner.Results);
            Assert.AreEqual(JobStatus.Failed, runner.Results[0].Status);
            Assert.IsNotNull(runner.Results[0].ErrorMessage);
            Assert.IsFalse(File.Exists(Path.Combine(dir, "dumps", "props.txt")), "失败任务不应留下 0 字节空文件");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
