using System.Text.Json;
using Ocrx.Sdk.Forms;
using Xunit;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// <see cref="SettingsPage"/> against the host's own services: the fields it keeps for the page, the
/// edits it checks before the plugin sees them, and the answers it sends back.
/// </summary>
public class SettingsPageTests
{
    private const string Edit = SettingsPage.EditMessageType;

    private sealed class Rig
    {
        public List<SettingsEdit> Edits { get; } = [];

        public List<FormField> Fields { get; set; } =
        [
            new SelectField("mode", "Mode", "a", [new SelectOption("a", "A"), new SelectOption("b", "B")]),
            new ToggleField("on", "On", true, "Shown under the box"),
            new IntField("size", "Size", 12, Min: 8, Max: 32, Step: 2, Unit: "px"),
            new FloatField("ratio", "Ratio", 0.5, Min: 0, Max: 1, Step: 0.1),
            new FloatField("free", "Free", 1.5),
            new GroupField("more", "More", [new StringField("name", "Name", "x"), new HelpField("help", "Some text")]),
        ];

        public Func<SettingsEdit, Task<SettingsResult>>? OnEdit { get; set; }

        public PluginServices Services { get; }

        public List<string> Sent { get; } = [];

        public SettingsPage Page { get; }

        public Rig()
        {
            Services = new PluginServices([], new RecordingOutput(), verbose: true, dumpFrame: null);
            Services.PostToPageHandler = (json, _) =>
            {
                lock (Sent) Sent.Add(json);
                return Task.CompletedTask;
            };
            Page = new SettingsPage(() => Fields, edit =>
            {
                Edits.Add(edit);
                return OnEdit?.Invoke(edit) ?? Task.FromResult(SettingsResult.Refresh(Fields));
            });
        }

        public Task<bool> SendAsync(string json) => Page.HandleAsync(json, Services);

        public Task<bool> EditAsync(string field, string valueJson, string page = "p1", long seq = 1)
            => SendAsync($$"""{"type":"{{Edit}}","page":"{{page}}","seq":{{seq}},"field":"{{field}}","value":{{valueJson}}}""");

        public JsonElement LastSent() => JsonDocument.Parse(Sent[^1]).RootElement;
    }

    private static string? ErrorOf(JsonElement result)
        => result.GetProperty("error").ValueKind == JsonValueKind.Null ? null : result.GetProperty("error").GetString();

