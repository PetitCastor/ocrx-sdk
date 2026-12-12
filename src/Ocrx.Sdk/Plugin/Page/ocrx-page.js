// ocrx-page.js — the bridge between a plugin's page and its plugin, shipped by the Ocrx.Sdk package.
//
// Load it before the page's own scripts:  <script src="ocrx-page.js"></script>
// It defines one global, `ocrx`:
//
//   ocrx.post(value)        Sends any JSON-serialisable value to the plugin, which receives its JSON
//                           text in IOcrxPlugin.OnPageMessage. Throws a RangeError over
//                           ocrx.maxMessageBytes (UTF-8) and a TypeError for a value JSON cannot hold.
//   ocrx.onMessage(fn)      Calls fn(value) for each message the plugin sends (PostToPageAsync /
//                           SendToPageAsync), parsed. Messages that arrive before the first handler is
//                           registered are kept and delivered to it, so registering late loses nothing.
//                           Returns a function that unregisters fn.
//   ocrx.theme              "light" or "dark": the theme of the window showing the page. Also set as
//                           <html data-ocrx-theme="..."> and as the root color-scheme, so CSS can follow
//                           it with [data-ocrx-theme="dark"] or light-dark().
//   ocrx.onTheme(fn)        Calls fn(theme) whenever the theme changes. Returns an unregister function.
//   ocrx.hosted             true when the page is shown by OCRX (inside its window or in a pop-out);
//                           false when it was opened on its own, as in a browser while developing it.
//                           Unhosted, post() is a no-op and no message arrives.
//
// The same page works inside the OCRX window and in a pop-out window: the bridge finds its host
// either as WebView2's chrome.webview or as the parent window of a frame, and the page never needs
// to know which. Everything below this comment is the bridge's business, not the page's.
//
// Envelope (host side, see docs/PROTOCOL.md "Plugin page"). Every message between the bridge and its
// host is an object with a string "ocrx" naming its kind:
//   page -> host  { "ocrx": "ready" }                     once, when the bridge has loaded
//   page -> host  { "ocrx": "message", "json": "<text>" } a value the page posted, as JSON text
//   host -> page  { "ocrx": "message", "json": "<text>" } a message from the plugin, as JSON text
//   host -> page  { "ocrx": "theme", "theme": "dark" }    the window's theme ("light" or "dark")
// The json member is a string so that the host relays it without parsing it.
(function (root) {
  "use strict";

  // Loaded twice (a page that includes it twice, a dev-server hot reload): keep the first bridge.
  // A second one would add a second listener and send "ready" again, replaying the plugin's state.
  if (root.ocrx && root.ocrx.__ocrxBridge === true) return;

  var MAX_MESSAGE_BYTES = 1048576; // Ocrx.Contracts.WireLimits.MaxPageMessageBytes
  var THEME_PARAMETER = "ocrx-theme";

  // UTF-8 length of a JavaScript string, counted the way the plugin side counts it. A lone surrogate
  // becomes U+FFFD (three bytes) on the way through, as it does in an encoder.
  function utf8Length(text) {
    var bytes = 0;
    for (var i = 0; i < text.length; i++) {
      var unit = text.charCodeAt(i);
      if (unit < 0x80) bytes += 1;
      else if (unit < 0x800) bytes += 2;
      else if (unit >= 0xd800 && unit <= 0xdbff && i + 1 < text.length
        && text.charCodeAt(i + 1) >= 0xdc00 && text.charCodeAt(i + 1) <= 0xdfff) {
        bytes += 4;
        i++;
      } else bytes += 3;
    }
    return bytes;
  }

  function report(error) {
    if (root.console && typeof root.console.error === "function") root.console.error(error);
  }

  // Inside a pop-out, or when the host gives each frame WebView2's own channel, chrome.webview is
  // there. Inside a frame of the OCRX window without it, the host is the parent window, and only a
  // message whose source is that parent speaks for the host. Otherwise nobody is listening.
  function findHost() {
    var webview = root.chrome && root.chrome.webview;
    if (webview && typeof webview.postMessage === "function") {
      return {
        hosted: true,
        send: function (envelope) { webview.postMessage(envelope); },
        listen: function (receive) {
          webview.addEventListener("message", function (event) { receive(event.data); });
        },
      };
    }

    // Any frame counts as hosted here, so a page previewed inside some other frame (an IDE preview,
    // a test harness) also reports hosted: its posts go to a parent that ignores them.
    if (root.parent && root.parent !== root) {
      var parent = root.parent;
      return {
        hosted: true,
        // "*": a sandboxed frame has an opaque origin and cannot name its parent's. The parent is the
        // OCRX window, the only thing that can embed a plugin page.
        send: function (envelope) { parent.postMessage(envelope, "*"); },
        listen: function (receive) {
          root.addEventListener("message", function (event) {
            if (event.source === parent) receive(event.data);
          });
        },
      };
    }

    return { hosted: false, send: function () {}, listen: function () {} };
  }

  // The host may name the theme in the page URL (index.html?ocrx-theme=dark) so the first paint is
  // already right; until it does, or when unhosted, the system preference decides.
  function askedTheme() {
    var search = root.location && typeof root.location.search === "string" ? root.location.search : "";
    var pairs = search.replace(/^\?/, "").split("&");
    for (var i = 0; i < pairs.length; i++) {
      var pair = pairs[i].split("=");
      if (pair[0] === THEME_PARAMETER) return pair[1];
    }
    return null;
  }

  function initialTheme() {
    var asked = askedTheme();
    if (asked === "light" || asked === "dark") return asked;
    try {
      if (root.matchMedia && root.matchMedia("(prefers-color-scheme: dark)").matches) return "dark";
    } catch (ignored) {
      // No matchMedia: light.
    }
    return "light";
  }

  var host = findHost();
  var messageHandlers = [];
  var themeHandlers = [];
  var pending = [];
  var flushScheduled = false;
  var theme = initialTheme();

  function applyTheme() {
    var element = root.document && root.document.documentElement;
    if (!element) return;
    element.setAttribute("data-ocrx-theme", theme);
    if (element.style) element.style.colorScheme = theme;
  }

  function schedule(task) {
    if (typeof root.queueMicrotask === "function") root.queueMicrotask(task);
    else Promise.resolve().then(task);
  }

  // Delivered a microtask later rather than inside onMessage or the host's event, so a page that
  // registers first and builds its UI next has finished building before the first message lands, and
  // so every message, early or not, reaches the handlers in the order it arrived.
  function flush() {
    flushScheduled = false;
    while (pending.length > 0 && messageHandlers.length > 0) {
      var value = pending.shift();
      var handlers = messageHandlers.slice();
      for (var i = 0; i < handlers.length; i++) {
        try { handlers[i](value); } catch (error) { report(error); }
      }
    }
  }

  function scheduleFlush() {
    if (flushScheduled || messageHandlers.length === 0 || pending.length === 0) return;
    flushScheduled = true;
    schedule(flush);
  }

  function receive(data) {
    var envelope = data;
    if (typeof envelope === "string") {
      try { envelope = JSON.parse(envelope); } catch (error) { report(error); return; }
    }
    if (!envelope || typeof envelope !== "object") return;

    if (envelope.ocrx === "message" && typeof envelope.json === "string") {
      var value;
      try { value = JSON.parse(envelope.json); } catch (error) { report(error); return; }
      pending.push(value);
      scheduleFlush();
      return;
    }

    if (envelope.ocrx === "theme" && (envelope.theme === "light" || envelope.theme === "dark")) {
      if (envelope.theme === theme) return;
      theme = envelope.theme;
      applyTheme();
      var handlers = themeHandlers.slice();
      for (var i = 0; i < handlers.length; i++) {
        try { handlers[i](theme); } catch (error) { report(error); }
      }
    }
    // Any other kind is a newer host's and is ignored, as an old plugin ignores a new proto arm.
  }

  function remover(list, fn) {
    return function () {
      var index = list.indexOf(fn);
      if (index >= 0) list.splice(index, 1);
    };
  }

  var bridge = {
    __ocrxBridge: true,
    maxMessageBytes: MAX_MESSAGE_BYTES,
    hosted: host.hosted,

    get theme() { return theme; },

    post: function (value) {
      var json = JSON.stringify(value);
      if (typeof json !== "string") throw new TypeError("ocrx.post: the value has no JSON form.");
      if (utf8Length(json) > MAX_MESSAGE_BYTES) {
        throw new RangeError("ocrx.post: a page message is limited to " + MAX_MESSAGE_BYTES + " UTF-8 bytes.");
      }
      host.send({ ocrx: "message", json: json });
    },

    onMessage: function (fn) {
      if (typeof fn !== "function") throw new TypeError("ocrx.onMessage: expected a function.");
      messageHandlers.push(fn);
      scheduleFlush();
      return remover(messageHandlers, fn);
    },

    onTheme: function (fn) {
      if (typeof fn !== "function") throw new TypeError("ocrx.onTheme: expected a function.");
      themeHandlers.push(fn);
      return remover(themeHandlers, fn);
    },
  };

  root.ocrx = bridge;
  applyTheme();
  host.listen(receive);
  // Last, once listening: the host answers "ready" with the theme, and the plugin with its state.
  host.send({ ocrx: "ready" });
})(typeof window !== "undefined" ? window : globalThis);
