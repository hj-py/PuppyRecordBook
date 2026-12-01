using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed class SavedGoogleIdentity
{
    public string RefreshToken { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Email { get; set; } = "";
}

internal interface IFirebaseCredentialVault
{
    SavedGoogleIdentity? Load(string identity);
    void Save(string identity, SavedGoogleIdentity credential);
    void Delete(string identity);
}

internal sealed class FirebaseCredentialVault : IFirebaseCredentialVault
{
    readonly string directory;
    static readonly byte[] entropy = Encoding.UTF8.GetBytes("PuppyRecordBook.GoogleSession.v1");
    internal FirebaseCredentialVault(string directory) { this.directory = directory; }
    string FilePath(string identity)
    {
        using var hash = SHA256.Create();
        return Path.Combine(directory, "google-session-" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "").ToLowerInvariant() + ".bin");
    }
    public SavedGoogleIdentity? Load(string identity)
    {
        var file = FilePath(identity);
        if (!File.Exists(file)) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file), entropy, DataProtectionScope.CurrentUser);
            var saved = JsonSerializer.Deserialize<SavedGoogleIdentity>(bytes);
            if (saved == null || string.IsNullOrWhiteSpace(saved.RefreshToken) || string.IsNullOrWhiteSpace(saved.UserId)) throw new InvalidDataException();
            return saved;
        }
        catch (Exception error) when (error is CryptographicException || error is IOException || error is JsonException)
        { throw new InvalidOperationException("The saved Google session could not be read. Sign in again; your puppy records have not been changed.", error); }
    }
    public void Save(string identity, SavedGoogleIdentity credential)
    {
        Directory.CreateDirectory(directory);
        var file = FilePath(identity);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(credential), entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(temporary, bytes);
        File.Move(temporary, file, true);
    }
    public void Delete(string identity) { var file = FilePath(identity); if (File.Exists(file)) File.Delete(file); }
}

internal sealed class FirebaseGoogleCredential
{
    internal string BookCode { get; init; } = "";
    internal string IdToken { get; init; } = "";
    internal string RefreshToken { get; init; } = "";
    internal string UserId { get; init; } = "";
    internal string Email { get; init; } = "";
    internal DateTime ExpiresAt { get; init; }
}
