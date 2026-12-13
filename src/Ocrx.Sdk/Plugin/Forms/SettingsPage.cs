namespace Ocrx.Sdk.Forms;

/// <summary>
/// The plugin side of the SDK's HTML settings form (<c>ocrx-settings.js</c> and <c>ocrx-settings.css</c>,
/// shipped in <c>view/</c> beside <c>ocrx-page.js</c>). It sends the fields the plugin declares to the
/// plugin's page and hands each edit the user commits there to the plugin, which validates, applies and
/// persists it and answers with <see cref="SettingsResult.Refresh"/> (the fields to show now) or
/// <see cref="SettingsResult.Fail"/> (the field reverts and shows the message).
/// </summary>
/// <remarks>
/// <para>
/// Two calls wire it in: <see cref="PublishAsync"/> from <see cref="IOcrxPlugin.OnConnectedAsync"/> (and
/// whenever the values change outside the form), and <see cref="HandleAsync"/> first thing in
/// <see cref="IOcrxPlugin.OnPageMessage"/>. The fields travel as kept page state
/// (<see cref="IPluginServices.PostToPageAsync(string, CancellationToken)"/>), so a page that opens later,
/// or a second one in a pop-out, shows the current values.
/// </para>
/// <para>
/// Every message the form and this class exchange has a top-level <c>"type"</c> starting with
/// <see cref="MessageTypePrefix"/>, so a page that adds its own messages next to the form only has to
/// avoid that prefix. The edit callback runs on the host's page-message thread, one edit at a time; it may
/// call <see cref="PublishAsync"/>, though returning <see cref="SettingsResult.Refresh"/> does the same.
/// </para>
/// </remarks>
public sealed class SettingsPage
{
    /// <summary>Starts the <c>"type"</c> of every message the form and <see cref="SettingsPage"/> exchange.</summary>
    public const string MessageTypePrefix = "ocrx.settings.";

    /// <summary>Plugin to page, kept: the fields to draw, with their current values.</summary>
    public const string FieldsMessageType = MessageTypePrefix + "fields";

    /// <summary>Page to plugin: one edit the user committed.</summary>
    public const string EditMessageType = MessageTypePrefix + "edit";

    /// <summary>Plugin to page, one-shot: the answer to one edit, sent after any refreshed fields.</summary>
    public const string ResultMessageType = MessageTypePrefix + "result";

    private const string FallbackError = "The plugin could not apply this setting.";

    private readonly Func<IReadOnlyList<FormField>> _fields;
    private readonly Func<SettingsEdit, Task<SettingsResult>> _onEdit;

    // Held while fields are read and posted, never while the plugin's callback runs, so the callback may
    // publish and two publishes cannot post their fields in the opposite order they read them.
    private readonly SemaphoreSlim _posting = new(1, 1);
    private volatile IReadOnlyList<FormField>? _shown;

    // Counts PublishAsync calls, so an edit can tell whether the plugin published newer values while its
    // callback ran: the Refresh the callback built may then be older than what the page already shows.
    private long _publishes;

