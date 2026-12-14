using DroidTrace.Core.Privilege;

namespace DroidTrace.Tests;

[TestClass]
public sealed class PrivilegeTests
{
    private static readonly DevicePrivilegeFacts Plain = new(false, false, false);

    [TestMethod]
    public void AdbMode_HasLogcatButNotKernel()
    {
        var caps = CapabilityMatrix.Build(CaptureMode.Adb, Plain);
        Assert.IsTrue(caps.Has(Capability.LogcatAllBuffers));
        Assert.IsTrue(caps.Has(Capability.SelinuxAvc));
        Assert.IsFalse(caps.Has(Capability.KernelLog));
        Assert.IsFalse(caps.Has(Capability.Tombstones));
    }

    [TestMethod]
    public void RootMode_HasEverythingSensitive()
    {
        var caps = CapabilityMatrix.Build(CaptureMode.Root, new DevicePrivilegeFacts(true, false, false));
        Assert.IsTrue(caps.Has(Capability.KernelLog));
        Assert.IsTrue(caps.Has(Capability.Tombstones));
        Assert.IsTrue(caps.Has(Capability.AnrTraces));
        Assert.IsTrue(caps.Has(Capability.SurfaceFlingerTiming));
    }

    [TestMethod]
    public void Shizuku_NonRoot_HasStructuredDropboxButNoKernel()
    {
        var caps = CapabilityMatrix.Build(CaptureMode.Shizuku, new DevicePrivilegeFacts(false, true, false));
        Assert.IsTrue(caps.Has(Capability.DropboxStructured));
        Assert.IsTrue(caps.Has(Capability.UsageStats));
        Assert.IsFalse(caps.Has(Capability.KernelLog));
        Assert.IsFalse(caps.Has(Capability.Tombstones));
    }

    [TestMethod]
    public void Shizuku_Root_UpgradesToKernelAndTombstones()
    {
        var caps = CapabilityMatrix.Build(CaptureMode.Shizuku, new DevicePrivilegeFacts(true, true, true));
        Assert.IsTrue(caps.Has(Capability.KernelLog));
        Assert.IsTrue(caps.Has(Capability.Tombstones));
        Assert.IsTrue(caps.Has(Capability.DropboxStructured));
    }

    [TestMethod]
    public void AdbProvider_Plan_ContainsLogcatAndProps_NoKernel()
    {
        var provider = new AdbProvider(new DroidTrace.Core.Adb.AdbClient(), 1);
        var plan = provider.BuildPlan(CapabilityMatrix.Build(CaptureMode.Adb, Plain));
        var ids = plan.Jobs.Select(j => j.Id).ToArray();
        CollectionAssert.Contains(ids, "logcat_all");
        CollectionAssert.Contains(ids, "props");
        CollectionAssert.DoesNotContain(ids, "kernel_dmesg");
    }

    [TestMethod]
    public void AdbSuProvider_Plan_AddsKernelTombstonesAnr()
    {
        var provider = new AdbSuProvider(new DroidTrace.Core.Adb.AdbClient(), 1);
        var plan = provider.BuildPlan(CapabilityMatrix.Build(CaptureMode.Root, new DevicePrivilegeFacts(true, false, false)));
        var ids = plan.Jobs.Select(j => j.Id).ToArray();
        CollectionAssert.Contains(ids, "kernel_dmesg");
        CollectionAssert.Contains(ids, "tombstones");
        CollectionAssert.Contains(ids, "anr");
    }

    [TestMethod]
    public void CaptureMode_Badge_Maps()
    {
        Assert.AreEqual("ADB", CaptureMode.Adb.Badge());
        Assert.AreEqual("SHIZUKU", CaptureMode.Shizuku.Badge());
        Assert.AreEqual("ROOT", CaptureMode.Root.Badge());
    }

    [TestMethod]
    public void CapabilityProbe_IsRootUidOutput_HandlesValidAndDeniedOutputs()
    {
        Assert.IsTrue(CapabilityProbe.IsRootUidOutput("0"));
        Assert.IsTrue(CapabilityProbe.IsRootUidOutput("0\r\n"));
        Assert.IsTrue(CapabilityProbe.IsRootUidOutput("uid=0(root) gid=0(root) groups=0(root)"));
        Assert.IsFalse(CapabilityProbe.IsRootUidOutput("2000"));
        Assert.IsFalse(CapabilityProbe.IsRootUidOutput(""));
        Assert.IsFalse(CapabilityProbe.IsRootUidOutput(null));
        Assert.IsFalse(CapabilityProbe.IsRootUidOutput("Permission denied"));
        Assert.IsFalse(CapabilityProbe.IsRootUidOutput("su: not found"));
    }
}
