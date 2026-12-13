// ocrx-settings.js — the SDK's settings form for a plugin page, shipped by the Ocrx.Sdk package.
//
// Load it after ocrx-page.js, with its stylesheet:
//   <link rel="stylesheet" href="ocrx-settings.css">
//   <script src="ocrx-page.js"></script>
//   <script src="ocrx-settings.js"></script>
// Every element with a data-ocrx-settings attribute becomes the form once the document has loaded.
// A page that builds its own layout mounts it itself instead:
//
//   var form = ocrxSettings.mount(element);   // returns { element, destroy() }
//
// The plugin side is Ocrx.Sdk.Forms.SettingsPage: it sends the fields the plugin declares and answers
// each edit. The form draws select, toggle, int, float, string, group and help fields; an int or float
// with both min and max is a slider with a readout. One edit is in flight at a time; others wait for
// it. A refused edit puts the field back to its last accepted value and shows the plugin's message.
//
// Messages (the "type" of each starts with "ocrx.settings."; see SettingsPage):
//   plugin -> page  { type: "ocrx.settings.fields", fields: [...] }                kept state
//   page -> plugin  { type: "ocrx.settings.edit", page, seq, field, value }
//   plugin -> page  { type: "ocrx.settings.result", page, seq, field, error }      error null when applied
// "page" is an id this form instance makes up, so two open copies of the page (the OCRX window and a
// pop-out) each recognise their own answers. Labels and text are always set as text, never as HTML.
(function (root) {
  "use strict";

  if (root.ocrxSettings && root.ocrxSettings.__ocrxSettings === true) return;

  var PREFIX = "ocrx.settings.";
  var ANSWER_TIMEOUT_MS = 10000;
  var mounted = [];
  // The last fields the plugin sent, for a form mounted after they arrived (the bridge hands buffered
  // messages only to the first handler, so a remount would otherwise wait forever).
  var lastFields = null;
  var listening = false;

  function dispatch(message) {
    if (!message || typeof message !== "object") return;
    if (message.type === PREFIX + "fields" && Array.isArray(message.fields)) lastFields = message.fields;
    var targets = mounted.slice();
    for (var i = 0; i < targets.length; i++) {
      try { targets[i].receive(message); } catch (error) { report(error); }
    }
  }

  function report(error) {
    if (root.console && typeof root.console.error === "function") root.console.error(error);
  }

  function decimals(step) {
    for (var places = 0; places < 6; places++) {
      var scaled = step * Math.pow(10, places);
      if (Math.abs(scaled - Math.round(scaled)) < 1e-9) return places;
    }
    return 6;
  }

  function roundTo(number, places) {
    var factor = Math.pow(10, places);
    return Math.round(number * factor) / factor;
  }

  function formatNumber(number, places) {
    try {
      return number.toLocaleString(undefined, { minimumFractionDigits: places, maximumFractionDigits: places });
    } catch (ignored) {
      return number.toFixed(places);
    }
  }

  function el(doc, tag, className, text) {
    var node = doc.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined && text !== null) node.textContent = String(text);
    return node;
  }

  function clear(node) {
    while (node.firstChild) node.removeChild(node.firstChild);
  }

  function newPageId() {
    return "p" + Math.random().toString(36).slice(2, 10) + Date.now().toString(36);
  }

  function mount(element) {
    if (!element || typeof element.appendChild !== "function") {
      throw new TypeError("ocrxSettings.mount: expected an element.");
    }
    var bridge = root.ocrx;
    if (!bridge || typeof bridge.onMessage !== "function") {
      throw new Error("ocrxSettings.mount: load ocrx-page.js before ocrx-settings.js.");
    }
    var previous = mounted.slice();
    for (var m = 0; m < previous.length; m++) {
      if (previous[m].element === element) previous[m].destroy();
    }

    var doc = element.ownerDocument || root.document;
    var pageId = newPageId();
    var seq = 0;
    var rows = Object.create(null);   // id -> row: { field, input, error, read(), show(v), normalize(v), good }
    var structure = null;   // the shape of the fields drawn now, without their values
    var inFlight = null;    // { seq, id, value, refreshed, timer }
    var waiting = [];       // ids committed while an edit was in flight
    var destroyed = false;
    var counter = 0;

    var form = el(doc, "div", "ocrx-settings");
    var status = el(doc, "p", "ocrx-settings__status",
      bridge.hosted ? "Waiting for the plugin\u2026" : "The settings appear when OCRX shows this page.");
    form.appendChild(status);
    clear(element);
    element.appendChild(form);

    function domId() {
      counter += 1;
      return "ocrx-settings-" + pageId + "-" + counter;
    }

    function same(a, b) { return a === b; }

    function setError(row, message) {
      row.error.textContent = message || "";
      row.error.hidden = !message;
    }

    function clearErrors() {
      for (var id in rows) setError(rows[id], null);
    }

    // Whether a row holds a value the plugin has not accepted. The field in flight counts only once the
    // user has changed it again: re-sending the value in flight after a refresh would loop forever on a
    // plugin that normalises it, but a second change made while waiting must not be lost.
    function isDirty(id, value) {
      if (value === null || same(value, rows[id].good)) return false;
      return !(inFlight && inFlight.id === id && same(value, inFlight.value));
    }

    function unsent() {
      var out = Object.create(null);
      for (var id in rows) {
        var value = rows[id].read();
        if (isDirty(id, value)) out[id] = value;
      }
      return out;
    }

    function commit(id) {
      if (destroyed) return;
      if (inFlight) {
        if (waiting.indexOf(id) < 0) waiting.push(id);
        return;
      }
      var row = rows[id];
      if (!row) return;
      var value = row.read();
      if (value === null) {
        row.show(row.good);
        setError(row, row.field.kind === "int" ? "Enter a whole number." : "Enter a number.");
        return;
      }
      if (same(value, row.good)) {
        // A number box whose text clamps or rounds to the accepted value still shows what was typed.
        if (row.field.kind === "int" || row.field.kind === "float") row.show(row.good);
        return;
      }

      seq += 1;
      inFlight = { seq: seq, id: id, value: value, refreshed: false, timer: null };
      if (typeof root.setTimeout === "function") {
        var mine = inFlight;
        inFlight.timer = root.setTimeout(function () {
          if (inFlight !== mine) return;
          finish({ error: "No answer from the plugin yet. The change may still apply once it answers." });
        }, ANSWER_TIMEOUT_MS);
      }
      try {
        bridge.post({ type: PREFIX + "edit", page: pageId, seq: seq, field: id, value: value });
      } catch (error) {
        report(error);
        finish({ error: String(error && error.message || error) });
      }
    }

    function finish(result) {
      var flight = inFlight;
      if (!flight) return;
      if (flight.timer !== null && typeof root.clearTimeout === "function") root.clearTimeout(flight.timer);
      inFlight = null;
      var row = rows[flight.id];
      if (row) {
        if (typeof result.error === "string" && result.error.length > 0) {
          row.show(row.good);
          setError(row, result.error);
        } else {
          // Applied: a refresh normally came first and set the accepted value; a plugin page speaking the
          // protocol by hand may answer without one.
          if (!flight.refreshed) row.good = flight.value;
          // As the WinForms form did: every field shows its accepted value again, so no old message stays.
          clearErrors();
        }
      }
      var queued = waiting;
      waiting = [];
      for (var i = 0; i < queued.length; i++) commit(queued[i]);
    }

    // skip: an id not to send, the field the user is still in (its "change" sends it when they leave).
    function commitDirty(skip) {
      var dirty = unsent();
      for (var id in dirty) if (id !== skip) commit(id);
    }

    function addLabel(parent, text, forId) {
      var label = el(doc, "label", "ocrx-settings__label", text);
      if (forId) label.setAttribute("for", forId);
      parent.appendChild(label);
      return label;
    }

    function buildSelect(box, field, id) {
      addLabel(box, field.label, id);
      var select = el(doc, "select", "ocrx-settings__input");
      select.id = id;
      var options = field.options || [];
      for (var i = 0; i < options.length; i++) {
        var option = el(doc, "option", null, options[i].label);
        option.value = String(options[i].value);
        select.appendChild(option);
      }
      box.appendChild(select);
      return {
        input: select,
        read: function () { return select.value; },
        show: function (value) { select.value = value; },
        normalize: function (value) { return String(value); },
        listen: function (fn) { select.addEventListener("change", fn); },
      };
    }

    function buildToggle(box, field, id) {
      var label = el(doc, "label", "ocrx-settings__toggle");
      var check = el(doc, "input", "ocrx-settings__check");
      check.type = "checkbox";
      check.id = id;
      label.appendChild(check);
      label.appendChild(el(doc, "span", null, field.label));
      box.appendChild(label);
      return {
        input: check,
        read: function () { return check.checked === true; },
        show: function (value) { check.checked = value === true; },
        normalize: function (value) { return value === true; },
        listen: function (fn) { check.addEventListener("change", fn); },
      };
    }

    function buildString(box, field, id) {
      addLabel(box, field.label, id);
      var text = el(doc, "input", "ocrx-settings__input");
      text.type = "text";
      text.id = id;
      box.appendChild(text);
      return {
        input: text,
        read: function () { return String(text.value); },
        show: function (value) { text.value = value; },
        normalize: function (value) { return String(value); },
        // "change" fires when the box loses focus or Enter is pressed, not on every keystroke.
        listen: function (fn) { text.addEventListener("change", fn); },
      };
    }

    function buildNumber(box, field, id) {
      var isInt = field.kind === "int";
      var step = typeof field.step === "number" && field.step > 0 ? field.step : (isInt ? 1 : 0.1);
      var places = isInt ? 0 : decimals(step);
      var unit = typeof field.unit === "string" && field.unit.length > 0 ? field.unit : "";
      var low = typeof field.min === "number" ? field.min : null;
      var high = typeof field.max === "number" ? field.max : null;
      function typed(number) { return isInt ? Math.round(number) : roundTo(number, places); }

      if (low !== null && high !== null) {
        // The range counts steps from min, so every position is a value the plugin can name
        // (SettingsPage checks the range is a whole number of steps).
        var positions = Math.round((high - low) / step);
        var valueAt = function (position) { return typed(roundTo(low + position * step, 6)); };
        var readout = function (number) { return formatNumber(number, places) + (unit ? " " + unit : ""); };

        addLabel(box, field.label, id);
        var line = el(doc, "div", "ocrx-settings__slider");
        var range = el(doc, "input", "ocrx-settings__range");
        range.type = "range";
        range.id = id;
        range.min = "0";
        range.max = String(positions);
        range.step = "1";
        var output = el(doc, "output", "ocrx-settings__readout");
        output.setAttribute("for", id);
        line.appendChild(range);
        line.appendChild(output);
        box.appendChild(line);
        var position = function () { return Math.min(positions, Math.max(0, Math.round(Number(range.value)))); };
        var positionOf = function (value) {
          return Math.min(positions, Math.max(0, Math.round((Number(value) - low) / step)));
        };
        return {
          input: range,
          read: function () { return valueAt(position()); },
          show: function (value) {
            var at = positionOf(value);
            range.value = String(at);
            output.textContent = readout(valueAt(at));
          },
          normalize: function (value) { return valueAt(positionOf(value)); },
          // "input" moves the readout while dragging; "change" is the value where the thumb is let go,
          // or each keyboard step.
          listen: function (fn) {
            range.addEventListener("input", function () { output.textContent = readout(valueAt(position())); });
            range.addEventListener("change", fn);
          },
        };
      }

      addLabel(box, unit ? field.label + " (" + unit + ")" : field.label, id);
      var number = el(doc, "input", "ocrx-settings__input ocrx-settings__number");
      number.type = "number";
      number.id = id;
      number.step = String(step);
      if (low !== null) number.min = String(low);
      if (high !== null) number.max = String(high);
      box.appendChild(number);
      var clamp = function (parsed) {
        if (low !== null && parsed < low) parsed = low;
        if (high !== null && parsed > high) parsed = high;
        return typed(parsed);
      };
      return {
        input: number,
        // null for a box that holds no number; the form then reverts it and says so.
        read: function () {
          var text = String(number.value).trim();
          if (text === "") return null;
          var parsed = Number(text);
          if (!isFinite(parsed)) return null;
          return clamp(parsed);
        },
        show: function (value) { number.value = String(value); },
        normalize: function (value) { return clamp(Number(value)); },
        listen: function (fn) { number.addEventListener("change", fn); },
      };
    }

    function addEditable(parent, field) {
      var box = el(doc, "div", "ocrx-settings__field");
      var id = domId();
      var control;
      switch (field.kind) {
        case "select": control = buildSelect(box, field, id); break;
        case "toggle": control = buildToggle(box, field, id); break;
        case "string": control = buildString(box, field, id); break;
        case "int":
        case "float": control = buildNumber(box, field, id); break;
        default: return;   // a kind from a newer SDK: drawn by nothing here
      }
      if (typeof field.description === "string" && field.description.length > 0) {
        box.appendChild(el(doc, "p", "ocrx-settings__description", field.description));
      }
      var error = el(doc, "p", "ocrx-settings__error");
      error.setAttribute("role", "alert");
      error.hidden = true;
      box.appendChild(error);
      parent.appendChild(box);

      control.show(field.value);
      var row = {
        field: field,
        input: control.input,
        error: error,
        read: control.read,
        show: control.show,
        normalize: control.normalize,
        good: null,
      };
      // What the control holds after showing the value: a slider rounds to its steps.
      row.good = control.read();
      rows[field.id] = row;
      control.listen(function () { commit(field.id); });
    }

    function addField(parent, field) {
      if (!field || typeof field !== "object" || typeof field.id !== "string") return;
      if (field.kind === "group") {
        var set = el(doc, "fieldset", "ocrx-settings__group");
        set.appendChild(el(doc, "legend", "ocrx-settings__legend", field.label));
        var children = field.fields || [];
        for (var i = 0; i < children.length; i++) {
          if (children[i] && children[i].kind !== "group") addField(set, children[i]);
        }
        parent.appendChild(set);
      } else if (field.kind === "help") {
        parent.appendChild(el(doc, "p", "ocrx-settings__help", field.text));
      } else {
        addEditable(parent, field);
      }
    }

    function focusedId() {
      var active = doc.activeElement;
      for (var id in rows) if (rows[id].input === active) return id;
      return null;
    }

    // The fields without their values: when it is unchanged, a refresh updates the controls in place, so a
    // slider being dragged, an open drop-down or a caret in a text box are not disturbed.
    function shapeOf(fields) {
      return JSON.stringify(fields, function (key, value) { return key === "value" && this.kind ? undefined : value; });
    }

    function updateInPlace(fields) {
      for (var i = 0; i < fields.length; i++) {
        var field = fields[i];
        if (!field || typeof field !== "object") continue;
        if (field.kind === "group") { updateInPlace(field.fields || []); continue; }
        var row = rows[field.id];
        if (!row) continue;
        var current = row.read();
        var dirty = isDirty(field.id, current);
        row.field = field;
        row.good = row.normalize(field.value);
        if (!dirty && !same(current, row.good)) row.show(row.good);
      }
    }

    function scroller() { return doc.scrollingElement || doc.documentElement || null; }

    // Shows new fields, keeping the edits typed but not yet sent, which are then sent (but for the field
    // the user is in, which goes when they leave it).
    function render(fields) {
      var focused = focusedId();
      var shape = shapeOf(fields);
      if (shape === structure) {
        updateInPlace(fields);
        if (inFlight) inFlight.refreshed = true;
        commitDirty(focused);
        return;
      }

      var keep = unsent();
      var scrollBox = scroller();
      var scrolled = scrollBox ? scrollBox.scrollTop : 0;

      if (inFlight) inFlight.refreshed = true;
      structure = shape;
      rows = Object.create(null);
      clear(form);
      for (var i = 0; i < fields.length; i++) addField(form, fields[i]);

      for (var id in keep) {
        if (!rows[id]) continue;
        // A field whose kind changed keeps the plugin's new value.
        if (typeof keep[id] !== typeof rows[id].good) continue;
        rows[id].show(keep[id]);
      }
      if (focused && rows[focused] && typeof rows[focused].input.focus === "function") {
        rows[focused].input.focus({ preventScroll: true });
      }
      if (scrollBox) scrollBox.scrollTop = scrolled;
      commitDirty(focused);
    }

    function receive(message) {
      if (destroyed || !message || typeof message !== "object") return;
      if (message.type === PREFIX + "fields" && Array.isArray(message.fields)) {
        render(message.fields);
      } else if (message.type === PREFIX + "result" && message.page === pageId
        && inFlight && message.seq === inFlight.seq) {
        finish(message);
      }
    }

    // One bridge handler for every form, registered on first mount and kept: the bridge replays its
    // buffer only to the first handler, so the fields are cached in dispatch for later mounts.
    if (!listening) {
      listening = true;
      bridge.onMessage(dispatch);
    }
    // Leaving the page (a reload, a pop-out closed) fires no "change" on the box being typed in.
    var onLeave = function () { commitDirty(null); };
    if (typeof root.addEventListener === "function") root.addEventListener("pagehide", onLeave);

    var controller = {
      element: element,
      receive: receive,
      destroy: function () {
        if (destroyed) return;
        destroyed = true;
        if (inFlight && inFlight.timer !== null && typeof root.clearTimeout === "function") {
          root.clearTimeout(inFlight.timer);
        }
        if (typeof root.removeEventListener === "function") root.removeEventListener("pagehide", onLeave);
        clear(element);
        var index = mounted.indexOf(controller);
        if (index >= 0) mounted.splice(index, 1);
      },
    };
    mounted.push(controller);
    if (lastFields) render(lastFields);
    return controller;
  }

  function mountAll() {
    var doc = root.document;
    if (!doc || typeof doc.querySelectorAll !== "function") return;
    var targets = doc.querySelectorAll("[data-ocrx-settings]");
    for (var i = 0; i < targets.length; i++) {
      try { mount(targets[i]); } catch (error) { report(error); }
    }
  }

  root.ocrxSettings = { __ocrxSettings: true, mount: mount };

  if (root.document) {
    if (root.document.readyState === "loading" && typeof root.document.addEventListener === "function") {
      root.document.addEventListener("DOMContentLoaded", mountAll);
    } else {
      mountAll();
    }
  }
})(typeof window !== "undefined" ? window : globalThis);
