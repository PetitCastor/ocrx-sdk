using System.Text.Json;
using Jint;
using Ocrx.Sdk.Forms;
using Xunit;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// The shipped <c>ocrx-settings.js</c>, run with the shipped <c>ocrx-page.js</c> in an in-process
/// JavaScript engine over a small stand-in DOM: what it draws from the fields <see cref="SettingsPage"/>
/// sends, the edits it posts, and how it handles the answers.
/// </summary>
/// <remarks>
/// The stand-in DOM holds only what the form uses (elements, attributes, text, listeners, focus). Events
/// are fired by hand with <c>fire(node, type)</c>, microtasks run on <c>drain()</c> and timers on
/// <c>runTimers()</c>, so each test decides exactly when things happen.
/// </remarks>
public class OcrxSettingsFormTests
{
    private static readonly string Bridge = Resource("ocrx-page.js");
    private static readonly string Form = Resource("ocrx-settings.js");

    private static string Resource(string name)
    {
        using var stream = typeof(OcrxSettingsFormTests).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} is not embedded in the test assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private const string Dom = """
        var posted = [];      // what the page sent its host, parsed
        var tasks = [];
        var timers = [];
        var errors = [];
        var hostListeners = [];

        function Node(tag, doc) {
          this.tagName = tag.toUpperCase();
          this.children = [];
          this.parentNode = null;
          this.attributes = {};
          this.listeners = {};
          this.className = "";
          this.hidden = false;
          this.value = "";
          this.checked = false;
          this.id = "";
          this.ownerDocument = doc;
          this.style = {};
          this.scrollTop = 0;
          this._text = "";
        }
        Object.defineProperty(Node.prototype, "firstChild", { get: function () { return this.children[0] || null; } });
        Object.defineProperty(Node.prototype, "textContent", {
          get: function () {
            if (this.children.length === 0) return this._text;
            return this.children.map(function (c) { return c.textContent; }).join("");
          },
          set: function (v) { this.children = []; this._text = String(v); }
        });
        Node.prototype.appendChild = function (c) {
          if (c.parentNode) c.parentNode.removeChild(c);
          this.children.push(c); c.parentNode = this; return c;
        };
        Node.prototype.removeChild = function (c) {
          var i = this.children.indexOf(c); if (i >= 0) this.children.splice(i, 1); c.parentNode = null; return c;
        };
        Node.prototype.setAttribute = function (k, v) { this.attributes[k] = String(v); };
        Node.prototype.getAttribute = function (k) { return k in this.attributes ? this.attributes[k] : null; };
        Node.prototype.addEventListener = function (t, f) { (this.listeners[t] = this.listeners[t] || []).push(f); };
        Node.prototype.focus = function () { this.ownerDocument.activeElement = this; };

        var document = {
          readyState: "complete",
          activeElement: null,
          listeners: {},
          createElement: function (tag) { return new Node(tag, document); },
          addEventListener: function (t, f) { (this.listeners[t] = this.listeners[t] || []).push(f); },
          querySelectorAll: function (selector) {
            var out = [];
            walk(document.body, function (n) { if ("data-ocrx-settings" in n.attributes) out.push(n); });
            return out;
          }
        };
        document.documentElement = new Node("html", document);
        document.scrollingElement = document.documentElement;
        document.body = new Node("body", document);
        document.documentElement.appendChild(document.body);

        var windowListeners = {};
        var window = {
          document: document,
          console: { error: function (e) { errors.push(String(e)); } },
          queueMicrotask: function (fn) { tasks.push(fn); },
          setTimeout: function (fn, ms) { timers.push({ fn: fn, ms: ms, live: true }); return timers.length; },
          clearTimeout: function (handle) { if (timers[handle - 1]) timers[handle - 1].live = false; },
          location: { search: "" },
          addEventListener: function (t, f) { (windowListeners[t] = windowListeners[t] || []).push(f); },
          removeEventListener: function (t, f) {
            var list = windowListeners[t] || []; var i = list.indexOf(f); if (i >= 0) list.splice(i, 1);
          },
          chrome: { webview: {
            postMessage: function (m) { posted.push(JSON.parse(JSON.stringify(m))); },
            addEventListener: function (t, f) { if (t === "message") hostListeners.push(f); }
          } }
        };
        window.parent = window;

        function walk(node, visit) {
          visit(node);
          for (var i = 0; i < node.children.length; i++) walk(node.children[i], visit);
        }
        function all(pred) { var out = []; walk(document.body, function (n) { if (pred(n)) out.push(n); }); return out; }
        function byId(id) { return all(function (n) { return n.id === id; })[0] || null; }
        function byClass(cls) { return all(function (n) { return (" " + n.className + " ").indexOf(" " + cls + " ") >= 0; }); }
        function fire(node, type) {
          var list = (node.listeners[type] || []).slice();
          for (var i = 0; i < list.length; i++) list[i]({ type: type, target: node });
        }
        function drain() { while (tasks.length) tasks.shift()(); }
        function runTimers() {
          var due = timers.slice();
          for (var i = 0; i < due.length; i++) if (due[i].live) { due[i].live = false; due[i].fn(); }
        }
        function fromPlugin(value) {
          var envelope = { ocrx: "message", json: JSON.stringify(value) };
          for (var i = 0; i < hostListeners.length; i++) hostListeners[i]({ data: envelope });
          drain();
        }
        function edits() {
          return posted.filter(function (e) { return e.ocrx === "message"; })
            .map(function (e) { return JSON.parse(e.json); })
            .filter(function (m) { return m.type === "ocrx.settings.edit"; });
        }
        // The control a label names: by its "for", or the input inside it (toggles).
        function control(text) {
          var labels = all(function (n) { return n.tagName === "LABEL" && n.textContent === text; });
          if (labels.length === 0) return null;
          var label = labels[0];
          if (label.attributes["for"]) return byId(label.attributes["for"]);
          return all(function (n) { return n.tagName === "INPUT" && n.parentNode === label; })[0];
        }
        function boxOf(node) {
          while (node && (" " + node.className + " ").indexOf(" ocrx-settings__field ") < 0) node = node.parentNode;
          return node;
        }
        function errorOf(text) {
          var box = boxOf(control(text));
          var error = box.children.filter(function (c) { return c.className === "ocrx-settings__error"; })[0];
          return error.hidden ? null : error.textContent;
        }
        function readoutOf(text) {
          var box = boxOf(control(text));
          var out = [];
          walk(box, function (n) { if (n.tagName === "OUTPUT") out.push(n); });
          return out[0].textContent;
        }
        function setValue(text, value) { control(text).value = value; }
        function change(text, value) { var c = control(text); c.value = value; fire(c, "change"); }
        function answer(error) {
          var last = edits()[edits().length - 1];
          fromPlugin({ type: "ocrx.settings.result", page: last.page, seq: last.seq, field: last.field, error: error });
        }
        """;

