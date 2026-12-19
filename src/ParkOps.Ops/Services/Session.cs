using Microsoft.JSInterop;

namespace ParkOps.Ops.Services;

/// <summary>
/// Staff sign-in state. Shares sessionStorage keys with the JavaScript staff console, so a
/// supervisor who signed in there is already signed in here (and vice versa).
/// </summary>
public sealed class Session(IJSRuntime js)
{
    private const string TokenKey = "parkops.token";
    private const string MeKey = "parkops.me";

    public string? Token { get; private set; }
    public string? DisplayName { get; private set; }
    public string? Role { get; private set; }
    public bool IsSignedIn => Token is not null;
    // Mirrors StaffRoles.Supervisor in the API. The server enforces the policy; this only picks the view.
    public bool IsSupervisor => string.Equals(Role, "Supervisor", StringComparison.OrdinalIgnoreCase);

    public event Action? Changed;

    public async Task LoadAsync()
    {
        Token = await js.InvokeAsync<string?>("sessionStorage.getItem", TokenKey);
        var me = await js.InvokeAsync<string?>("sessionStorage.getItem", MeKey);
        if (me is not null)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(me);
            Role = doc.RootElement.TryGetProperty("role", out var r) ? r.GetString() : null;
            DisplayName = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
        }
        Changed?.Invoke();
    }

    public async Task SignInAsync(TokenResponse t)
    {
        (Token, Role, DisplayName) = (t.AccessToken, t.Role, t.DisplayName);
        await js.InvokeVoidAsync("sessionStorage.setItem", TokenKey, t.AccessToken);
        await js.InvokeVoidAsync("sessionStorage.setItem", MeKey,
            System.Text.Json.JsonSerializer.Serialize(new { role = t.Role, name = t.DisplayName }));
        Changed?.Invoke();
    }

    public async Task SignOutAsync()
    {
        (Token, Role, DisplayName) = (null, null, null);
        await js.InvokeVoidAsync("sessionStorage.clear");
        Changed?.Invoke();
    }
}
