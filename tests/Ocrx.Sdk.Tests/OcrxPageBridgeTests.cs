using System.Text.Json;
using Jint;
using Xunit;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// The shipped <c>ocrx-page.js</c>, run in an in-process JavaScript engine against a stand-in host:
/// the envelope it speaks, the buffering that lets a page register late, the theme, and the size cap
/// it shares with the plugin side.
/// </summary>
/// <remarks>
/// Microtasks go through the stand-in's own <c>queueMicrotask</c> and run on <c>drain()</c>, so
/// every test decides exactly when deferred delivery happens.
/// </remarks>
public class OcrxPageBridgeTests
{
    private static readonly string Bridge = ReadBridge();

    private static string ReadBridge()
    {
        using var stream = typeof(OcrxPageBridgeTests).Assembly.GetManifestResourceStream("ocrx-page.js")
            ?? throw new InvalidOperationException("ocrx-page.js is not embedded in the test assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// A window whose host is WebView2's chrome.webview ("webview"), the parent of a frame
    /// ("frame"), or nobody ("none"), with the bridge loaded into it.
    /// </summary>
    private static Engine Load(string transport = "webview", string search = "")
    {
        var engine = new Engine();
        engine.Execute($$"""
            var posted = [];        // envelopes the page sent its host, as JSON text
            var targets = [];       // the targetOrigin of each frame post
            var listeners = [];     // the bridge's message listeners
            var tasks = [];
            var errors = [];
            var attributes = {};
            var parentWindow = {
              postMessage: function (m, target) { posted.push(JSON.stringify(m)); targets.push(target); }
            };
            var window = {
              console: { error: function (e) { errors.push(String(e)); } },
              queueMicrotask: function (fn) { tasks.push(fn); },
              location: { search: {{JsonSerializer.Serialize(search)}} },
              document: { documentElement: {
                style: {},
                setAttribute: function (k, v) { attributes[k] = v; }
              } },
              addEventListener: function (type, fn) { if (type === "message") listeners.push(fn); }
            };
            window.parent = window;
            if ({{JsonSerializer.Serialize(transport)}} === "webview") {
              window.chrome = { webview: {
                postMessage: function (m) { posted.push(JSON.stringify(m)); },
                addEventListener: function (type, fn) { if (type === "message") listeners.push(fn); }
              } };
            } else if ({{JsonSerializer.Serialize(transport)}} === "frame") {
              window.parent = parentWindow;
            }
            function drain() { while (tasks.length) tasks.shift()(); }
            function hostSends(data, source) {
              var event = { data: data, source: source === undefined ? parentWindow : source };
              for (var i = 0; i < listeners.length; i++) listeners[i](event);
            }
            function fromPlugin(value) { hostSends({ ocrx: "message", json: JSON.stringify(value) }); }
            var received = [];
            """);
        engine.Execute(Bridge);
        // In a browser the window is the global object; here it is a stand-in, so name the bridge.
        engine.Execute("var ocrx = window.ocrx;");
        return engine;
    }

    private static string[] Posted(Engine engine)
        => JsonSerializer.Deserialize<string[]>(engine.Evaluate("JSON.stringify(posted)").AsString())!;

    private static string Text(Engine engine, string expression) => engine.Evaluate(expression).AsString();

    /// <summary>The name of what <paramref name="statement"/> throws, or "ok".</summary>
    private static string Outcome(Engine engine, string statement)
        => Text(engine, $"(function () {{ try {{ {statement}; return 'ok'; }} catch (e) {{ return e.name; }} }})()");

    [Fact]
    public void Loading_TellsTheHostItIsReady_Once()
    {
        var engine = Load();

        Assert.Equal(["""{"ocrx":"ready"}"""], Posted(engine));
        Assert.True(engine.Evaluate("ocrx.hosted").AsBoolean());
    }

    [Fact]
    public void LoadingTwice_KeepsTheFirstBridge_AndSaysReadyOnce()
    {
        var engine = Load();
        engine.Execute("var first = window.ocrx;");

        engine.Execute(Bridge);

        Assert.True(engine.Evaluate("window.ocrx === first").AsBoolean());
        Assert.Single(Posted(engine));
    }

    [Fact]
    public void Post_SendsTheValueAsJsonText_ThatThePluginSideAccepts()
    {
        var engine = Load();

        engine.Execute("""ocrx.post({ type: "pick", date: "2026-12-12", label: "été 😀" });""");

        using var envelope = JsonDocument.Parse(Posted(engine)[^1]);
        Assert.Equal("message", envelope.RootElement.GetProperty("ocrx").GetString());
        var json = envelope.RootElement.GetProperty("json").GetString()!;
        Assert.Equal("pick", PageMessageStore.Validate(json));
        using var value = JsonDocument.Parse(json);
        Assert.Equal("été 😀", value.RootElement.GetProperty("label").GetString());
    }

    [Fact]
    public void Post_ThrowsForAValueWithNoJsonForm()
    {
        var engine = Load();

        Assert.Equal("TypeError", Outcome(engine, "ocrx.post(undefined)"));
        Assert.Single(Posted(engine));   // only the ready
    }

    [Fact]
    public void Post_AtTheCapIsSent_OneByteOverThrows_CountingUtf8()
    {
        var engine = Load();
        // JSON text of "é" x k is 2 + 2k UTF-8 bytes: k = 524287 is exactly the cap.
        var atCap = (PluginPage.MaxMessageBytes - 2) / 2;

        Assert.Equal("ok", Outcome(engine, $"ocrx.post('é'.repeat({atCap}))"));
        Assert.Equal("RangeError", Outcome(engine, $"ocrx.post('é'.repeat({atCap + 1}))"));
        Assert.Equal("RangeError", Outcome(engine, $"ocrx.post('😀'.repeat({PluginPage.MaxMessageBytes / 4}))"));
        Assert.Equal(2, Posted(engine).Length);
    }

    [Fact]
    public void Messages_ThatArriveBeforeAHandler_AreKept_AndDeliveredInOrderOnceOneRegisters()
    {
        var engine = Load();

        engine.Execute("""fromPlugin({ type: "data", v: 1 }); fromPlugin({ type: "settings" }); drain();""");
        Assert.Equal(0, engine.Evaluate("received.length").AsNumber());

        engine.Execute("""
            ocrx.onMessage(function (m) { received.push(m); });
            fromPlugin({ type: "data", v: 2 });
            """);
        Assert.Equal(0, engine.Evaluate("received.length").AsNumber());   // not inside the call

        engine.Execute("drain();");
        Assert.Equal("""[{"type":"data","v":1},{"type":"settings"},{"type":"data","v":2}]""",
            Text(engine, "JSON.stringify(received)"));
    }

    [Fact]
    public void AThrowingHandler_IsReported_AndTheOthersStillReceive()
    {
        var engine = Load();

        engine.Execute("""
            ocrx.onMessage(function () { throw new Error("boom"); });
            ocrx.onMessage(function (m) { received.push(m); });
            fromPlugin(1); drain();
            """);

        Assert.Equal("[1]", Text(engine, "JSON.stringify(received)"));
        Assert.Contains("boom", Text(engine, "errors.join()"));
    }

    [Fact]
    public void Unregistering_StopsDelivery()
    {
        var engine = Load();

        engine.Execute("""
            var off = ocrx.onMessage(function (m) { received.push(m); });
            fromPlugin(1); drain();
            off();
            fromPlugin(2); drain();
            """);

        Assert.Equal("[1]", Text(engine, "JSON.stringify(received)"));
    }

    [Fact]
    public void AnEnvelopeSentAsText_IsReadToo_AndBrokenOrUnknownOnesAreIgnored()
    {
        var engine = Load();

        engine.Execute("""
            ocrx.onMessage(function (m) { received.push(m); });
            hostSends(JSON.stringify({ ocrx: "message", json: "[1,2]" }));
            hostSends({ ocrx: "message", json: "{" });
            hostSends({ ocrx: "message", json: 5 });
            hostSends({ ocrx: "from-the-future", json: "3" });
            hostSends("not json");
            hostSends(null);
            drain();
            """);

        Assert.Equal("[[1,2]]", Text(engine, "JSON.stringify(received)"));
        Assert.Equal(2, engine.Evaluate("errors.length").AsNumber());   // the two parse failures
    }

    [Fact]
    public void Theme_DefaultsToLight_AndIsAppliedToTheDocument()
    {
        var engine = Load();

        Assert.Equal("light", Text(engine, "ocrx.theme"));
        Assert.Equal("light", Text(engine, "attributes['data-ocrx-theme']"));
        Assert.Equal("light", Text(engine, "window.document.documentElement.style.colorScheme"));
    }

    [Fact]
    public void Theme_NamedInThePageUrl_IsTheFirstTheme()
    {
        var engine = Load(search: "?lang=fr&ocrx-theme=dark");

        Assert.Equal("dark", Text(engine, "ocrx.theme"));
        Assert.Equal("dark", Text(engine, "attributes['data-ocrx-theme']"));
    }

    [Fact]
    public void Theme_FromTheHost_UpdatesTheDocument_AndNotifiesOnlyOnAChange()
    {
        var engine = Load();

        engine.Execute("""
            var themes = [];
            ocrx.onTheme(function (t) { themes.push(t); });
            hostSends({ ocrx: "theme", theme: "dark" });
            hostSends({ ocrx: "theme", theme: "dark" });
            hostSends({ ocrx: "theme", theme: "purple" });
            hostSends({ ocrx: "theme", theme: "light" });
            """);

        Assert.Equal("""["dark","light"]""", Text(engine, "JSON.stringify(themes)"));
        Assert.Equal("light", Text(engine, "ocrx.theme"));
    }

    [Fact]
    public void InAFrame_TheHostIsTheParent_AndOnlyTheParentIsHeard()
    {
        var engine = Load(transport: "frame");

        engine.Execute("""
            ocrx.onMessage(function (m) { received.push(m); });
            ocrx.post({ type: "hello" });
            hostSends({ ocrx: "message", json: "1" }, { someOtherWindow: true });
            hostSends({ ocrx: "message", json: "2" });
            drain();
            """);

        Assert.Equal(["""{"ocrx":"ready"}""", """{"ocrx":"message","json":"{\"type\":\"hello\"}"}"""], Posted(engine));
        Assert.Equal("""["*","*"]""", Text(engine, "JSON.stringify(targets)"));
        Assert.Equal("[2]", Text(engine, "JSON.stringify(received)"));
    }

    [Fact]
    public void OpenedOnItsOwn_TheBridgeIsUnhosted_AndPostIsANoOp()
    {
        var engine = Load(transport: "none");

        Assert.False(engine.Evaluate("ocrx.hosted").AsBoolean());
        Assert.Equal("ok", Outcome(engine, "ocrx.post({ type: 'x' })"));
        Assert.Empty(Posted(engine));
    }
}
