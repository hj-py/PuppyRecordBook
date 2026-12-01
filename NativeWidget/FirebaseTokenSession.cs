using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

internal sealed class FirebaseTokenSession
{
    readonly HttpClient http;
    readonly Func<DateTime> now;
    readonly IFirebaseCredentialVault? vault;
    string identity = "";
    string? accessToken;
    string? refreshToken;
    DateTime expiresAt = DateTime.MinValue;
    internal string UserId { get; private set; } = "";
    internal string UserEmail { get; private set; } = "";
    internal bool IsGoogle => !string.IsNullOrEmpty(UserEmail);

    internal FirebaseTokenSession(HttpClient http, Func<DateTime>? clock = null, IFirebaseCredentialVault? vault = null)
    {
        this.http = http;
        now = clock ?? (() => DateTime.UtcNow);
        this.vault = vault;
    }

    internal void InvalidateAccessToken() { accessToken = null; expiresAt = DateTime.MinValue; }

    internal async Task<string> GetToken(FirebaseConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ApiKey) || string.IsNullOrWhiteSpace(config.ProjectId))
            throw new InvalidOperationException("Firebase config must include apiKey and projectId.");
        var nextIdentity = config.ProjectId + "\n" + config.ApiKey;
        if (identity != nextIdentity)
        {
            identity = nextIdentity;
            refreshToken = null;
            UserId = "";
            UserEmail = "";
            InvalidateAccessToken();
            var saved = vault?.Load(identity);
            if (saved != null) { refreshToken = saved.RefreshToken; UserId = saved.UserId; UserEmail = saved.Email; }
        }
        if (accessToken != null && now() < expiresAt.AddMinutes(-5)) return accessToken;
        if (refreshToken != null)
        {
            using var refreshResponse = await http.PostAsync("https://securetoken.googleapis.com/v1/token?key=" + Uri.EscapeDataString(config.ApiKey),
                new FormUrlEncodedContent(new[] { new KeyValuePair<string?, string?>("grant_type", "refresh_token"), new KeyValuePair<string?, string?>("refresh_token", refreshToken) }));
            using var refreshed = JsonDocument.Parse(await refreshResponse.Content.ReadAsStringAsync());
            if (refreshResponse.IsSuccessStatusCode) return Accept(refreshed.RootElement, true);
            var reason = ErrorMessage(refreshed.RootElement);
            if (reason != "INVALID_REFRESH_TOKEN" && reason != "TOKEN_EXPIRED" && reason != "USER_NOT_FOUND")
                throw new InvalidOperationException($"Firebase login refresh failed ({(int)refreshResponse.StatusCode}): {reason}");
            if (IsGoogle) throw new InvalidOperationException("Google sign-in needs to be renewed. Sign in again in Settings; your local records are kept.");
            refreshToken = null;
        }
        using var response = await http.PostAsync("https://identitytoolkit.googleapis.com/v1/accounts:signUp?key=" + Uri.EscapeDataString(config.ApiKey),
            new StringContent("{\"returnSecureToken\":true}", Encoding.UTF8, "application/json"));
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Firebase anonymous sign-in failed ({(int)response.StatusCode}): {ErrorMessage(document.RootElement)}");
        return Accept(document.RootElement, false);
    }

    string Accept(JsonElement data, bool refreshed)
    {
        if (data.TryGetProperty(refreshed ? "user_id" : "localId", out var userId)) UserId = userId.GetString() ?? "";
        accessToken = data.GetProperty(refreshed ? "id_token" : "idToken").GetString();
        refreshToken = data.GetProperty(refreshed ? "refresh_token" : "refreshToken").GetString();
        var expiry = data.GetProperty(refreshed ? "expires_in" : "expiresIn").GetString();
        expiresAt = now().AddSeconds(int.TryParse(expiry, out var seconds) ? Math.Max(60, seconds) : 3600);
        if (IsGoogle) vault?.Save(identity, new SavedGoogleIdentity { RefreshToken = refreshToken ?? "", UserId = UserId, Email = UserEmail });
        return accessToken ?? throw new InvalidOperationException("Firebase returned no login token.");
    }

    internal void UseGoogleCredential(FirebaseConfig config, FirebaseGoogleCredential credential)
    {
        var target = config.ProjectId + "\n" + config.ApiKey;
        vault?.Save(target, new SavedGoogleIdentity { RefreshToken = credential.RefreshToken, UserId = credential.UserId, Email = credential.Email });
        identity = target; accessToken = credential.IdToken; refreshToken = credential.RefreshToken;
        UserId = credential.UserId; UserEmail = credential.Email; expiresAt = credential.ExpiresAt;
    }

    internal void SignOut(FirebaseConfig config)
    {
        var target = config.ProjectId + "\n" + config.ApiKey;
        vault?.Delete(target);
        if (identity == target) { identity = ""; refreshToken = null; UserId = ""; UserEmail = ""; InvalidateAccessToken(); }
    }

    static string ErrorMessage(JsonElement data) => data.TryGetProperty("error", out var error) && error.TryGetProperty("message", out var message)
        ? message.GetString() ?? "Unknown authentication error" : "Unknown authentication error";
}