    private static Engine Load(bool withTarget = true, string readyState = "complete")
    {
        var engine = new Engine();
        engine.Execute(Dom);
        engine.Execute($"document.readyState = {JsonSerializer.Serialize(readyState)};");
        if (withTarget)
        {
            engine.Execute("""
                var target = document.createElement("div");
                target.setAttribute("data-ocrx-settings", "");
                document.body.appendChild(target);
                """);
        }

        engine.Execute(Bridge);
        engine.Execute(Form);
        engine.Execute("var ocrx = window.ocrx; var ocrxSettings = window.ocrxSettings;");
        return engine;
    }

    private static readonly FormField[] Sample =
    [
        new SelectField("mode", "Mode", "a", [new SelectOption("a", "Alpha"), new SelectOption("b", "Beta")]),
        new ToggleField("on", "Enabled", true, "Shown under the box"),
        new IntField("size", "Size", 12, Min: 8, Max: 32, Step: 2, Unit: "px"),
        new FloatField("ratio", "Ratio", 0.5, Min: 0, Max: 1, Step: 0.1),
        new IntField("count", "Count", 3, Min: 0, Unit: "items"),
        new GroupField("more", "More", [new StringField("name", "Name", "x"), new HelpField("help", "Some help")]),
    ];

    /// <summary>The plugin side's own fields message, so the form is tested against what it will really get.</summary>
    private static void SendFields(Engine engine, IReadOnlyList<FormField> fields)
        => engine.Execute($"fromPlugin({FormJson.Fields(fields)});");