    [Fact]
    public async Task Publish_KeepsTheFieldsForThePage_InTheWireShapeTheFormReads()
    {
        var rig = new Rig();

        await rig.Page.PublishAsync(rig.Services);

        var kept = Assert.Single(rig.Services.PageState.Snapshot());
        Assert.Equal(kept, Assert.Single(rig.Sent));
        var root = JsonDocument.Parse(kept).RootElement;
        Assert.Equal(SettingsPage.FieldsMessageType, root.GetProperty("type").GetString());
        var fields = root.GetProperty("fields").EnumerateArray().ToArray();
        Assert.Equal(["select", "toggle", "int", "float", "float", "group"], fields.Select(f => f.GetProperty("kind").GetString()));

        Assert.Equal("b", fields[0].GetProperty("options")[1].GetProperty("value").GetString());
        Assert.True(fields[1].GetProperty("value").GetBoolean());
        Assert.Equal("Shown under the box", fields[1].GetProperty("description").GetString());
        Assert.Equal(JsonValueKind.Null, fields[0].GetProperty("description").ValueKind);
        Assert.Equal(12, fields[2].GetProperty("value").GetInt32());
        Assert.Equal(8, fields[2].GetProperty("min").GetDouble());
        Assert.Equal(32, fields[2].GetProperty("max").GetDouble());
        Assert.Equal(2, fields[2].GetProperty("step").GetDouble());
        Assert.Equal("px", fields[2].GetProperty("unit").GetString());
        Assert.Equal(JsonValueKind.Null, fields[4].GetProperty("min").ValueKind);
        var inner = fields[5].GetProperty("fields").EnumerateArray().ToArray();
        Assert.Equal("string", inner[0].GetProperty("kind").GetString());
        Assert.Equal("Some text", inner[1].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Publish_Again_ReplacesTheKeptFields()
    {
        var rig = new Rig();
        await rig.Page.PublishAsync(rig.Services);
        rig.Fields = [new ToggleField("on", "On", false)];

        await rig.Page.PublishAsync(rig.Services);

        Assert.Contains("\"value\":false", Assert.Single(rig.Services.PageState.Snapshot()));
    }

    [Fact]
    public async Task Publish_FieldsThePageCannotDraw_Throws_AndSendsNothing()
    {
        var rig = new Rig { Fields = [new ToggleField("a", "A", true), new ToggleField("a", "B", true)] };

        await Assert.ThrowsAsync<ArgumentException>(() => rig.Page.PublishAsync(rig.Services));

        Assert.Empty(rig.Sent);
    }

    [Theory]
    [InlineData("""{"type":"pick"}""")]
    [InlineData("""{"type":"ocrx.settingsfields"}""")]
    [InlineData("""[1,2]""")]
    [InlineData("""{"kind":"ocrx.settings.edit"}""")]
    public async Task Handle_AMessageThatIsNotTheForms_ReturnsFalse(string json)
    {
        var rig = new Rig();

        Assert.False(await rig.SendAsync(json));
        Assert.Empty(rig.Sent);
    }

    [Theory]
    [InlineData("""{"type":"ocrx.settings.something-newer"}""")]
    [InlineData("""{"type":"ocrx.settings.edit","seq":1}""")]
    public async Task Handle_AFormMessageItCannotAct_On_IsSwallowed(string json)
    {
        var rig = new Rig();

        Assert.True(await rig.SendAsync(json));
        Assert.Empty(rig.Sent);
        Assert.Empty(rig.Edits);
    }

    [Fact]
    public async Task Handle_AnEdit_ReachesThePluginTyped_ThenRefreshedFields_ThenTheResult()
    {
        var rig = new Rig();
        await rig.Page.PublishAsync(rig.Services);
        rig.Sent.Clear();

        Assert.True(await rig.EditAsync("mode", "\"b\"", page: "window-1", seq: 7));

        Assert.Equal([new SettingsEdit("mode", "b")], rig.Edits);
        Assert.Equal(2, rig.Sent.Count);
        Assert.Contains(SettingsPage.FieldsMessageType, rig.Sent[0]);
        var result = rig.LastSent();
        Assert.Equal(SettingsPage.ResultMessageType, result.GetProperty("type").GetString());
        Assert.Equal("window-1", result.GetProperty("page").GetString());
        Assert.Equal(7, result.GetProperty("seq").GetInt64());
        Assert.Equal("mode", result.GetProperty("field").GetString());
        Assert.Null(ErrorOf(result));
        // The result is one-shot: a page that opens later gets the fields only.
        Assert.Single(rig.Services.PageState.Snapshot());
    }

    [Theory]
    [InlineData("on", "false", false)]
    [InlineData("size", "20", 20)]
    [InlineData("ratio", "0.3", 0.3)]
    [InlineData("free", "-4.25", -4.25)]
    [InlineData("name", "\"y\"", "y")]
    public async Task Handle_HandsThePluginTheValueTypeEachKindPromises(string field, string json, object expected)
    {
        var rig = new Rig();
        await rig.Page.PublishAsync(rig.Services);

        await rig.EditAsync(field, json);

        var edit = Assert.Single(rig.Edits);
        Assert.Equal(expected.GetType(), edit.Value.GetType());
        Assert.Equal(expected, edit.Value);
    }

    [Theory]
    [InlineData("mode", "\"c\"", "Choose one of the listed options.")]
    [InlineData("mode", "1", "Choose one of the listed options.")]
    [InlineData("on", "\"true\"", "This value does not fit the setting.")]
    [InlineData("size", "20.5", "Enter a whole number.")]
    [InlineData("size", "40", "Enter a value from 8 to 32.")]
    [InlineData("ratio", "\"0.3\"", "Enter a number.")]
    [InlineData("ratio", "-0.1", "Enter a value from 0 to 1.")]
    [InlineData("name", "null", "This value does not fit the setting.")]
    [InlineData("help", "\"x\"", "This setting no longer exists.")]
    [InlineData("more", "\"x\"", "This setting no longer exists.")]
    [InlineData("gone", "\"x\"", "This setting no longer exists.")]
    public async Task Handle_AnEditThatDoesNotFitTheField_IsAnsweredWithoutCallingThePlugin(
        string field, string json, string error)
    {
        var rig = new Rig();
        await rig.Page.PublishAsync(rig.Services);
        rig.Sent.Clear();

        await rig.EditAsync(field, json);

        Assert.Empty(rig.Edits);
        Assert.Single(rig.Sent);
        Assert.Equal(error, ErrorOf(rig.LastSent()));
    }

    [Fact]
    public async Task Handle_AnEditWithNoValue_IsAnsweredWithoutCallingThePlugin()
    {
        var rig = new Rig();

        await rig.SendAsync($$"""{"type":"{{Edit}}","page":"p","seq":1,"field":"name"}""");

        Assert.Empty(rig.Edits);
        Assert.Equal("This value does not fit the setting.", ErrorOf(rig.LastSent()));
    }

    [Fact]
    public async Task Handle_AFailedEdit_SendsItsMessage_AndNoFields()
    {
        var rig = new Rig { OnEdit = _ => Task.FromResult(SettingsResult.Fail("Too big for this screen.")) };
        await rig.Page.PublishAsync(rig.Services);
        rig.Sent.Clear();

        await rig.EditAsync("size", "30");

        Assert.Single(rig.Sent);
        Assert.Equal("Too big for this screen.", ErrorOf(rig.LastSent()));
    }

    [Fact]
    public async Task Handle_ACallbackThatThrows_IsAFailedEditWithItsMessage()
    {
        var rig = new Rig { OnEdit = _ => throw new InvalidOperationException("Disk full.") };

        Assert.True(await rig.EditAsync("on", "false"));

        Assert.Equal("Disk full.", ErrorOf(rig.LastSent()));
    }

    [Fact]
    public async Task Handle_ARefreshThePageCannotDraw_IsAFailedEdit_AndTheKeptFieldsStay()
    {
        var rig = new Rig();
        await rig.Page.PublishAsync(rig.Services);
        var before = rig.Services.PageState.Snapshot();
        rig.OnEdit = _ => Task.FromResult(SettingsResult.Refresh([new ToggleField("x", "X", true), new ToggleField("x", "Y", true)]));

        await rig.EditAsync("on", "false");

        Assert.Equal("Duplicate field id x.", ErrorOf(rig.LastSent()));
        Assert.Equal(before, rig.Services.PageState.Snapshot());
    }

    [Fact]
    public async Task Handle_ChecksAgainstTheFieldsLastPublished()
    {
        var rig = new Rig();
        await rig.Page.PublishAsync(rig.Services);
        rig.OnEdit = _ => Task.FromResult(SettingsResult.Refresh([new ToggleField("other", "Other", true)]));

        await rig.EditAsync("on", "false");
        await rig.EditAsync("on", "true", seq: 2);

        Assert.Single(rig.Edits);
        Assert.Equal("This setting no longer exists.", ErrorOf(rig.LastSent()));
    }

    [Fact]
    public async Task Handle_BeforeAnyPublish_ChecksAgainstTheCurrentFields()
    {
        var rig = new Rig();

        await rig.EditAsync("size", "10");

        Assert.Equal([new SettingsEdit("size", 10)], rig.Edits);
    }

    [Fact]
    public async Task Handle_ACallbackThatPublishes_DoesNotDeadlock()
    {
        var rig = new Rig();
        rig.OnEdit = async _ =>
        {
            await rig.Page.PublishAsync(rig.Services);
            return SettingsResult.Refresh(rig.Fields);
        };

        // A deadlock would hang here; the timeout turns it into a TimeoutException instead.
        Assert.True(await rig.EditAsync("on", "false").WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Null(ErrorOf(rig.LastSent()));
    }

    [Fact]
    public async Task Handle_APublishDuringTheCallback_IsNotReplacedByTheOlderRefresh()
    {
        var rig = new Rig();
        await rig.Page.PublishAsync(rig.Services);
        rig.OnEdit = async _ =>
        {
            var older = rig.Fields;                          // the callback builds its answer...
            rig.Fields = [new ToggleField("on", "On", false)];
            await rig.Page.PublishAsync(rig.Services);       // ...while a tick publishes newer values
            return SettingsResult.Refresh(older);
        };

        await rig.EditAsync("on", "false");

        Assert.Null(ErrorOf(rig.LastSent()));
        var kept = Assert.Single(rig.Services.PageState.Snapshot());
        Assert.Single(JsonDocument.Parse(kept).RootElement.GetProperty("fields").EnumerateArray());
    }

    [Fact]
    public async Task Handle_ARefreshThatCannotBeSerialised_IsAFailedEdit_NotAnEscapedException()
    {
        var rig = new Rig { OnEdit = _ => Task.FromResult(SettingsResult.Refresh([new SelectField("m", "M", "a", null!)])) };

        Assert.True(await rig.EditAsync("on", "false"));

        Assert.Equal("Field m: Options is null or holds a null.", ErrorOf(rig.LastSent()));
    }

    [Fact]
    public async Task Handle_FieldsThatThrowWhenRead_AreAnswered_NotAnEscapedException()
    {
        var services = new PluginServices([], new RecordingOutput(), verbose: true, dumpFrame: null);
        var sent = new List<string>();
        services.PostToPageHandler = (json, _) => { sent.Add(json); return Task.CompletedTask; };
        var page = new SettingsPage(() => throw new InvalidOperationException("Config not loaded."),
            _ => Task.FromResult(SettingsResult.Fail("unused")));

        Assert.True(await page.HandleAsync("""{"type":"ocrx.settings.edit","page":"p","seq":1,"field":"x","value":1}""", services));

        Assert.Contains("Config not loaded.", Assert.Single(sent));
    }

    [Fact]
    public async Task Handle_APageIdTooLongToEcho_IsDropped_NotTruncated()
    {
        var rig = new Rig();

        await rig.EditAsync("on", "false", page: new string('p', 65));

        Assert.Equal(JsonValueKind.Null, rig.LastSent().GetProperty("page").ValueKind);
    }

    [Fact]
    public void Constructor_RefusesNullDelegates()
    {
        Assert.Throws<ArgumentNullException>(() => new SettingsPage(null!, _ => Task.FromResult(SettingsResult.Fail("x"))));
        Assert.Throws<ArgumentNullException>(() => new SettingsPage(() => [], null!));
    }
}
