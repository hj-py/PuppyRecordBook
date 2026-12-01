using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed class DesktopCredentialPayload
{
    public string ProjectId { get; set; } = "";
    public string RequestId { get; set; } = "";
    public string RequesterUid { get; set; } = "";
    public string BookCode { get; set; } = "";
    public string GoogleUid { get; set; } = "";
    public string GoogleEmail { get; set; } = "";
    public string IdToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public string Proof { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
}

internal sealed class DesktopSignInCrypto : IDisposable
{
    const string protocol = "puppy-desktop-signin-v1";
    readonly ECDiffieHellman key;
    internal string Id { get; }
    internal string RequesterUid { get; }
    internal string BookCode { get; }
    internal string Secret { get; }
    internal string ChallengeHash { get; }
    internal DateTime ExpiresAt { get; }
    internal string PublicKey => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    internal string VerificationCode => (Convert.ToUInt32(Id[..8], 16) % 1000000).ToString("D6");
    internal DesktopSignInCrypto(string requesterUid, string bookCode)
    {
        key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Id = Guid.NewGuid().ToString("N"); RequesterUid = requesterUid; BookCode = bookCode;
        var secret = new byte[32]; RandomNumberGenerator.Fill(secret);
        Secret = Convert.ToBase64String(secret);
        using var hash = SHA256.Create();
        ChallengeHash = Convert.ToBase64String(hash.ComputeHash(secret));
        ExpiresAt = DateTime.UtcNow.AddMinutes(3);
    }
    internal DesktopSignInCrypto(byte[] privateKey, string id, string requesterUid, string bookCode, string challengeHash, DateTime expiresAt)
    {
        key = ECDiffieHellman.Create(); key.ImportPkcs8PrivateKey(privateKey, out _);
        Id = id; RequesterUid = requesterUid; BookCode = bookCode; ChallengeHash = challengeHash; ExpiresAt = expiresAt; Secret = "";
    }
    internal DesktopCredentialPayload Decrypt(string projectId, string responderUid, Dictionary<string, object?> reply, DateTime now)
    {
        if (now >= ExpiresAt) throw new InvalidOperationException("The Google sign-in request expired. Start again from Windows.");
        string Field(string name) => reply.TryGetValue(name, out var value) && value is string text ? text : throw new InvalidOperationException("Invalid encrypted sign-in response.");
        var encoded = Field("ciphertext");
        if (encoded.Length > 24000) throw new InvalidOperationException("Invalid encrypted sign-in response.");
        var ciphertext = Convert.FromBase64String(encoded);
        var nonce = Convert.FromBase64String(Field("iv"));
        if (nonce.Length != 12 || ciphertext.Length <= 16) throw new InvalidOperationException("Invalid encrypted sign-in response.");
        using var peer = ECDiffieHellman.Create();
        var publicKey = Convert.FromBase64String(Field("publicKey"));
        if (publicKey.Length != 91) throw new InvalidOperationException("Invalid sign-in encryption key.");
        peer.ImportSubjectPublicKeyInfo(publicKey, out _);
        var material = key.DeriveKeyFromHash(peer.PublicKey, HashAlgorithmName.SHA256);
        var aad = Encoding.UTF8.GetBytes(string.Join("\n", protocol, Id, ChallengeHash, RequesterUid, responderUid, BookCode));
        var plain = new byte[ciphertext.Length - 16];
        using var aes = new AesGcm(material);
        aes.Decrypt(nonce, ciphertext.AsSpan(0, plain.Length), ciphertext.AsSpan(plain.Length, 16), plain, aad);
        var payload = JsonSerializer.Deserialize<DesktopCredentialPayload>(plain, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Invalid Google sign-in payload.");
        using var proofHash = SHA256.Create();
        var proof = Convert.FromBase64String(payload.Proof);
        if (proof.Length != 32 || !CryptographicOperations.FixedTimeEquals(proofHash.ComputeHash(proof), Convert.FromBase64String(ChallengeHash)))
            throw new InvalidOperationException("This response did not come from the private Windows sign-in link. The current connection was kept.");
        if (payload.ProjectId != projectId || payload.RequestId != Id || payload.RequesterUid != RequesterUid ||
            (!string.IsNullOrEmpty(BookCode) && payload.BookCode != BookCode) ||
            !System.Text.RegularExpressions.Regex.IsMatch(payload.BookCode, "^[a-zA-Z0-9_-]{20,100}$") ||
            payload.GoogleUid != responderUid || payload.ExpiresAt.ToUniversalTime() > ExpiresAt ||
            payload.ExpiresAt.ToUniversalTime() <= now || string.IsNullOrWhiteSpace(payload.IdToken) || payload.IdToken.Length > 8192 ||
            string.IsNullOrWhiteSpace(payload.RefreshToken) || payload.RefreshToken.Length > 8192 || payload.GoogleEmail.Length > 320)
            throw new InvalidOperationException("Google sign-in did not match this Windows request. The current connection was kept.");
        CryptographicOperations.ZeroMemory(plain);
        CryptographicOperations.ZeroMemory(material);
        return payload;
    }
    public void Dispose() => key.Dispose();
}