    private static string Text(Engine engine, string expression) => engine.Evaluate(expression).ToString();

    private static JsonElement[] Edits(Engine engine)
        => JsonDocument.Parse(engine.Evaluate("JSON.stringify(edits())").AsString()).RootElement.EnumerateArray().ToArray();

    [Fact]
    public void TheScript_NeverWritesHtml()
    {
        // Labels, help and messages come from the plugin and are set as text only.
        Assert.DoesNotContain("innerHTML", Form);
        Assert.DoesNotContain("insertAdjacentHTML", Form);
        Assert.DoesNotContain("document.write", Form);
    }

    [Fact]
    public void Loading_MountsEveryMarkedElement_WhichWaitsForTheFields()
    {
        var engine = Load();

        Assert.Equal("Waiting for the plugin\u2026", Text(engine, "byClass('ocrx-settings__status')[0].textContent"));
    }

    [Fact]
    public void Loading_WhileTheDocumentLoads_MountsOnDomContentLoaded()
    {
        var engine = Load(readyState: "loading");
        Assert.Equal("0", Text(engine, "byClass('ocrx-settings').length"));

        engine.Execute("document.listeners['DOMContentLoaded'].forEach(function (f) { f(); });");

        Assert.Equal("1", Text(engine, "byClass('ocrx-settings').length"));
    }

    [Fact]
    public void Fields_DrawEveryKind_WithTheirValues()
    {
        var engine = Load();

        SendFields(engine, Sample);

        Assert.Equal("0", Text(engine, "byClass('ocrx-settings__status').length"));
        Assert.Equal("SELECT", Text(engine, "control('Mode').tagName"));
        Assert.Equal("a", Text(engine, "control('Mode').value"));
        Assert.Equal("AlphaBeta", Text(engine, "control('Mode').textContent"));
        Assert.Equal("true", Text(engine, "control('Enabled').checked"));
        Assert.Equal("Shown under the box", Text(engine, "byClass('ocrx-settings__description')[0].textContent"));
        Assert.Equal("range", Text(engine, "control('Size').type"));
        Assert.Equal("12", Text(engine, "control('Size').max"));          // (32 - 8) / 2 steps
        Assert.Equal("2", Text(engine, "control('Size').value"));         // 12 is step 2 from 8
        Assert.Equal("12 px", Text(engine, "readoutOf('Size')"));
        Assert.Equal("5", Text(engine, "control('Ratio').value"));
        Assert.Equal("number", Text(engine, "control('Count (items)').type"));
        Assert.Equal("3", Text(engine, "control('Count (items)').value"));
        Assert.Equal("More", Text(engine, "byClass('ocrx-settings__legend')[0].textContent"));
        Assert.Equal("x", Text(engine, "control('Name').value"));
        Assert.Equal("Some help", Text(engine, "byClass('ocrx-settings__help')[0].textContent"));
        Assert.Equal("null", Text(engine, "errorOf('Name')"));
    }

