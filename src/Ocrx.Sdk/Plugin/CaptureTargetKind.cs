namespace Ocrx.Sdk;

/// <summary>What the engine is capturing. Mirrors the wire's <c>CaptureSourceKind</c> so no plugin
/// signature names a generated proto type.</summary>
public enum CaptureTargetKind
{
    /// <summary>The engine did not say (it predates the field). Not the same as a whole monitor.</summary>
    NotReported = 0,

    /// <summary>A whole monitor.</summary>
    WholeMonitor = 1,

    /// <summary>A game's window.</summary>
    GameWindow = 2,
}
