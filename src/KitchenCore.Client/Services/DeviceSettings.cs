using Microsoft.JSInterop;

namespace KitchenCore.Client.Services;

/// <summary>
/// Small per-device choices kept in localStorage, like the language and the
/// theme: who last voted from this device, whether the shopping page shows the
/// menu's articles. Nothing here leaves the device.
/// </summary>
public sealed class DeviceSettings(IJSRuntime js)
{
    public const string VoterKey = "kitchencore.voter";

    public const string MenuArticlesKey = "kitchencore.shopping.menuArticles";

    public async Task<string?> GetAsync(string key)
    {
        try
        {
            return await js.InvokeAsync<string?>("localStorage.getItem", key);
        }
        catch (JSException)
        {
            // Private browsing or blocked site data: no stored choice, the default applies.
            return null;
        }
    }

    public async Task SetAsync(string key, string? value)
    {
        try
        {
            if (value is null)
            {
                await js.InvokeVoidAsync("localStorage.removeItem", key);
            }
            else
            {
                await js.InvokeVoidAsync("localStorage.setItem", key, value);
            }
        }
        catch (JSException)
        {
            // Not remembered, but this session still has it.
        }
    }
}
