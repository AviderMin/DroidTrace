using System.Buffers.Binary;
using System.Text;
using DroidTrace.Core.Scrcpy;

namespace DroidTrace.Tests;

[TestClass]
public sealed class ScrcpyControlProtocolTests
{
    [TestMethod]
    public void EncodeTouchEvent_MatchesScrcpy51BinaryLayout()
    {
        var bytes = ScrcpyControlProtocol.EncodeTouchEvent(
            action: ScrcpyControlProtocol.MotionActionDown,
            pointerId: ScrcpyControlProtocol.PointerIdGenericFinger,
            x: 540,
            y: 1200,
            screenWidth: 1080,
            screenHeight: 2400,
            pressure: 1.0f,
            actionButton: ScrcpyControlProtocol.MotionButtonPrimary,
            buttons: ScrcpyControlProtocol.MotionButtonPrimary);

        Assert.AreEqual(32, bytes.Length);
        Assert.AreEqual(ScrcpyControlProtocol.TypeInjectTouchEvent, bytes[0]);
        Assert.AreEqual(ScrcpyControlProtocol.MotionActionDown, bytes[1]);
        Assert.AreEqual(ScrcpyControlProtocol.PointerIdGenericFinger, BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(2, 8)));
        Assert.AreEqual(540, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(10, 4)));
        Assert.AreEqual(1200, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(14, 4)));
        Assert.AreEqual((ushort)1080, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(18, 2)));
        Assert.AreEqual((ushort)2400, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(20, 2)));
        Assert.AreEqual((ushort)0xFFFF, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(22, 2)));
        Assert.AreEqual(1, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(24, 4)));
        Assert.AreEqual(1, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(28, 4)));
    }

    [TestMethod]
    public void EncodeScrollEvent_MatchesScrcpy51BinaryLayout()
    {
        var bytes = ScrcpyControlProtocol.EncodeScrollEvent(360, 800, 720, 1600, 0f, -1f, 0);

        Assert.AreEqual(21, bytes.Length);
        Assert.AreEqual(ScrcpyControlProtocol.TypeInjectScrollEvent, bytes[0]);
        Assert.AreEqual(360, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(1, 4)));
        Assert.AreEqual(800, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(5, 4)));
        Assert.AreEqual((ushort)720, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(9, 2)));
        Assert.AreEqual((ushort)1600, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(11, 2)));
        Assert.AreEqual((short)0, BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(13, 2)));
        Assert.AreEqual(short.MinValue, BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(15, 2)));
        Assert.AreEqual(0, BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(17, 4)));
    }

    [TestMethod]
    public void EncodeKeyAndClipboard_MatchesScrcpy51BinaryLayout()
    {
        var key = ScrcpyControlProtocol.EncodeKeyEvent(ScrcpyControlProtocol.KeyActionDown, 4, 0, 0);
        Assert.AreEqual(14, key.Length);
        Assert.AreEqual(ScrcpyControlProtocol.TypeInjectKeycode, key[0]);
        Assert.AreEqual(4, BinaryPrimitives.ReadInt32BigEndian(key.AsSpan(2, 4)));

        var clip = ScrcpyControlProtocol.EncodeSetClipboard(42, paste: true, "你好DroidTrace");
        var utf8 = Encoding.UTF8.GetBytes("你好DroidTrace");
        Assert.AreEqual(14 + utf8.Length, clip.Length);
        Assert.AreEqual(ScrcpyControlProtocol.TypeSetClipboard, clip[0]);
        Assert.AreEqual(42L, BinaryPrimitives.ReadInt64BigEndian(clip.AsSpan(1, 8)));
        Assert.AreEqual((byte)1, clip[9]);
        Assert.AreEqual(utf8.Length, BinaryPrimitives.ReadInt32BigEndian(clip.AsSpan(10, 4)));
        CollectionAssert.AreEqual(utf8, clip[14..]);
    }

    [TestMethod]
    public void ScrcpyServerLocator_FindsBundledVendorServer()
    {
        var path = ScrcpyServerLocator.Resolve(AppContext.BaseDirectory);
        Assert.IsNotNull(path, "应能定位到仓库内嵌的 packaging/vendor/scrcpy/scrcpy-server");
        Assert.IsTrue(File.Exists(path));
        Assert.IsTrue(new FileInfo(path).Length > 500_000);
    }

    [TestMethod]
    public void UiTreeParser_ExtractsInteractiveNodesWithCenterCoordinates()
    {
        const string xml = """
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?>
            <hierarchy rotation="0">
              <node index="0" text="" resource-id="" class="android.widget.FrameLayout" clickable="false" enabled="true" focused="false" bounds="[0,0][1080,2400]">
                <node index="0" text="WLAN" resource-id="android:id/title" class="android.widget.TextView" content-desc="" clickable="true" enabled="true" focused="false" bounds="[60,400][460,520]" />
                <node index="1" text="" resource-id="" class="android.widget.ImageButton" content-desc="返回" clickable="true" enabled="true" focused="false" bounds="[0,100][120,220]" />
              </node>
            </hierarchy>
            """;

        var nodes = UiTreeParser.Parse(xml);
        Assert.AreEqual(2, nodes.Count);

        Assert.AreEqual("WLAN", nodes[0].Text);
        Assert.AreEqual("TextView", nodes[0].ClassName);
        Assert.AreEqual(260, nodes[0].CenterX);
        Assert.AreEqual(460, nodes[0].CenterY);

        Assert.AreEqual("返回", nodes[1].ContentDesc);
        Assert.AreEqual(60, nodes[1].CenterX);
        Assert.AreEqual(160, nodes[1].CenterY);
    }

    [TestMethod]
    public void AgentCommandPolicy_AllowsSafeCommandsAndBlocksDestructiveOrRootCommands()
    {
        Assert.IsTrue(AgentCommandPolicy.EvaluateShellCommand("getprop ro.product.model").Allowed);
        Assert.IsTrue(AgentCommandPolicy.EvaluateShellCommand("dumpsys window | grep mCurrentFocus").Allowed);
        Assert.IsTrue(AgentCommandPolicy.EvaluateShellCommand("dumpsys surfaceflinger").Allowed);
        Assert.IsTrue(AgentCommandPolicy.EvaluateShellCommand("cat /proc/meminfo 2>/dev/null").Allowed);
        Assert.IsTrue(AgentCommandPolicy.EvaluateShellCommand("rm -f /data/local/tmp/dt_uidump.xml").Allowed);

        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("rm -rf /").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("rm -rf /data/data").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("dd if=/dev/zero of=/dev/block/sda").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("reboot bootloader").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("pm uninstall --user 0 com.android.systemui").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("su -c id").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("echo hi; su -c 'rm -rf /'").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("   ").Allowed);

        // 此前可绕过的变体（回归保护）
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("rm -rf /*").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("rm -rf /data/").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("rm -rf /sdcard/").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("rm -rf /storage/emulated/0/*").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("rm -rf \"/\"").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("rm -rf '/data'").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("sh -c 'rm -rf /'").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("find /data -delete").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("find /data -exec rm -rf {} +").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("busybox su -c id").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("/system/bin/su -c id").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("sh -c \"su -c id\"").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("echo hi;su -c id").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("true&&su -c id").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("false||su").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("su;id").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("(su -c id)").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("cat evil.img > /dev/block/by-name/boot").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("echo x 1>/dev/block/by-name/boot").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("echo x >\"/dev/block/sda\"").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("dd if=/dev/zero of=\"/dev/block/sda\"").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("make_ext4fs /dev/block/x").Allowed);
        Assert.IsFalse(AgentCommandPolicy.EvaluateShellCommand("echo $(id)").Allowed);

        Assert.IsTrue(AgentCommandPolicy.IsValidPackageName("com.android.settings"));
        Assert.IsFalse(AgentCommandPolicy.IsValidPackageName("com.foo; rm -rf /"));
        Assert.IsTrue(AgentCommandPolicy.IsValidComponentName("com.android.settings/.Settings"));
        Assert.IsFalse(AgentCommandPolicy.IsValidComponentName("com.android.settings/.Settings && id"));

        var big = new string('A', 2000);
        var sanitized = AgentCommandPolicy.SanitizeOutput(big, maxBytes: 128);
        StringAssert.Contains(sanitized, "输出已截断");
    }
}
