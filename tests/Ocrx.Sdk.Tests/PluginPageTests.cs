using Grpc.Core;
using Ocrx.Contracts;
using Ocrx.Contracts.Proto;
using Xunit;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// The page contract on the wire and through the host: the Hello flag, the three page arms reaching
/// the plugin without stalling ticks, and the old-peer cases that must behave as before.
/// </summary>
public class PluginPageTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static TrackSession Session(RecordingClientStreamWriter<TrackRequest> writer,
        params TrackResponse[] responses)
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

    private static TickDispatcher Dispatcher(StubPlugin plugin, out PluginServices services,
        out RecordingOutput output)
    {
        output = new RecordingOutput();
        services = new PluginServices([], output, verbose: true, dumpFrame: null);
        return new TickDispatcher(plugin, services, output);
    }

    [Fact]
    public void WireIdentity_IsHelloFieldFour_RequestArmFour_ResponseArmsSixAndSeven()
    {
        Assert.Equal(4, Hello.HasPageFieldNumber);
        Assert.Equal(4, TrackRequest.PluginToPageFieldNumber);
        Assert.Equal(6, TrackResponse.PageToPluginFieldNumber);
        Assert.Equal(7, TrackResponse.PageOpenedFieldNumber);
        Assert.Equal(1, PluginToPage.JsonFieldNumber);
        Assert.Equal(1, PageToPlugin.JsonFieldNumber);
    }

    [Fact]
    public void TheCap_IsTheContractsWireLimit()
        => Assert.Equal(WireLimits.MaxPageMessageBytes, PluginPage.MaxMessageBytes);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Hello_CarriesTheDeclaredPageFlag(bool declared)
    {
        var writer = new RecordingClientStreamWriter<TrackRequest>();
        await using var session = Session(writer);

        await session.SendHelloAsync("stub", 1, hasSettingsWindow: false, hasPage: declared);

        Assert.Equal(declared, Assert.Single(writer.Messages).Hello.HasPage);
    }

    [Fact]
    public async Task Hello_WithoutThePageArgument_DeclaresNoPage()
    {
        var writer = new RecordingClientStreamWriter<TrackRequest>();
        await using var session = Session(writer);

        await session.SendHelloAsync("stub", 1, hasSettingsWindow: true);

        var hello = Assert.Single(writer.Messages).Hello;
        Assert.False(hello.HasPage);
        Assert.True(hello.HasSettingsWindow);
    }

    [Fact]
    public async Task PostToPage_WritesThePluginToPageArm_WithTheJsonUntouched()
    {
        var writer = new RecordingClientStreamWriter<TrackRequest>();
        await using var session = Session(writer);
        const string json = """{ "type" : "data",  "é": "😀" }""";

        await session.PostToPageAsync(json, CancellationToken.None);

        Assert.Equal(json, Assert.Single(writer.Messages).PluginToPage.Json);
    }

    [Fact]
    public async Task PageArms_ReachTheirHandlers_WithoutYieldingATick()
    {
        var writer = new RecordingClientStreamWriter<TrackRequest>();
        await using var session = Session(writer,
            new TrackResponse { PageOpened = new PageOpened() },
            new TrackResponse { PageToPlugin = new PageToPlugin { Json = """{"type":"pick"}""" } },
            new TrackResponse { Tick = new TickResult { TimestampMs = 1, FrameSeq = 3 } });
        var received = new List<string>();
        var opened = 0;
        session.PageToPluginHandler = (json, _) => received.Add(json);
        session.PageOpenedHandler = _ => opened++;

        var ticks = new List<TickData>();
        await foreach (var tick in session.Ticks(CancellationToken.None))
            ticks.Add(tick);

        Assert.Equal(["""{"type":"pick"}"""], received);
        Assert.Equal(1, opened);
        Assert.Equal(3ul, Assert.Single(ticks).FrameSeq);
    }

    [Fact]
    public async Task PageArms_WithNoHandlerWired_AreDropped()
    {
        var writer = new RecordingClientStreamWriter<TrackRequest>();
        await using var session = Session(writer,
            new TrackResponse { PageOpened = new PageOpened() },
            new TrackResponse { PageToPlugin = new PageToPlugin { Json = "{}" } },
            new TrackResponse { Tick = new TickResult { TimestampMs = 1, FrameSeq = 3 } });

        var ticks = new List<TickData>();
        await foreach (var tick in session.Ticks(CancellationToken.None))
            ticks.Add(tick);

        Assert.Single(ticks);
    }

    [Fact]
    public async Task ADefaultPlugin_HasNoPage_AndOnPageMessageIsANoOp()
    {
        IOcrxPlugin plugin = new BareboneStubPlugin();

        Assert.False(plugin.HasPage);
        await plugin.OnPageMessage("{}", new PluginServices([], new RecordingOutput(), true, null), default);
    }

    [Fact]
    public async Task AnOlderServicesImplementation_GetsNoOpPageMethods()
    {
        IPluginServices services = new LegacyPluginServices();

        await services.PostToPageAsync("{}");
        await services.PostToPageAsync("data", "{}");
        await services.SendToPageAsync("{}");
    }

    [Fact]
    public async Task Dispatcher_HandsEachPageMessageToThePlugin_InOrder_WithTheServices()
    {
        var received = new List<string>();
        IPluginServices? seen = null;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var plugin = new StubPlugin(onPageMessage: (json, services, _) =>
        {
            seen = services;
            received.Add(json);
            if (received.Count == 3)
                done.SetResult();
            return Task.CompletedTask;
        });
        var dispatcher = Dispatcher(plugin, out var services, out _);

        dispatcher.PageMessage("1", default);
        dispatcher.PageMessage("2", default);
        dispatcher.PageMessage("3", default);
        await done.Task.WaitAsync(Patience);

        Assert.Equal(["1", "2", "3"], received);
        Assert.Same(services, seen);
    }

    [Fact]
    public async Task Dispatcher_KeepsTicksFlowing_WhileThePluginHandlesAPageMessage()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var plugin = new StubPlugin(onPageMessage: (_, _, _) =>
        {
            entered.SetResult();
            gate.Task.Wait();   // synchronous: only the off-loop hand-off keeps the caller free
            return Task.CompletedTask;
        });
        var dispatcher = Dispatcher(plugin, out _, out _);

        dispatcher.PageMessage("{}", default);
        await entered.Task.WaitAsync(Patience);

        await dispatcher.DispatchAsync(TickFactory.Tick(1), default).WaitAsync(Patience);
        Assert.Single(plugin.Ticks);

        gate.SetResult();
    }

    [Fact]
    public async Task Dispatcher_LogsAThrowingOnPageMessage_AndDeliversTheNext()
    {
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var plugin = new StubPlugin(onPageMessage: (json, _, _) =>
        {
            if (json == "\"bad\"")
                throw new InvalidOperationException("no such command");
            next.SetResult();
            return Task.CompletedTask;
        });
        var dispatcher = Dispatcher(plugin, out _, out var output);

        dispatcher.PageMessage("\"bad\"", default);
        dispatcher.PageMessage("\"good\"", default);
        await next.Task.WaitAsync(Patience);

        Assert.Contains("page message failed: no such command", output.Text);
    }

    [Fact]
    public void Dispatcher_DropsAPageMessageOverTheCap_AndSaysSo()
    {
        var plugin = new StubPlugin(onPageMessage: (_, _, _) => throw new InvalidOperationException("delivered"));
        var dispatcher = Dispatcher(plugin, out _, out var output);

        dispatcher.PageMessage("\"" + new string('a', PluginPage.MaxMessageBytes) + "\"", default);

        Assert.Contains("dropped a page message over", output.Text);
    }

    [Fact]
    public async Task Dispatcher_OnPageOpened_ReplaysTheRetainedState_OldestFirst()
    {
        var plugin = new StubPlugin { HasPage = true };
        var dispatcher = Dispatcher(plugin, out var services, out _);
        await services.PostToPageAsync("""{"type":"data","v":1}""");
        await services.PostToPageAsync("""{"type":"settings"}""");
        await services.PostToPageAsync("""{"type":"data","v":2}""");
        var sent = new List<string>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.PostToPageHandler = (json, _) =>
        {
            sent.Add(json);
            if (sent.Count == 2)
                done.SetResult();
            return Task.CompletedTask;
        };

        dispatcher.PageOpened(default);
        await done.Task.WaitAsync(Patience);

        Assert.Equal(["""{"type":"settings"}""", """{"type":"data","v":2}"""], sent);
    }
}
