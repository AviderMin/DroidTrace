namespace DroidTrace.Core.Privilege;

/// <summary>某模式下探测到的能力集合。</summary>
public sealed record CaptureCapabilities(CaptureMode Mode, IReadOnlySet<Capability> Enabled)
{
    public bool Has(Capability capability) => Enabled.Contains(capability);
}
