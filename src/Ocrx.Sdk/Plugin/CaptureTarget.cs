using Ocrx.Contracts.Proto;

namespace Ocrx.Sdk;

/// <summary>
/// The capture target the engine is reading, for a client that has no catalog identity of its own.
/// Every field is a proto3 default against an engine older than the status fields it comes from;
/// <see cref="IsReported"/> separates that from a real answer.
/// </summary>
/// <param name="Kind">Whole monitor or game window; <see cref="CaptureTargetKind.NotReported"/> on an older engine.</param>
/// <param name="GameId">Active game id; empty for a whole monitor or an older engine.</param>
/// <param name="GameName">Active game display name; empty for a whole monitor or an older engine.</param>
/// <param name="MonitorName">Monitor being captured when whole monitor; empty otherwise.</param>
/// <param name="State">Whether frames are flowing; <see cref="CaptureTargetState.NotReported"/> on an older engine.</param>
/// <param name="ReferenceWidth">Width of the active target's ROI reference space; 0 = not reported.</param>
/// <param name="ReferenceHeight">Height of the active target's ROI reference space; 0 = not reported.</param>
/// <param name="Generation">Increments on every target switch; 0 = not reported. Compare with
/// <see cref="TickData.CaptureTargetGeneration"/> to discard a tick from another target.</param>
public sealed record CaptureTarget(
    CaptureTargetKind Kind,
    string GameId,
    string GameName,
    string MonitorName,
    CaptureTargetState State,
    int ReferenceWidth,
    int ReferenceHeight,
    ulong Generation)
{
    /// <summary>What an engine that predates the target fields amounts to.</summary>
    public static CaptureTarget NotReported { get; } = new(
        CaptureTargetKind.NotReported, string.Empty, string.Empty, string.Empty,
        CaptureTargetState.NotReported, 0, 0, 0);

    /// <summary>The engine reported its capture target at all.</summary>
    public bool IsReported => Kind != CaptureTargetKind.NotReported;

    internal static CaptureTarget From(StatusResponse status) => new(
        Kind: status.ActiveSourceKind switch
        {
            CaptureSourceKind.WholeMonitor => CaptureTargetKind.WholeMonitor,
            CaptureSourceKind.GameWindow => CaptureTargetKind.GameWindow,
            _ => CaptureTargetKind.NotReported,
        },
        GameId: status.ActiveGameId,
        GameName: status.ActiveGameName,
        MonitorName: status.MonitorName,
        State: status.SourceState switch
        {
            CaptureSourceState.WaitingForWindow => CaptureTargetState.WaitingForWindow,
            CaptureSourceState.NoFrame => CaptureTargetState.NoFrame,
            CaptureSourceState.Capturing => CaptureTargetState.Capturing,
            _ => CaptureTargetState.NotReported,
        },
        ReferenceWidth: (int)status.ActiveReferenceWidth,
        ReferenceHeight: (int)status.ActiveReferenceHeight,
        Generation: status.CaptureTargetGeneration);
}