    [Fact]
    public void Fields_OfAKindItDoesNotKnow_OrAGroupInAGroup_AreSkipped()
    {
        var engine = Load();

        engine.Execute("""
            fromPlugin({ type: "ocrx.settings.fields", fields: [
              { kind: "colour", id: "c", label: "Colour", value: "#fff" },
              { kind: "group", id: "g", label: "G", fields: [ { kind: "group", id: "h", label: "H", fields: [] } ] },
              { kind: "toggle", id: "t", label: "T", value: false }
            ] });
            """);

        Assert.Equal("null", Text(engine, "control('Colour')"));
        Assert.Equal("1", Text(engine, "byClass('ocrx-settings__group').length"));
        Assert.Equal("false", Text(engine, "control('T').checked"));
    }

    [Fact]
    public void AChange_PostsOneEdit_WithItsPageAndSequence()
    {
        var engine = Load();
        SendFields(engine, Sample);

        engine.Execute("change('Mode', 'b');");

        var edit = Assert.Single(Edits(engine));
        Assert.Equal("mode", edit.GetProperty("field").GetString());
        Assert.Equal("b", edit.GetProperty("value").GetString());
        Assert.Equal(1, edit.GetProperty("seq").GetInt32());
        Assert.False(string.IsNullOrEmpty(edit.GetProperty("page").GetString()));
    }

    [Fact]
    public void AChange_BackToTheAcceptedValue_PostsNothing()
    {
        var engine = Load();
        SendFields(engine, Sample);

        engine.Execute("change('Mode', 'a'); change('Name', 'x');");

        Assert.Empty(Edits(engine));
    }

    [Fact]
    public void ASlider_MovesItsReadoutWhileDragged_AndPostsTheSteppedValueWhenLetGo()
    {
        var engine = Load();
        SendFields(engine, Sample);

        engine.Execute("var size = control('Size'); size.value = '5'; fire(size, 'input');");
        Assert.Equal("18 px", Text(engine, "readoutOf('Size')"));
        Assert.Empty(Edits(engine));

        engine.Execute("fire(size, 'change');");
        Assert.Equal(18, Assert.Single(Edits(engine)).GetProperty("value").GetInt32());
    }

    [Fact]
    public void AFloatSlider_PostsTheStepItself_NotAFloatingPointNeighbour()
    {
        var engine = Load();
        SendFields(engine, Sample);

        engine.Execute("change('Ratio', '3');");

        Assert.Equal("0.3", Assert.Single(Edits(engine)).GetProperty("value").GetRawText());
    }

    [Fact]
    public void ANumberBox_ClampsToItsBound_AndRefusesText()
    {
        var engine = Load();
        SendFields(engine, Sample);

        engine.Execute("change('Count (items)', 'abc');");
        Assert.Empty(Edits(engine));
        Assert.Equal("3", Text(engine, "control('Count (items)').value"));
        Assert.Equal("Enter a whole number.", Text(engine, "errorOf('Count (items)')"));

        engine.Execute("change('Count (items)', '-5');");
        Assert.Equal(0, Assert.Single(Edits(engine)).GetProperty("value").GetInt32());
    }

    [Fact]
    public void AnEditMadeWhileAnotherRuns_WaitsForItsAnswer()
    {
        var engine = Load();
        SendFields(engine, Sample);

        engine.Execute("change('Mode', 'b'); var on = control('Enabled'); on.checked = false; fire(on, 'change');");
        Assert.Single(Edits(engine));

        engine.Execute("answer(null);");

        var edits = Edits(engine);
        Assert.Equal(2, edits.Length);
        Assert.Equal("on", edits[1].GetProperty("field").GetString());
        Assert.False(edits[1].GetProperty("value").GetBoolean());
    }

    [Fact]
    public void ARefusedEdit_PutsTheFieldBack_AndShowsTheMessage_UntilTheNextAcceptedOne()
    {
        var engine = Load();
        SendFields(engine, Sample);

        engine.Execute("change('Name', 'bad'); answer('Not that name.');");

        Assert.Equal("x", Text(engine, "control('Name').value"));
        Assert.Equal("Not that name.", Text(engine, "errorOf('Name')"));

        engine.Execute("change('Mode', 'b'); answer(null);");
        Assert.Equal("null", Text(engine, "errorOf('Name')"));
    }

