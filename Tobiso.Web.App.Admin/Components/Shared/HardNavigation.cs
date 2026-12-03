using Microsoft.JSInterop;

namespace Tobiso.Web.App.Admin.Components.Shared;

/// <summary>
/// Full page reload (what NavigateTo(url, forceLoad: true) does), minus the log noise.
/// NavigateTo with forceLoad sets location.href inside a fire-and-forget interop call; the
/// page unloads and the circuit drops before that call returns, so Blazor logs
/// "Navigation failed" / "Unhandled exception in circuit" (TaskCanceledException) and we
/// can't catch it. Here the browser navigates on the next tick, after replying, and the
/// awaited call is ours, so the expected disconnect is swallowed.
/// </summary>
public static class HardNavigation
{
    public static async Task ReloadToAsync(this IJSRuntime js, string url)
    {
        try
        {
            await js.InvokeVoidAsync("tobisoHardNavigate", url);
        }
        catch (JSDisconnectedException) { }
        catch (TaskCanceledException) { }
    }
}
