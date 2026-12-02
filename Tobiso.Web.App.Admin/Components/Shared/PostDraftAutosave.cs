using System.Text.Json;
using Microsoft.JSInterop;

namespace Tobiso.Web.App.Admin.Components.Shared;

/// <summary>Snapshot of the post editor form, kept in the browser's localStorage as a draft.</summary>
public sealed class PostDraft
{
    public string? Title { get; set; }
    public string? FilePath { get; set; }
    public int? CategoryId { get; set; }
    public int? GradeId { get; set; }
    public string? Content { get; set; }
    public bool SortFirst { get; set; }
    public int? SortAfterPostId { get; set; }
    public DateTime SavedAt { get; set; }

    /// <summary>Same form state, ignoring the timestamp.</summary>
    public bool SameAs(PostDraft? other) =>
        other != null
        && (Title ?? "") == (other.Title ?? "")
        && (FilePath ?? "") == (other.FilePath ?? "")
        && CategoryId == other.CategoryId
        && GradeId == other.GradeId
        && (Content ?? "") == (other.Content ?? "")
        && SortFirst == other.SortFirst
        && SortAfterPostId == other.SortAfterPostId;
}

/// <summary>
/// Periodically saves the editor form to localStorage while it differs from what is on the server,
/// so an accidentally closed tab or a dropped circuit doesn't lose work. The draft is removed once the
/// form matches the server again (after a save, or when the edits are undone).
/// </summary>
public sealed class PostDraftAutosave : IAsyncDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    private readonly IJSRuntime _js;
    private readonly string _key;
    private readonly Func<PostDraft> _capture;
    private readonly Func<Func<Task>, Task> _invokeAsync;
    private readonly Action _onStateChanged;
    private readonly CancellationTokenSource _cts = new();
    private PostDraft? _baseline;
    private PostDraft? _lastWritten;
    private bool _started;

    /// <param name="key">localStorage key; see <see cref="KeyForNew"/> and <see cref="KeyForPost"/>.</param>
    /// <param name="capture">Reads the current form state (called on the renderer's sync context).</param>
    /// <param name="invokeAsync">The component's InvokeAsync.</param>
    /// <param name="onStateChanged">Called when <see cref="IsDirty"/> or <see cref="LastSavedAt"/> changes.</param>
    public PostDraftAutosave(IJSRuntime js, string key, Func<PostDraft> capture,
        Func<Func<Task>, Task> invokeAsync, Action onStateChanged)
    {
        _js = js;
        _key = key;
        _capture = capture;
        _invokeAsync = invokeAsync;
        _onStateChanged = onStateChanged;
    }

    public static string KeyForNew => "tobiso-admin-draft:new";
    public static string KeyForPost(int postId) => $"tobiso-admin-draft:post:{postId}";

    /// <summary>While paused nothing is written - used while a stored draft waits for "Obnovit / Zahodit".</summary>
    public bool Paused { get; set; }

    /// <summary>The form differs from the server state (a draft is being kept).</summary>
    public bool IsDirty { get; private set; }

    public DateTime? LastSavedAt { get; private set; }

    /// <summary>Marks the current form as matching the server (after load, grade switch or save).</summary>
    public void ResetBaseline() => _baseline = _capture();

    public async Task<PostDraft?> LoadAsync()
    {
        try
        {
            var json = await _js.InvokeAsync<string?>("tobisoDraft.get", _key);
            return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<PostDraft>(json);
        }
        catch
        {
            return null;
        }
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        _ = RunAsync(_cts.Token);
    }

    /// <summary>Forgets the stored draft and treats the current form as saved.</summary>
    public async Task ClearAsync()
    {
        ResetBaseline();
        await RemoveAsync();
        SetState(dirty: false, savedAt: null);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    await _invokeAsync(TickAsync);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One failed tick (e.g. a stale cached interop-helpers.js without tobisoDraft)
                    // must never stop the loop for good.
                    Console.WriteLine($"Post draft autosave failed: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task TickAsync()
    {
        if (Paused || _baseline == null) return;

        var current = _capture();
        if (current.SameAs(_baseline))
        {
            if (_lastWritten != null) await RemoveAsync();
            SetState(dirty: false, savedAt: null);
            return;
        }

        if (current.SameAs(_lastWritten)) return;

        current.SavedAt = DateTime.Now;
        try
        {
            if (await _js.InvokeAsync<bool>("tobisoDraft.set", _key, JsonSerializer.Serialize(current)))
            {
                _lastWritten = current;
                SetState(dirty: true, savedAt: current.SavedAt);
            }
        }
        catch (JSDisconnectedException) { }
        catch (TaskCanceledException) { }
    }

    private async Task RemoveAsync()
    {
        _lastWritten = null;
        try { await _js.InvokeVoidAsync("tobisoDraft.remove", _key); }
        catch (JSDisconnectedException) { }
        catch (TaskCanceledException) { }
    }

    private void SetState(bool dirty, DateTime? savedAt)
    {
        if (IsDirty == dirty && LastSavedAt == savedAt) return;
        IsDirty = dirty;
        LastSavedAt = savedAt;
        _onStateChanged();
    }

    public ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _cts.Dispose();
        return ValueTask.CompletedTask;
    }
}