    [Fact]
    public void AnAnswerForAnotherCopyOfThePage_IsIgnored()
    {
        var engine = Load();
        SendFields(engine, Sample);

        engine.Execute("""
            change('Mode', 'b');
            fromPlugin({ type: "ocrx.settings.result", page: "someone-else", seq: 1, field: "mode", error: "No." });
            var on = control('Enabled'); on.checked = false; fire(on, 'change');
            """);

        Assert.Equal("null", Text(engine, "errorOf('Mode')"));
        Assert.Single(Edits(engine));   // still waiting for its own answer
    }

    [Fact]
    public void ARefresh_KeepsWhatWasTypedButNotSent_AndSendsIt()
    {
        var engine = Load();
        SendFields(engine, Sample);

        engine.Execute("change('Mode', 'b'); setValue('Name', 'typed');");
        SendFields(engine, Sample);
        engine.Execute("answer(null);");

        Assert.Equal("typed", Text(engine, "control('Name').value"));
        var edits = Edits(engine);
        Assert.Equal(2, edits.Length);
        Assert.Equal("typed", edits[1].GetProperty("value").GetString());
    }

    [Fact]
    public void ARefresh_ThatNormalisesTheValueInFlight_IsNotSentBack()
    {
        var engine = Load();
        SendFields(engine, Sample);

        engine.Execute("change('Name', '  y  ');");
        SendFields(engine, [.. Sample[..5], new GroupField("more", "More", [new StringField("name", "Name", "y"), new HelpField("help", "Some help")])]);
        engine.Execute("answer(null);");

        Assert.Equal("y", Text(engine, "control('Name').value"));
        Assert.Single(Edits(engine));
    }

    [Fact]
    public void AChangeMadeWhileItsOwnEditIsInFlight_IsSentAfterTheAnswer()
    {
        var engine = Load();
        SendFields(engine, Sample);

        engine.Execute("change('Name', 'first'); change('Name', 'second');");
        SendFields(engine, [.. Sample[..5], new GroupField("more", "More", [new StringField("name", "Name", "first"), new HelpField("help", "Some help")])]);
        engine.Execute("answer(null);");

        Assert.Equal("second", Text(engine, "control('Name').value"));
        var edits = Edits(engine);
        Assert.Equal(2, edits.Length);
        Assert.Equal("second", edits[1].GetProperty("value").GetString());
    }

    [Fact]
    public void ARefresh_OfTheSameShape_UpdatesTheControlsInPlace()
    {
        var engine = Load();
        SendFields(engine, Sample);
        engine.Execute("var before = control('Ratio');");

        SendFields(engine, [.. Sample[..3], new FloatField("ratio", "Ratio", 0.8, Min: 0, Max: 1, Step: 0.1), .. Sample[4..]]);

        Assert.Equal("true", Text(engine, "control('Ratio') === before"));
        Assert.Equal("8", Text(engine, "control('Ratio').value"));
        Assert.Empty(Edits(engine));
    }

    [Fact]
    public void ARefresh_OfANewShape_RedrawsTheForm()
    {
        var engine = Load();
        SendFields(engine, Sample);

        SendFields(engine, [.. Sample, new ToggleField("extra", "Extra", true)]);

        Assert.Equal("true", Text(engine, "control('Extra').checked"));
    }

    [Fact]
    public void ARefresh_LeavesTheFieldTheUserIsTypingIn_UntilTheyLeaveIt()
    {
        var engine = Load();
        SendFields(engine, Sample);
        engine.Execute("control('Name').focus(); setValue('Name', 'half');");

        SendFields(engine, Sample);

        Assert.Equal("half", Text(engine, "control('Name').value"));
        Assert.Empty(Edits(engine));
    }

