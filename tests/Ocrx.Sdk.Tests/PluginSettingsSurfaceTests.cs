using Ocrx.Contracts;
using Xunit;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// The plugin-facing surface a settings edit relies on: the connection hook gets live services, a
/// plugin rebuilds its outputs through <see cref="IPluginServices"/>, the output pipeline can swap its
/// composed sink live, and a config clones, persists and reloads.
/// </summary>
public class PluginSettingsSurfaceTests
{
    private static CaptureRecord Record(string text = "SETUP")
        => new(DateTime.UtcNow, "plugin", TriggerKind.Auto, text);

    // ---------- connection hook ----------

    [Fact]
    public async Task OnConnect_ProvidesLiveServicesForThePagesInitialState()
    {
        const string state = """{"type":"ocrx.settings.fields","fields":[]}""";
        string? posted = null;
        var plugin = new StubPlugin(onConnected: async (services, ct) =>
            await services.PostToPageAsync(state, ct));
        var output = new RecordingOutput();
        var services = new PluginServices([], output, verbose: false, dumpFrame: null)
        {
            PostToPageHandler = (json, _) =>
            {
                posted = json;
                return Task.CompletedTask;
            },
        };
        var dispatcher = new TickDispatcher(plugin, services, output);

        await dispatcher.OnConnectedAsync(default);

        Assert.Equal(state, posted);
    }

    [Fact]
    public async Task OnConnect_WhenTheHookThrows_TheFailureIsLoggedAndSwallowed()
    {
        var plugin = new StubPlugin(onConnected: (_, _) => throw new InvalidOperationException("publish exploded"))
        {
            Name = "signature",
        };
        var output = new RecordingOutput();
        var services = new PluginServices([], output, verbose: false, dumpFrame: null);
        var dispatcher = new TickDispatcher(plugin, services, output);

        await dispatcher.OnConnectedAsync(default);

        Assert.Contains("connection initialization failed", output.Text);
        Assert.Contains("publish exploded", output.Text);
    }

    // ---------- rebuild through the services ----------

    [Fact]
    public async Task RebuildOutputs_InvokesTheHostHandlerWithTheConfig()
    {
        var services = new PluginServices([], new RecordingOutput(), verbose: false, dumpFrame: null);
        PluginConfig? seen = null;
        services.RebuildOutputsHandler = (cfg, _) => { seen = cfg; return Task.CompletedTask; };
        var config = new BareConfig { PipeName = "P" };

        await services.RebuildOutputsAsync(config);

        Assert.Same(config, seen);
    }

    [Fact]
    public async Task RebuildOutputs_WithNoHandler_IsANoOp()
    {
        var services = new PluginServices([], new RecordingOutput(), verbose: false, dumpFrame: null);

        // A test double or embedding host that never wired the seam: the default path does nothing.
        await services.RebuildOutputsAsync(new BareConfig());
    }

    // ---------- live sink swap ----------

    [Fact]
    public async Task ReplaceSink_SwapsLive_DisposingTheOldAndDeliveringToTheNew()
    {
        var output = new RecordingOutput();
        var first = new FakeRecordSink();
        var pipeline = new PluginOutputPipeline(first, output);
        pipeline.Start(CancellationToken.None);

        var second = new FakeRecordSink();
        await pipeline.ReplaceSinkAsync(second);

        Assert.True(first.Disposed);

        var record = Record();
        pipeline.Enqueue(record);
        await pipeline.CompleteAndDrainAsync();

        Assert.Contains(record, second.Received);
        Assert.Empty(first.Received);
        Assert.True(second.Disposed);
    }

    // ---------- config clone and persist ----------

    [Fact]
    public void Save_RoundTripsThroughLoad_IncludingDerivedFields()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ocrx-cfg-{Guid.NewGuid():N}.json");
        try
        {
            new SaveConfig { PipeName = "PipeX", Theme = "midnight" }.Save(path);

            var loaded = PluginConfig.Load<SaveConfig>(path);

            Assert.Equal("PipeX", loaded.PipeName);
            Assert.Equal("midnight", loaded.Theme);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Save_CreatesMissingDirectories()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ocrx-cfg-{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "nested", "config.json");
        try
        {
            new SaveConfig().Save(path);

            Assert.True(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// The edit cycle a settings page runs: clone the loaded config, change the clone, save it. An
    /// output path the file spelled relative stays relative, and the live config is untouched.
    /// </summary>
    [Fact]
    public void CloneThenSave_KeepsLoadedRelativeOutputPaths_AndLeavesTheOriginalUntouched()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ocrx-settings-{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "config.json");
        Directory.CreateDirectory(dir);
        new SaveConfig
        {
            Theme = "light",
            Outputs = [new SinkSpec { Type = "json", Path = "records.jsonl" }],
        }.Save(path);
        var config = PluginConfig.Load<SaveConfig>(path);

        try
        {
            var edited = config.CloneForSettings<SaveConfig>(path);
            edited.Theme = "dark";
            edited.Save(path);

            var text = File.ReadAllText(path);
            Assert.Contains("\"path\": \"records.jsonl\"", text);
            Assert.Contains("\"theme\": \"dark\"", text);
            Assert.Equal("light", config.Theme);
            Assert.NotSame(config.Outputs[0], edited.Outputs[0]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class BareConfig : PluginConfig;

    private sealed class SaveConfig : PluginConfig
    {
        public string Theme { get; set; } = "light";
    }
}
