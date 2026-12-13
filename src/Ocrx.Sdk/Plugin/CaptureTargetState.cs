namespace Ocrx.Sdk;

/// <summary>Whether the active capture target is delivering frames. Mirrors the wire's
/// <c>CaptureSourceState</c>.</summary>
public enum CaptureTargetState
{
    /// <summary>The engine did not say (it predates the field).</summary>
    NotReported = 0,

    /// <summary>A game is selected and its window is not up yet.</summary>
    WaitingForWindow = 1,

    /// <summary>The source exists but has delivered no frame yet.</summary>
    NoFrame = 2,

    /// <summary>Frames are flowing.</summary>
    Capturing = 3,
}