    [Fact]
    public void ANumberBox_WhoseTextClampsToTheAcceptedValue_ShowsThatValueAgain()
    {
        var engine = Load();
        SendFields(engine, [new IntField("count", "Count", 0, Min: 0)]);

        engine.Execute("change('Count', '-5');");

        Assert.Equal("0", Text(engine, "control('Count').value"));
        Assert.Empty(Edits(engine));
    }

    [Fact]
    public void AFormMountedAgain_ShowsTheFieldsThatAlreadyArrived()
    {
        var engine = Load();
        SendFields(engine, Sample);

        engine.Execute("ocrxSettings.mount(target);");

        Assert.Equal("1", Text(engine, "byClass('ocrx-settings').length"));
        Assert.Equal("a", Text(engine, "control('Mode').value"));
    }

    [Fact]
    public void ARefresh_KeepsTheFocusedField()
    {
        var engine = Load();
        SendFields(engine, Sample);
        engine.Execute("control('Name').focus();");

        SendFields(engine, Sample);

        Assert.Equal("true", Text(engine, "document.activeElement === control('Name')"));
    }

    [Fact]
    public void NoAnswer_PutsTheFieldBack_AndSaysSo_ThenTheNextEditGoesOut()
    {
        var engine = Load();
        SendFields(engine, Sample);
        engine.Execute("change('Mode', 'b'); change('Name', 'z');");
        Assert.Single(Edits(engine));

        engine.Execute("runTimers();");

        Assert.Equal("a", Text(engine, "control('Mode').value"));
        Assert.Contains("No answer from the plugin", Text(engine, "errorOf('Mode')"));
        Assert.Equal(2, Edits(engine).Length);
    }

    [Fact]
    public void LeavingThePage_SendsWhatWasTyped()
    {
        var engine = Load();
        SendFields(engine, Sample);
        engine.Execute("setValue('Name', 'typed');");

        engine.Execute("windowListeners['pagehide'].forEach(function (f) { f(); });");

        Assert.Equal("typed", Assert.Single(Edits(engine)).GetProperty("value").GetString());
    }

    [Fact]
    public void Mount_ByHand_InAPageOfItsOwn_AndDestroy_StopsListening()
    {
        var engine = Load(withTarget: false);
        engine.Execute("""
            var mine = document.createElement("section");
            document.body.appendChild(mine);
            var form = ocrxSettings.mount(mine);
            """);
        SendFields(engine, Sample);
        Assert.Equal("a", Text(engine, "control('Mode').value"));

        engine.Execute("form.destroy();");
        SendFields(engine, Sample);

        Assert.Equal("0", Text(engine, "mine.children.length"));
    }

    [Fact]
    public void Mount_WithoutTheBridge_Throws()
    {
        var engine = new Engine();
        engine.Execute(Dom);
        engine.Execute("delete window.chrome;");
        engine.Execute(Form);

        var outcome = Text(engine, """
            (function () { try { window.ocrxSettings.mount(document.createElement("div")); return "ok"; }
                           catch (e) { return e.message; } })()
            """);

        Assert.Contains("load ocrx-page.js before ocrx-settings.js", outcome);
    }

    [Fact]
    public async Task AnEditTheFormPosts_ReachesThePlugin_Typed()
    {
        var engine = Load();
        var edits = new List<SettingsEdit>();
        var page = new SettingsPage(() => Sample, edit =>
        {
            edits.Add(edit);
            return Task.FromResult(SettingsResult.Refresh(Sample));
        });
        var services = new PluginServices([], new RecordingOutput(), verbose: true, dumpFrame: null);
        SendFields(engine, Sample);

        engine.Execute("change('Size', '10'); change('Ratio', '7');");
        engine.Execute("answer(null);");
        foreach (var edit in Edits(engine)) await page.HandleAsync(edit.GetRawText(), services);

        Assert.Equal([new SettingsEdit("size", 28), new SettingsEdit("ratio", 0.7)], edits);
    }
}
