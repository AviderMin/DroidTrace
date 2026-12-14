namespace DroidTrace.Core.Scrcpy;

/// <summary>反控输入事件模型。实际注入经 scrcpy control socket，见 ScrcpyServerManager TODO。</summary>
public abstract record ScrcpyInput;

public sealed record TapInput(int X, int Y) : ScrcpyInput;
public sealed record SwipeInput(int X1, int Y1, int X2, int Y2, int DurationMs) : ScrcpyInput;
public sealed record ScrollInput(int X, int Y, int DeltaY) : ScrcpyInput;
public sealed record KeyInput(int KeyCode) : ScrcpyInput;
public sealed record TextInput(string Text) : ScrcpyInput;
