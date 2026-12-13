using Ocrx.Contracts.Proto;
using Xunit;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// The status message becoming the SDK's own value. Worth its own tests because two of the fields
/// are not copies: the cadence has a fallback for an engine too old to report it, and the version
/// has a rule about which of two sources wins.
/// </summary>
public class EngineInfoTests
{
    [Fact]
    public void DefaultScanInterval_Is250Milliseconds()
        => Assert.Equal(TimeSpan.FromMilliseconds(250), EngineDefaults.DefaultScanInterval);

    [Fact]
    public void From_CopiesWhatTheEngineReported()
    {
        var status = new StatusResponse
        {
            EngineVersion = "1.4.2",
            FrameWidth = 3840,
            FrameHeight = 2160,
            ReplayMode = true,
            OcrLanguage = "en-US",
            ScanIntervalMs = 250,
        };
        status.ConnectedClients.Add("refinery");
        status.ConnectedClients.Add("mission");

        var info = EngineInfo.From(status);

        Assert.Equal("1.4.2", info.EngineVersion);
        Assert.Equal(3840, info.FrameWidth);
        Assert.Equal(2160, info.FrameHeight);
        Assert.True(info.ReplayMode);
        Assert.Equal("en-US", info.OcrLanguage);
        Assert.Equal(["refinery", "mission"], info.ConnectedClients);
        Assert.Equal(TimeSpan.FromMilliseconds(250), info.ScanInterval);
    }

    [Fact]
    public void From_CarriesTheFrameSequenceAndTheGenerationOfOneResponse()
    {
        var info = EngineInfo.From(new StatusResponse { FrameSeq = 42, CaptureTargetGeneration = 7 });

        Assert.Equal(42ul, info.FrameSeq);
        Assert.Equal(7ul, info.Target.Generation);
    }

    /// <summary>
    /// Nothing session-scoped is known from a status read alone, and claiming a negotiated version
    /// that was never negotiated is exactly what the handshake refuses elsewhere.
    /// </summary>
    [Fact]
    public void From_WithoutASession_ReportsNoNegotiatedProtocol()
        => Assert.Equal(0u, EngineInfo.From(new StatusResponse()).NegotiatedProtocol);

    /// <summary>
    /// An engine older than <c>scan_interval_ms</c> sends the proto3 default, and 0 ms as a cadence
    /// would have a plugin conclude every debounce had already elapsed.
    /// </summary>
    [Fact]
    public void From_AgainstAnEngineThatDoesNotReportItsCadence_FallsBackToTheDefault()
        => Assert.Equal(EngineDefaults.DefaultScanInterval,
            EngineInfo.From(new StatusResponse()).ScanInterval);

    [Fact]
    public void ConnectedClients_IsACopy_NotTheProtoCollection()
    {
        var status = new StatusResponse();
        status.ConnectedClients.Add("refinery");

        var info = EngineInfo.From(status);
        status.ConnectedClients.Add("mission");

        // A plugin holding an EngineInfo must not see a later mutation of the message it came from.
        Assert.Equal(["refinery"], info.ConnectedClients);
    }

    [Fact]
    public void Target_CopiesTheActiveCaptureTarget()
    {
        var target = EngineInfo.From(new StatusResponse
        {
            ActiveSourceKind = CaptureSourceKind.GameWindow,
            ActiveGameId = "sc",
            ActiveGameName = "Star Citizen",
            MonitorName = "",
            SourceState = CaptureSourceState.Capturing,
            ActiveReferenceWidth = 1920,
            ActiveReferenceHeight = 1080,
            CaptureTargetGeneration = 7,
        }).Target;

        Assert.True(target.IsReported);
        Assert.Equal(CaptureTargetKind.GameWindow, target.Kind);
        Assert.Equal("sc", target.GameId);
        Assert.Equal("Star Citizen", target.GameName);
        Assert.Equal(CaptureTargetState.Capturing, target.State);
        Assert.Equal(1920, target.ReferenceWidth);
        Assert.Equal(1080, target.ReferenceHeight);
        Assert.Equal(7ul, target.Generation);
    }

    [Theory]
    [InlineData(CaptureSourceState.WaitingForWindow, CaptureTargetState.WaitingForWindow)]
    [InlineData(CaptureSourceState.NoFrame, CaptureTargetState.NoFrame)]
    [InlineData(CaptureSourceState.Capturing, CaptureTargetState.Capturing)]
    public void Target_MapsEverySourceState(CaptureSourceState wire, CaptureTargetState expected)
        => Assert.Equal(expected, EngineInfo.From(new StatusResponse { SourceState = wire }).Target.State);

    [Fact]
    public void Target_WholeMonitor_CarriesTheMonitorName()
    {
        var target = EngineInfo.From(new StatusResponse
        {
            ActiveSourceKind = CaptureSourceKind.WholeMonitor,
            MonitorName = "DISPLAY1",
        }).Target;

        Assert.Equal(CaptureTargetKind.WholeMonitor, target.Kind);
        Assert.Equal("DISPLAY1", target.MonitorName);
        Assert.Empty(target.GameId);
    }

    /// <summary>
    /// An older engine sends every new field as its proto3 default; that must read as "not
    /// reported", not as a whole monitor with a 0x0 reference space.
    /// </summary>
    [Fact]
    public void Target_AgainstAnOlderEngine_IsNotReported()
    {
        var target = EngineInfo.From(new StatusResponse()).Target;

        Assert.False(target.IsReported);
        Assert.Equal(CaptureTarget.NotReported, target);
        Assert.Equal(CaptureTargetKind.NotReported, target.Kind);
        Assert.Equal(CaptureTargetState.NotReported, target.State);
        Assert.Equal(0, target.ReferenceWidth);
        Assert.Equal(0ul, target.Generation);
    }

    [Fact]
    public void Target_SurvivesAWireRoundTrip()
    {
        var sent = new StatusResponse
        {
            ActiveSourceKind = CaptureSourceKind.WholeMonitor,
            SourceState = CaptureSourceState.NoFrame,
            ActiveReferenceWidth = 2560,
            ActiveReferenceHeight = 1440,
            CaptureTargetGeneration = 3,
        };

        var received = StatusResponse.Parser.ParseFrom(Google.Protobuf.MessageExtensions.ToByteArray(sent));

        Assert.Equal(sent, received);
        Assert.Equal(3ul, EngineInfo.From(received).Target.Generation);
    }

    /// <summary>An engine that predates the fields parses a new status message and skips them.</summary>
    [Fact]
    public void Target_OldPeer_IgnoresUnknownFields()
    {
        var bytes = Google.Protobuf.MessageExtensions.ToByteArray(new StatusResponse
        {
            EngineVersion = "3.0.1",
            ActiveSourceKind = CaptureSourceKind.GameWindow,
            CaptureTargetGeneration = 9,
        });

        Assert.Equal("3.0.1", StatusResponse.Parser.ParseFrom(bytes).EngineVersion);
    }
}