    /// <param name="fields">
    /// What to draw, top to bottom; ids must be unique. Read on every <see cref="PublishAsync"/>, so it
    /// must return the plugin's current values. It must not block.
    /// </param>
    /// <param name="onEdit">Applies one committed edit; see <see cref="SettingsResult"/>.</param>
    public SettingsPage(Func<IReadOnlyList<FormField>> fields, Func<SettingsEdit, Task<SettingsResult>> onEdit)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(onEdit);
        _fields = fields;
        _onEdit = onEdit;
    }

    /// <summary>
    /// Reads the fields and sends them to the page as kept state, replacing what an open page shows.
    /// Safe from any thread; with no page open the fields are kept for the next one.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The fields cannot be drawn (duplicate or empty ids, nested groups, null options, a step below
    /// 0.000001, a slider range that is not a whole number of steps, a number that is not finite), or their JSON is
    /// longer than <see cref="PluginPage.MaxMessageBytes"/>.
    /// </exception>
    public async Task PublishAsync(IPluginServices services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        await _posting.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Interlocked.Increment(ref _publishes);
            var fields = _fields();
            FormFields.Validate(fields);
            await PostAsync(services, fields, ct).ConfigureAwait(false);
        }
        finally
        {
            _posting.Release();
        }
    }

    /// <summary>
    /// Handles <paramref name="json"/> if it is one of the form's messages, and says whether it was. Call
    /// it first in <see cref="IOcrxPlugin.OnPageMessage"/> and handle the message yourself when it returns
    /// false.
    /// </summary>
    /// <remarks>
    /// An edit is checked against the fields last published before the callback sees it: the field must
    /// exist, the value must have the field's type, a select value must be one of its options and a number
    /// must be within <c>Min</c> and <c>Max</c>. A failing check is answered on the page without calling
    /// the plugin. A callback that throws, or answers with fields the form cannot draw, is answered as a
    /// <see cref="SettingsResult.Fail"/> with the exception's message. When the plugin called
    /// <see cref="PublishAsync"/> while the callback ran, the fields sent after a
    /// <see cref="SettingsResult.Refresh"/> are read again, so an older list never replaces newer values. Messages with the form's prefix
    /// that this version does not know are swallowed (true), as a newer form's would be.
    /// </remarks>
    public async Task<bool> HandleAsync(string json, IPluginServices services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(services);

        var type = FormJson.ReadType(json);
        if (type is null || !type.StartsWith(MessageTypePrefix, StringComparison.Ordinal)) return false;
        if (type != EditMessageType || FormJson.ReadEdit(json) is not { } edit) return true;

        var error = Check(edit, out var field, out var value);
        if (error is null)
            error = await ApplyAsync(services, new SettingsEdit(field!.Id, value), ct).ConfigureAwait(false);

        await services.SendToPageAsync(FormJson.Result(edit, error), ct).ConfigureAwait(false);
        return true;
    }

    private string? Check(PageEdit edit, out FormField? field, out object value)
    {
        value = "";
        var shown = _shown;
        if (shown is null)
        {
            // Nothing published in this process yet (a page still open across a plugin restart).
            try
            {
                shown = _fields();
                FormFields.Validate(shown);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                field = null;
                return Message(ex);
            }
        }

        field = FormFields.FindEditable(shown, edit.FieldId);
        if (field is null) return "This setting no longer exists.";
        return FormJson.TryReadValue(field, edit.Value, out value, out var error) ? null : error;
    }

    /// <summary>Runs the plugin's callback; null when the edit was applied, else the message to show.</summary>
    private async Task<string?> ApplyAsync(IPluginServices services, SettingsEdit edit, CancellationToken ct)
    {
        var publishesBefore = Interlocked.Read(ref _publishes);
        SettingsResult? result;
        try
        {
            result = await _onEdit(edit).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A plugin bug must not leave the page waiting; the user sees what went wrong next to the field.
            return Message(ex);
        }

        if (result is null) return FallbackError;
        if (result.Error is { } message) return message;

        await _posting.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Read under the lock: a publish that ran during the callback may have sent newer values than
            // the callback's Refresh, so the plugin's current fields win over that older list.
            var fields = Interlocked.Read(ref _publishes) == publishesBefore ? result.Fields! : _fields();
            FormFields.Validate(fields);
            await PostAsync(services, fields, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Checked before anything is sent: a form the page cannot draw, or cannot be sent, is a failed edit.
            return Message(ex);
        }
        finally
        {
            _posting.Release();
        }

        return null;
    }

    private static string Message(Exception ex) => string.IsNullOrWhiteSpace(ex.Message) ? FallbackError : ex.Message;

    private async Task PostAsync(IPluginServices services, IReadOnlyList<FormField> fields, CancellationToken ct)
    {
        var json = FormJson.Fields(fields);
        // Set first, so an edit to a field that just appeared is not refused while the post is under way,
        // and put back if the post throws (too large to send), since the page never got these fields.
        var previous = _shown;
        _shown = fields;
        try
        {
            await services.PostToPageAsync(json, ct).ConfigureAwait(false);
        }
        catch
        {
            _shown = previous;
            throw;
        }
    }
}
