using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal sealed class DesktopGoogleSignIn
{
    readonly HttpClient http;
    readonly Action<string> openBrowser;
    internal DesktopGoogleSignIn(HttpClient http, Action<string>? openBrowser = null) { this.http = http; this.openBrowser = openBrowser ?? (url => Process.Start(new ProcessStartInfo {FileName=url,UseShellExecute=true})); }
    internal async Task<FirebaseGoogleCredential> Run(FirebaseConfig config, string bookCode, Action<string> showCode, CancellationToken cancellation)
    {
        if (!Regex.IsMatch(config.ProjectId, "^[a-z][a-z0-9-]{4,28}[a-z0-9]$") ||
            (!string.IsNullOrEmpty(bookCode) && !Regex.IsMatch(bookCode, "^[a-zA-Z0-9_-]{20,100}$")))
            throw new InvalidOperationException("The saved app connection is invalid. The current connection was kept.");
        var temporarySession = new FirebaseTokenSession(http);
        var token = await temporarySession.GetToken(config);
        var root = $"https://firestore.googleapis.com/v1/projects/{config.ProjectId}/databases/(default)/documents";
        using var pairing = new DesktopSignInCrypto(temporarySession.UserId, bookCode);
        var requestUrl = root + "/desktop_signins/" + pairing.Id;
        var created = false;
        async Task<JsonDocument> Request(string url, string bearer, HttpMethod method, object? body = null, CancellationToken cancel = default)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
            if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request, cancel);
            var text = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Google connection request failed ({(int)response.StatusCode}). The current book and connection were kept.");
            return JsonDocument.Parse(text);
        }
        object StringValue(string text) => new { stringValue = text };
        try
        {
            if (!string.IsNullOrEmpty(bookCode))
            {
                using var membership = await Request(root + "/book_memberships/" + temporarySession.UserId, token, new HttpMethod("PATCH"),
                    new { fields = new { bookCode = new { stringValue = bookCode } } }, cancellation);
            }
            var fields = new Dictionary<string, object?> {
                ["requesterUid"] = StringValue(pairing.RequesterUid), ["bookCode"] = StringValue(bookCode),
                ["publicKey"] = StringValue(pairing.PublicKey), ["challengeHash"] = StringValue(pairing.ChallengeHash),
                ["expiresAt"] = new { timestampValue = pairing.ExpiresAt.ToString("O") }
            };
            using var sent = await Request(requestUrl + "?currentDocument.exists=false", token, new HttpMethod("PATCH"), new { fields }, cancellation);
            created = true;
            showCode(pairing.VerificationCode);
            openBrowser($"https://{config.ProjectId}.web.app/desktop-signin.html#session={pairing.Id}&secret={Uri.EscapeDataString(pairing.Secret)}");
            while (DateTime.UtcNow < pairing.ExpiresAt)
            {
                await Task.Delay(1500, cancellation);
                using var result = await Request(requestUrl, token, HttpMethod.Get, cancel: cancellation);
                var data = result.RootElement.GetProperty("fields");
                if (!data.TryGetProperty("reply", out var replyValue)) continue;
                var reply = WidgetForm.FromFirestoreValue(replyValue) as Dictionary<string, object?> ?? throw new InvalidOperationException("Invalid encrypted response.");
                var responder = data.GetProperty("responderUid").GetProperty("stringValue").GetString() ?? "";
                var payload = pairing.Decrypt(config.ProjectId, responder, reply, DateTime.UtcNow);
                var credential = await VerifyIdentity(config, payload, cancellation);
                using var membershipCheck = await Request(root + "/book_memberships/" + credential.UserId, credential.IdToken, HttpMethod.Get, cancel: cancellation);
                if (membershipCheck.RootElement.GetProperty("fields").GetProperty("bookCode").GetProperty("stringValue").GetString() != credential.BookCode)
                    throw new InvalidOperationException("The Google account belongs to another puppy book. The current connection was kept.");
                using var accessCheck = await Request(root + "/puppy_books/" + credential.BookCode + "?mask.fieldPaths=updatedAt", credential.IdToken, HttpMethod.Get, cancel: cancellation);
                return credential;
            }
            throw new TimeoutException("Google sign-in expired. Start again from Windows. Your current data and connection were kept.");
        }
        finally
        {
            if (created) try { using var ignored = await Request(requestUrl, token, HttpMethod.Delete); } catch { /* Expired encrypted requests grant no access. */ }
        }
    }
    async Task<FirebaseGoogleCredential> VerifyIdentity(FirebaseConfig config, DesktopCredentialPayload payload, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://identitytoolkit.googleapis.com/v1/accounts:lookup?key=" + Uri.EscapeDataString(config.ApiKey));
        request.Content = new StringContent(JsonSerializer.Serialize(new { idToken = payload.IdToken }), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, cancellation);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Firebase could not verify the Google login. The current connection was kept.");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var user = document.RootElement.GetProperty("users")[0];
        if (user.GetProperty("localId").GetString() != payload.GoogleUid || !user.GetProperty("emailVerified").GetBoolean() ||
            !string.Equals(user.GetProperty("email").GetString(), payload.GoogleEmail, StringComparison.OrdinalIgnoreCase) ||
            !user.GetProperty("providerUserInfo").EnumerateArray().Any(item => item.GetProperty("providerId").GetString() == "google.com"))
            throw new InvalidOperationException("The Google login identity did not match. The current connection was kept.");
        var encoded = payload.IdToken.Split('.')[1].Replace('-', '+').Replace('_', '/');
        using var claims = JsonDocument.Parse(Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '=')));
        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(claims.RootElement.GetProperty("exp").GetInt64()).UtcDateTime;
        if (claims.RootElement.GetProperty("aud").GetString() != config.ProjectId || claims.RootElement.GetProperty("sub").GetString() != payload.GoogleUid ||
            claims.RootElement.GetProperty("firebase").GetProperty("sign_in_provider").GetString() != "google.com" || expiresAt <= DateTime.UtcNow)
            throw new InvalidOperationException("The Google token is expired or belongs to another app. The current connection was kept.");
        return new FirebaseGoogleCredential { BookCode = payload.BookCode, IdToken = payload.IdToken, RefreshToken = payload.RefreshToken, UserId = payload.GoogleUid, Email = payload.GoogleEmail, ExpiresAt = expiresAt };
    }
}
