using Ocrx.Sdk;
using Ocrx.Sdk.Testing;
using Xunit;

namespace Ocrx.Sdk.Testing.Tests;

public class FakePluginServicesTests
{
    [Fact]
    public async Task SendPageMessageAsync_DrivesThePlugin_AndRecordsWhatItSentBack()
    {
        var services = new FakePluginServices();
        var plugin = new EchoPagePlugin();

        await services.SendPageMessageAsync(plugin, """{"type":"ping"}""");
        await services.SendPageMessageAsync(plugin, """{"type":"ping"}""");

        Assert.Equal(
            [
                """{"type":"pong"}""", """{"type":"count","pings":1}""",
                """{"type":"pong"}""", """{"type":"count","pings":2}""",
            ],
            services.SentToPage);
    }

    [Fact]
    public async Task PageState_IsWhatALaterPageWouldGet_TheLatestPostOfEachType()
    {
        var services = new FakePluginServices();
        var plugin = new EchoPagePlugin();

        await services.SendPageMessageAsync(plugin, """{"type":"ping"}""");
        await services.SendPageMessageAsync(plugin, """{"type":"ping"}""");

        Assert.Equal(["""{"type":"count","pings":2}"""], services.PageState);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("")]
    public async Task SendPageMessageAsync_RefusesAMessageNoPageCouldSend(string json)
    {
        var services = new FakePluginServices();

        await Assert.ThrowsAsync<ArgumentException>(() => services.SendPageMessageAsync(new EchoPagePlugin(), json));
    }

    [Fact]
    public async Task PostToPageAsync_WithAnExplicitType_IsRecorded_AndKeptUnderThatType()
    {
        var services = new FakePluginServices();

        await services.PostToPageAsync("data", """{"rows":[1]}""");
        await services.PostToPageAsync("""{"type":"data","rows":[2]}""");

        Assert.Equal(["""{"rows":[1]}""", """{"type":"data","rows":[2]}"""], services.SentToPage);
        Assert.Equal(["""{"type":"data","rows":[2]}"""], services.PageState);
    }

    [Fact]
    public async Task PostToPageAsync_WithANullType_Throws_AndRecordsNothing()
    {
        var services = new FakePluginServices();

        await Assert.ThrowsAsync<ArgumentNullException>(() => services.PostToPageAsync(null!, "{}"));

        Assert.Empty(services.SentToPage);
        Assert.Empty(services.PageState);
    }

    [Fact]
    public async Task PostAndSend_CheckTheMessageLikeTheHost()
    {
        var services = new FakePluginServices();

        await Assert.ThrowsAsync<ArgumentException>(() => services.PostToPageAsync("not json"));
        await Assert.ThrowsAsync<ArgumentException>(() => services.SendToPageAsync("not json"));

        Assert.Empty(services.SentToPage);
        Assert.Empty(services.PageState);
    }

    [Fact]
    public void Emit_Records_WithoutPrinting()
    {
        var services = new FakePluginServices();
        var record = new CaptureRecord(DateTime.Now, "tracker", TriggerKind.Auto, "raw");

        services.Emit(record);

        Assert.Same(record, Assert.Single(services.Emitted));
        Assert.Empty(services.Logs);
    }

    [Fact]
    public void Log_And_LogVerbose_AreCaptured()
    {
        var services = new FakePluginServices();

        services.Log("line one");
        services.LogVerbose("verbose line");

        Assert.Equal(["line one"], services.Logs);
        Assert.Equal(["verbose line"], services.VerboseLogs);
    }

    [Fact]
    public async Task DumpFrameAsync_DefaultsToAFabricatedTempPath()
    {
        var services = new FakePluginServices();

        var path = await services.DumpFrameAsync(null, "prefix", CancellationToken.None);

        Assert.NotNull(path);
        Assert.StartsWith("prefix-", Path.GetFileName(path));
        Assert.Equal(Path.GetTempPath().TrimEnd('\\', '/'), Path.GetDirectoryName(path)!.TrimEnd('\\', '/'));
    }

    [Fact]
    public async Task DumpFrameAsync_HandlerOverridesTheDefault()
    {
        var services = new FakePluginServices
        {
            DumpFrameHandler = (_, _, _) => Task.FromResult<string?>("fixed-path.png"),
        };

        var path = await services.DumpFrameAsync(null, "prefix", CancellationToken.None);

        Assert.Equal("fixed-path.png", path);
    }

    [Fact]
    public async Task ReadRoiAsync_DefaultsToNull()
    {
        var services = new FakePluginServices();
        var roi = new RoiSubscription("panel", new Ocrx.Contracts.RoiRect(0, 0, 10, 10), 1.0, RoiKind.Text);

        var result = await services.ReadRoiAsync(roi, CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public void CaptureRecord_DefaultsToObservationWithNoFields()
    {
        var record = new CaptureRecord(DateTime.Now, "tracker", TriggerKind.Auto, "raw");

        Assert.Equal(RecordKind.Observation, record.Kind);
        Assert.Null(record.Fields);
    }

    [Fact]
    public void EmitCleared_RecordsIntoCleared_WithoutTouchingEmitted()
    {
        var services = new FakePluginServices();
        var timestamp = DateTime.Now;

        services.EmitCleared(timestamp, "tracker");

        var cleared = Assert.Single(services.Cleared);
        Assert.Equal(RecordKind.Cleared, cleared.Kind);
        Assert.Equal("tracker", cleared.Plugin);
        Assert.Equal(timestamp, cleared.Timestamp);
        Assert.Empty(services.Emitted);
    }

    [Fact]
    public async Task PublishSettingsAsync_RecordsTheSpec()
    {
        var services = new FakePluginServices();
        var spec = new SettingsSpec([new SettingsField("theme", "Theme", SettingsFieldType.Select, "dark")]);

        await services.PublishSettingsAsync(spec);

        Assert.Same(spec, Assert.Single(services.Published));
    }

    [Fact]
    public async Task RebuildOutputsAsync_RecordsTheConfig()
    {
        var services = new FakePluginServices();
        var config = new StubConfig();

        await services.RebuildOutputsAsync(config);

        Assert.Same(config, Assert.Single(services.Rebuilt));
    }

    [Fact]
    public void Engine_IsSettable()
    {
        var services = new FakePluginServices();
        var engine = new EngineInfo("v2", 3, 2560, 1440, ReplayMode: true, OcrLanguage: "fr",
            ConnectedClients: ["x"], ScanInterval: TimeSpan.FromSeconds(1));

        services.Engine = engine;

        Assert.Same(engine, services.Engine);
    }

    private sealed class StubConfig : PluginConfig;
}
