using DroidTrace.Core.Adb;

namespace DroidTrace.Tests;

[TestClass]
public sealed class AdbInputTests
{
    [TestMethod]
    public void Tap_And_ClampNegative()
    {
        Assert.AreEqual("input tap 10 20", AdbInput.Tap(10, 20));
        Assert.AreEqual("input tap 0 0", AdbInput.Tap(-5, -1));
    }

    [TestMethod]
    public void Swipe_ClampsDuration()
    {
        Assert.AreEqual("input swipe 1 2 3 4 200", AdbInput.Swipe(1, 2, 3, 4, 200));
        Assert.AreEqual("input swipe 1 2 3 4 10000", AdbInput.Swipe(1, 2, 3, 4, 99999));
        Assert.AreEqual("input swipe 1 2 3 4 1", AdbInput.Swipe(1, 2, 3, 4, 0));
    }

    [TestMethod]
    public void LongPress_IsZeroDistanceSwipe()
    {
        Assert.AreEqual("input swipe 5 5 5 5 600", AdbInput.LongPress(5, 5, 600));
    }

    [TestMethod]
    public void KeyEvent_Formats()
    {
        Assert.AreEqual("input keyevent 3", AdbInput.KeyEvent(3));
    }

    [TestMethod]
    public void Text_EscapesSpacesAndQuotes()
    {
        Assert.AreEqual("input text 'hello%sworld'", AdbInput.Text("hello world"));
        Assert.AreEqual("input text 'it'\\''s'", AdbInput.Text("it's"));
    }

    [TestMethod]
    public void Text_Null_Throws()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => AdbInput.Text(null!));
    }
}