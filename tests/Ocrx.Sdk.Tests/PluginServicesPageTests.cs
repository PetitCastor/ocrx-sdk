using Xunit;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// <see cref="IPluginServices.PostToPageAsync"/> and <see cref="IPluginServices.SendToPageAsync"/> on
/// the host's own services: what is sent, what is kept for a page that opens later, and what happens
/// with no session.
/// </summary>
public class PluginServicesPageTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static PluginServices New(out RecordingOutput output, out List<string> sent)
    {
        output = new RecordingOutput();
        var services = new PluginServices([], output, verbose: true, dumpFrame: null);
        var wire = new List<string>();
        services.PostToPageHandler = (json, _) =>
        {
            lock (wire)
                wire.Add(json);
            return Task.CompletedTask;
        };
        sent = wire;
        return services;
    }

    [Fact]
    public async Task PostToPage_SendsTheMessage_AndKeepsItForLaterPages()
    {
        var services = New(out _, out var sent);

        await services.PostToPageAsync("""{"type":"data"}""");

        Assert.Equal(["""{"type":"data"}"""], sent);
        Assert.Equal(["""{"type":"data"}"""], services.PageState.Snapshot());
    }

    [Fact]
    public async Task PostToPage_WithAnExplicitType_SendsTheJsonUnchanged_AndKeepsItUnderThatType()
    {
        var services = New(out _, out var sent);

        await services.PostToPageAsync("data", """{"rows":[1]}""");
        await services.PostToPageAsync("data", """{"rows":[2]}""");

        Assert.Equal(["""{"rows":[1]}""", """{"rows":[2]}"""], sent);
        Assert.Equal(["""{"rows":[2]}"""], services.PageState.Snapshot());
    }

    [Fact]
    public async Task PostToPage_WithANullType_Throws_AndNothingIsSentOrKept()
    {
        var services = New(out _, out var sent);

        await Assert.ThrowsAsync<ArgumentNullException>(() => services.PostToPageAsync(null!, "{}"));

        Assert.Empty(sent);
        Assert.Empty(services.PageState.Snapshot());
    }

    [Fact]
    public async Task PostToPage_PastTheTypeLimit_Throws_OnEitherOverload_AndSendsNothingMore()
    {
        var services = New(out _, out var sent);
        for (var i = 0; i < PluginPage.MaxRetainedTypes; i++)
            await services.PostToPageAsync($"t{i}", "{}");

        await Assert.ThrowsAsync<InvalidOperationException>(() => services.PostToPageAsync("one-more", "{}"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => services.PostToPageAsync("""{"type":"another"}"""));

        Assert.Equal(PluginPage.MaxRetainedTypes, sent.Count);
    }

    [Fact]
    public async Task SendToPage_SendsTheMessage_AndKeepsNothing()
    {
        var services = New(out _, out var sent);

        await services.SendToPageAsync("""{"type":"folder-picked"}""");

        Assert.Equal(["""{"type":"folder-picked"}"""], sent);
        Assert.Empty(services.PageState.Snapshot());
    }

    [Fact]
    public async Task WithNoSession_PostKeepsTheMessage_AndNothingThrows()
    {
        var services = new PluginServices([], new RecordingOutput(), verbose: false, dumpFrame: null);

        await services.PostToPageAsync("""{"type":"data"}""");
        await services.SendToPageAsync("""{"type":"reply"}""");

        Assert.Equal(["""{"type":"data"}"""], services.PageState.Snapshot());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("")]
    public async Task AnInvalidMessage_Throws_AndNothingIsSentOrKept(string json)
    {
        var services = New(out _, out var sent);

        await Assert.ThrowsAsync<ArgumentException>(() => services.PostToPageAsync(json));
        await Assert.ThrowsAsync<ArgumentException>(() => services.SendToPageAsync(json));

        Assert.Empty(sent);
        Assert.Empty(services.PageState.Snapshot());
    }

    [Fact]
    public async Task AWriteToAnEndedSession_IsSkipped_AndTheMessageStaysKept()
    {
        var output = new RecordingOutput();
        var services = new PluginServices([], output, verbose: true, dumpFrame: null)
        {
            PostToPageHandler = (_, _) => throw new ObjectDisposedException("TrackSession"),
        };

        await services.PostToPageAsync("""{"type":"data"}""");

        Assert.Equal(["""{"type":"data"}"""], services.PageState.Snapshot());
        Assert.Contains("page message skipped", output.Text);
    }

    [Fact]
    public async Task Replay_SendsEveryRetainedMessage_OldestFirst()
    {
        var services = New(out _, out var sent);
        await services.PostToPageAsync("""{"type":"a"}""");
        await services.PostToPageAsync("""{"type":"b"}""");
        await services.SendToPageAsync("""{"type":"once"}""");
        sent.Clear();

        await services.ReplayPageAsync(default);

        Assert.Equal(["""{"type":"a"}""", """{"type":"b"}"""], sent);
    }

    [Fact]
    public async Task Replay_WaitsForAPostAlreadyOnTheWire_SoTheNewestCopyIsLast()
    {
        var output = new RecordingOutput();
        var services = new PluginServices([], output, verbose: true, dumpFrame: null);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new List<string>();
        services.PostToPageHandler = async (json, _) =>
        {
            if (json.Contains("\"v\":2"))
            {
                entered.TrySetResult();
                await release.Task;
            }
            lock (sent)
                sent.Add(json);
        };
        await services.PostToPageAsync("""{"type":"a","v":1}""");

        var post = services.PostToPageAsync("""{"type":"a","v":2}""");
        await entered.Task.WaitAsync(Patience);
        var replay = services.ReplayPageAsync(default);
        Assert.False(replay.IsCompleted);

        release.SetResult();
        await Task.WhenAll(post, replay).WaitAsync(Patience);

        Assert.Equal(["""{"type":"a","v":1}""", """{"type":"a","v":2}""", """{"type":"a","v":2}"""], sent);
    }
}
