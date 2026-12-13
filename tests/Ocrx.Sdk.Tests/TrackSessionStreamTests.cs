using Google.Protobuf;
using Grpc.Core;
using Ocrx.Contracts.Proto;
using Xunit;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// What <see cref="TrackSession.Ticks"/> does with response arms that are not ticks: the stream end,
/// and the arms an engine built against SDK 2.x may still send.
/// </summary>
public class TrackSessionStreamTests
{
    [Fact]
    public void StreamEnd_IsTheFieldFourTrackResponseArm()
    {
        var response = new TrackResponse { StreamEnd = new StreamEnd() };

        Assert.Equal(4, TrackResponse.StreamEndFieldNumber);
        Assert.Equal(TrackResponse.MsgOneofCase.StreamEnd, response.MsgCase);
    }

    [Fact]
    public async Task StreamEnd_HalfClosesTheRequestStreamAndEndsTicksNormally()
    {
        var writer = new RecordingClientStreamWriter<TrackRequest>();
        await using var session = Session(writer,
        [
            new TrackResponse { Tick = new TickResult { TimestampMs = 1_000, FrameSeq = 7 } },
            new TrackResponse { StreamEnd = new StreamEnd() },
        ]);

        var ticks = new List<TickData>();
        await foreach (var tick in session.Ticks(CancellationToken.None))
            ticks.Add(tick);

        Assert.Equal(7ul, Assert.Single(ticks).FrameSeq);
        Assert.Equal(1, writer.CompleteCalls);
    }

    /// <summary>
    /// An engine built against SDK 2.x may still send apply_settings (3, an ApplySettings carrying
    /// theme = dark here) or open_settings (5, an empty OpenSettings). Both numbers are reserved now,
    /// so the plugin parses them as an unknown field, skips the response and keeps reading ticks.
    /// </summary>
    [Theory]
    [InlineData(3, "0a0d0a057468656d65120464 61726b")]
    [InlineData(5, "")]
    public async Task ARetiredResponseArm_FromAnOlderEngine_IsSkippedWithoutYieldingATick(int field, string payloadHex)
    {
        var retired = TrackResponse.Parser.ParseFrom(LengthDelimited(field, Convert.FromHexString(payloadHex.Replace(" ", ""))));
        Assert.Equal(TrackResponse.MsgOneofCase.None, retired.MsgCase);

        var writer = new RecordingClientStreamWriter<TrackRequest>();
        await using var session = Session(writer,
        [
            retired,
            new TrackResponse { Tick = new TickResult { TimestampMs = 1_000, FrameSeq = 7 } },
        ]);

        var ticks = new List<TickData>();
        await foreach (var tick in session.Ticks(CancellationToken.None))
            ticks.Add(tick);

        Assert.Equal(7ul, Assert.Single(ticks).FrameSeq);
        Assert.Empty(writer.Messages);
    }

    private static byte[] LengthDelimited(int field, byte[] payload)
        => [(byte)((field << 3) | 2), (byte)payload.Length, .. payload];

    private static TrackSession Session(RecordingClientStreamWriter<TrackRequest> writer, TrackResponse[] responses)
    {
        var call = new AsyncDuplexStreamingCall<TrackRequest, TrackResponse>(
            writer,
            new QueueAsyncStreamReader<TrackResponse>(responses),
            Task.FromResult(new Metadata()),
            () => new Status(StatusCode.OK, string.Empty),
            () => new Metadata(),
            () => { });
        return new TrackSession(call);
    }
}
