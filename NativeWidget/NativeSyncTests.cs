using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using System.Windows.Forms;

internal static class NativeSyncTests
{
    static int checks;
    internal static void Run()
    {
        checks = 0;
        using (var handler = WidgetForm.CreateFirebaseHttpHandler())
            Check(handler.AutomaticDecompression.HasFlag(DecompressionMethods.GZip), "large Firebase responses negotiate gzip compression");
        Check(WidgetForm.NextPullSeconds(true) == 6 && WidgetForm.NextPullSeconds(false) == 120, "visible widget checks sooner without increasing hidden polling");
        using (var fixtures = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "record-keys.json"))))
            foreach (var fixture in fixtures.RootElement.EnumerateArray())
            {
                var recordData = (Dictionary<string, object?>)WidgetForm.JsonElementToObject(fixture.GetProperty("record"))!;
                Check(WidgetForm.RecordConflictKey(fixture.GetProperty("date").GetString()!, PuppyRecord.FromUntyped(recordData)) == fixture.GetProperty("key").GetString(), "shared web/Windows record key");
            }
        for (var reverse = 0; reverse < 2; reverse++)
        {
            var a = new AppState(); var b = new AppState();
            var early = new PuppyRecord {Id="tie",Type="food",Time="10:00",Amount="20g",UpdatedAt="2026-09-09T10:00:00Z"};
            var later = new PuppyRecord {Id="tie",Type="food",Time="11:00",Amount="10g",UpdatedAt="2026-09-09T10:00:00.0000001Z"};
            a.Records["2026-09-09"] = new List<PuppyRecord> {reverse == 0 ? early : later};
            b.Records["2026-09-09"] = new List<PuppyRecord> {reverse == 0 ? later : early};
            WidgetForm.MergeInto(a,b);
            Check(a.Records["2026-09-09"].Single().Time=="11:00", "equal-millisecond tie converges in either direction");
        }
        TestTokenRefresh();
        TestGoogleSessions();
        var behind = new AppState();
        var ahead = behind.Snapshot();
        ahead.Records["2026-11-12"] = new List<PuppyRecord> { new() { Id="offline-log", Type="pee", Time="09:30" } };
        Check(WidgetForm.CompareMerged(ahead, ahead.Snapshot(), behind) == (false, true), "an unchanged local book still repairs a missing cloud log");
        Check(WidgetForm.CompareMerged(ahead, ahead.Snapshot(), ahead.Snapshot()) == (false, false), "an already confirmed book needs no rewrite");
        var local = new AppState();
        local.Sync.LastSync = "2026-09-09T10:00:00Z";
        var remote = new AppState();
        local.Records["2026-09-09"] = new List<PuppyRecord> { new() { Id = "local" }, new() { Id = "same", Amount = "old", UpdatedAt = "2026-09-09T10:00:00Z" } };
        remote.Records["2026-09-09"] = new List<PuppyRecord> { new() { Id = "remote" }, new() { Id = "same", Amount = "new", UpdatedAt = "2026-09-09T11:00:00Z" } };
        local.ActiveSessions["sleep"] = new ActiveSession { Id = "timer", Type = "sleep", Start = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        remote.StoppedSessionIds.Add("timer");
        local.Bookmarks["2026-09-09"] = JsonDocument.Parse("{\"bookmarked\":true,\"note\":\"old\",\"updatedAt\":\"2026-09-09T10:00:00Z\"}").RootElement.Clone();
        remote.Bookmarks["2026-09-09"] = new Dictionary<string, object?> { ["bookmarked"] = true, ["note"] = "new", ["updatedAt"] = "2026-09-09T11:00:00Z" };
        WidgetForm.MergeInto(local, remote);
        Check(local.Records["2026-09-09"].Count == 3, "union of records");
        Check(local.Records["2026-09-09"].Single(r => r.Id == "same").Amount == "new", "newer record");
        Check(local.ActiveSessions.Count == 0, "stopped timer stays stopped");
        Check(((Dictionary<string, object?>)local.Bookmarks["2026-09-09"]!)["note"]?.ToString() == "new", "bookmark after JSON reload");
        remote.DeletedRecordIds.Add("local");
        WidgetForm.MergeInto(local, remote);
        Check(local.Records["2026-09-09"].Count == 2, "deletion tombstone");
        var roundTrip = AppState.FromUntyped(local.ToUntyped());
        Check(roundTrip.Records["2026-09-09"].Single(r => r.Id == "same").UpdatedAt.EndsWith("11:00:00Z"), "record timestamp round trip");
        Check(WidgetForm.RemoteContainsSnapshot(local, roundTrip), "server receipt accepts a complete snapshot");
        roundTrip.Records["2026-09-09"].Single(r => r.Id == "same").Amount = "";
        Check(!WidgetForm.RemoteContainsSnapshot(local, roundTrip), "server receipt rejects incomplete content");
        roundTrip = AppState.FromUntyped(local.ToUntyped());
        roundTrip.Profile.Name = "Wrong puppy";
        Check(!WidgetForm.RemoteContainsSnapshot(local, roundTrip), "server receipt rejects missing profile changes");
        roundTrip = AppState.FromUntyped(local.ToUntyped());
        roundTrip.Bookmarks = new Dictionary<string, object?>();
        Check(!WidgetForm.RemoteContainsSnapshot(local, roundTrip), "server receipt rejects missing bookmarks");
        var snapshot = local.Snapshot();
        snapshot.Profile.Name = "Snapshot only";
        snapshot.Records["2026-09-09"].Clear();
        snapshot.Bookmarks.Clear();
        Check(local.Profile.Name != "Snapshot only" && local.Records["2026-09-09"].Count == 2 && local.Bookmarks.Count == 1, "sync snapshot does not mutate live state");
        var movedLocal = new AppState();
        var movedRemote = new AppState();
        movedLocal.Sync.LastSync = "previous";
        movedLocal.Records["2026-09-09"] = new List<PuppyRecord> { new() { Id = "moved", UpdatedAt = "2026-09-09T10:00:00Z" } };
        movedRemote.Records["2026-09-10"] = new List<PuppyRecord> { new() { Id = "moved", UpdatedAt = "2026-09-09T11:00:00Z" } };
        WidgetForm.MergeInto(movedLocal, movedRemote);
        Check(!movedLocal.Records.ContainsKey("2026-09-09") && movedLocal.Records["2026-09-10"].Count == 1, "moved record is not duplicated across dates");
        var freshLocal = new AppState();
        var freshRemote = new AppState();
        freshLocal.Profile.Name = "Locally edited";
        freshLocal.Profile.UpdatedAt = "2026-09-09T12:00:00Z";
        freshRemote.Profile.Name = "Remote";
        freshRemote.Profile.UpdatedAt = "2026-09-09T10:00:00Z";
        freshLocal.FoodSettings.Snacks = new List<string> { "Local snack" };
        freshLocal.FoodSettings.SnacksUpdatedAt = "2026-09-09T12:00:00Z";
        WidgetForm.MergeInto(freshLocal, freshRemote);
        Check(freshLocal.Profile.Name == "Locally edited" && freshLocal.FoodSettings.Snacks.Single() == "Local snack", "first sync keeps locally edited settings");
        var remoteData = local.ToUntyped();
        AppState.ValidateRemoteData(remoteData);
        var remoteDay = (List<object?>)((Dictionary<string, object?>)remoteData["records"]!)["2026-09-09"]!;
        var remoteRecord = (Dictionary<string, object?>)remoteDay[0]!;
        remoteRecord["futureField"] = "keep this";
        var unsupported = false;
        try { AppState.ValidateRemoteData(remoteData); } catch (InvalidDataException) { unsupported = true; }
        Check(unsupported, "unsupported remote record data prevents overwrite");
        remoteRecord.Remove("futureField");
        remoteRecord.Remove("id");
        var missingId = false;
        try { AppState.ValidateRemoteData(remoteData); } catch (InvalidDataException) { missingId = true; }
        Check(missingId, "remote record without ID prevents overwrite");
        remoteRecord["id"] = "restored";
        remoteDay.Add("invalid record");
        var malformed = false;
        try { AppState.ValidateRemoteData(remoteData); } catch (InvalidDataException) { malformed = true; }
        Check(malformed, "malformed remote record prevents overwrite");
        local.Sync.PendingPush = true;
        var directory = Path.Combine(Path.GetTempPath(), "puppy-sync-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "fixture.json");
        try
        {
            local.Save(file);
            var restored = AppState.Load(file);
            Check(restored.Sync.PendingPush && restored.Records["2026-09-09"].Count == 2, "pending edits survive reopen");
            File.Copy(file, file + ".bak");
            File.WriteAllText(file, "{invalid");
            var recovered = AppState.Load(file);
            recovered.Save(file);
            Check(AppState.Load(file + ".bak").Records["2026-09-09"].Count == 2, "recovery does not replace good backup with corrupt primary");
        }
        finally { Directory.Delete(directory, true); }
        var food = new PuppyRecord { Id = "meal", Type = "food", FoodKind = "food", Amount = "100g", Note = "70g Food A + 30g Food B - Morning",
            FoodComponents = new List<FoodComponent> { new() { Name = "Food A", Amount = "70g" }, new() { Name = "Food B", Amount = "30g" } } };
        var edited = new PuppyRecord { Type = "food", Note = food.Note };
        RecordEditing.ApplyFoodAmount(food, edited, food.Amount, new[] { "80,5", "25g" });
        Check(edited.Amount == "105.5g", "mixed meal total");
        Check(edited.Note == "80.5g Food A + 25g Food B - Morning", "generated note updated");
        Check(food.FoodComponents[0].Amount == "70g", "original food not mutated");
        var single = new PuppyRecord { Type = "food", Amount = "100g", FoodComponents = new List<FoodComponent> { new() { Name = "Food A", Amount = "100g" } } };
        edited.Note = "Ate slowly";
        RecordEditing.ApplyFoodAmount(single, edited, "90,25", Array.Empty<string>());
        Check(edited.Amount == "90.25g" && edited.FoodComponents[0].Amount == "90.25g", "single food amount updated");
        Check(edited.Note == "Ate slowly", "personal note preserved");
        var snack = new PuppyRecord { Type = "food", FoodKind = "snack", SnackName = "Treat" };
        RecordEditing.ApplyFoodAmount(snack, edited, "", Array.Empty<string>());
        Check(edited.Amount == "", "blank snack amount");
        RecordEditing.ApplyFoodAmount(snack, edited, "1 piece", Array.Empty<string>());
        Check(edited.Amount == "1 piece", "descriptive snack amount");
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Check(WidgetForm.ParseAmount("12.5g", "g") == 12.5m && WidgetForm.ParseAmount("12,5g", "g") == 12.5m, "German decimal amounts");
            var data = local.ToUntyped();
            ((Dictionary<string, object?>)data["profile"]!)["weightKg"] = "6.34";
            ((Dictionary<string, object?>)data["foodSettings"]!)["dailyTargetGrams"] = 223.5;
            var parsed = AppState.FromUntyped(data);
            Check(parsed.Profile.WeightKg == 6.34 && parsed.FoodSettings.DailyTargetGrams == 223.5, "decimal settings survive German locale");
        }
        finally { CultureInfo.CurrentCulture = culture; }
        Check(RecordEditing.IsSaveKey(Keys.Enter), "Enter saves");
        Check(!RecordEditing.IsSaveKey(Keys.Enter | Keys.Shift) && !RecordEditing.IsSaveKey(Keys.Escape), "Shift Enter and Escape do not save");
        var rejected = false;
        try { RecordEditing.Grams("-5g"); } catch (ArgumentException) { rejected = true; }
        Check(rejected, "invalid negative amount rejected");
        Console.WriteLine($"Native regression tests passed ({checks} checks). No real user data or Firebase accessed.");
    }
    static void TestTokenRefresh()
    {
        var now = new DateTime(2026, 11, 5, 9, 0, 0, DateTimeKind.Utc);
        using var handler = new TokenHandler();
        using var http = new HttpClient(handler);
        var session = new FirebaseTokenSession(http, () => now);
        var config = new FirebaseConfig {ApiKey="fixture-only",ProjectId="fixture-project"};
        handler.Replies.Enqueue((200,"{\"idToken\":\"first\",\"refreshToken\":\"refresh-1\",\"expiresIn\":\"3600\",\"localId\":\"fixture-user\"}"));
        Check(session.GetToken(config).GetAwaiter().GetResult()=="first", "initial anonymous token");
        Check(session.UserId == "fixture-user", "membership uses the authenticated Firebase identity");
        Check(session.GetToken(config).GetAwaiter().GetResult()=="first" && handler.Paths.Count==1, "valid token reused");
        now=now.AddHours(1);
        handler.Replies.Enqueue((200,"{\"id_token\":\"second\",\"refresh_token\":\"refresh-2\",\"expires_in\":\"3600\"}"));
        Check(session.GetToken(config).GetAwaiter().GetResult()=="second" && handler.Paths.Last()=="/v1/token", "expired token refreshed instead of new signup");
        Check(handler.Bodies.Last().Contains("grant_type=refresh_token") && handler.Bodies.Last().Contains("refresh_token=refresh-1"), "refresh body uses the current refresh token");
        session.InvalidateAccessToken();
        handler.Replies.Enqueue((429,"{\"error\":{\"message\":\"TOO_MANY_ATTEMPTS_TRY_LATER\"}}"));
        var throttled=false;
        try { session.GetToken(config).GetAwaiter().GetResult(); } catch (InvalidOperationException) {throttled=true;}
        Check(throttled && handler.Paths.Count==3, "temporary refresh failure does not create another account");
        handler.Replies.Enqueue((200,"{\"id_token\":\"third\",\"refresh_token\":\"refresh-3\",\"expires_in\":\"3600\"}"));
        Check(session.GetToken(config).GetAwaiter().GetResult()=="third", "refresh can recover after a transient failure");
        handler.Replies.Enqueue((200,"{\"idToken\":\"other-project\",\"refreshToken\":\"other-refresh\",\"expiresIn\":\"3600\"}"));
        Check(session.GetToken(new FirebaseConfig {ApiKey="other-key",ProjectId="other-project"}).GetAwaiter().GetResult()=="other-project" && handler.Paths.Last()=="/v1/accounts:signUp", "project change cannot reuse the previous project token");
        Check(session.UserId == "", "project change cannot retain membership for the old identity");
        Check(FirebaseConfig.Parse("{\"projectId\":\"fixture\",\"apiKey\":\"test\",\"bookAccess\":\"invitation-v1\"}").BookAccess == "invitation-v1", "copied project enables invitation-scoped access");
    }

    static void TestGoogleSessions()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "pairing-fixture.json")));
        var f = fixture.RootElement; var request = f.GetProperty("request");
        using var pairing = new DesktopSignInCrypto(Convert.FromBase64String(f.GetProperty("privateKey").GetString()!), f.GetProperty("id").GetString()!, request.GetProperty("requesterUid").GetString()!, request.GetProperty("bookCode").GetString()!, request.GetProperty("challengeHash").GetString()!, request.GetProperty("expiresAt").GetDateTime());
        var reply = (Dictionary<string, object?>)WidgetForm.JsonElementToObject(f.GetProperty("reply"))!;
        var responder = f.GetProperty("responder").GetString()!;
        var now = new DateTime(2026, 11, 10, 10, 0, 0, DateTimeKind.Utc);
        var payload = pairing.Decrypt("fixture-project", responder, reply, now);
        Check(payload.IdToken == "not-a-real-token" && payload.GoogleUid == responder, "browser WebCrypto encrypts credentials Windows can decrypt");
        using var freshPairing = new DesktopSignInCrypto(Convert.FromBase64String(f.GetProperty("privateKey").GetString()!), f.GetProperty("id").GetString()!, request.GetProperty("requesterUid").GetString()!, "", request.GetProperty("challengeHash").GetString()!, request.GetProperty("expiresAt").GetDateTime());
        var discovered = freshPairing.Decrypt("fixture-project", responder, (Dictionary<string, object?>)WidgetForm.JsonElementToObject(f.GetProperty("unboundReply"))!, now);
        Check(discovered.BookCode == payload.BookCode, "a fresh Windows install learns the book only from the protected Google approval");
        var rejected = false;
        try { pairing.Decrypt("fixture-project", responder, (Dictionary<string, object?>)WidgetForm.JsonElementToObject(f.GetProperty("wrongProofReply"))!, now); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "another book member cannot inject a login without the private browser-link proof");
        rejected = false;
        try { pairing.Decrypt("fixture-project", "wrong-user", reply, now); } catch (CryptographicException) { rejected = true; }
        Check(rejected, "encrypted sign-in is bound to the authorized Google identity");
        rejected = false;
        try { pairing.Decrypt("other-project", responder, reply, now); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "a sign-in cannot cross Firebase projects");
        rejected = false;
        try { pairing.Decrypt("fixture-project", responder, reply, new DateTime(2100, 1, 1)); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "expired pairing responses cannot establish a login");
        var damaged = new Dictionary<string, object?>(reply);
        var bytes = Convert.FromBase64String((string)damaged["ciphertext"]!); bytes[0] ^= 1; damaged["ciphertext"] = Convert.ToBase64String(bytes);
        rejected = false;
        try { pairing.Decrypt("fixture-project", responder, damaged, now); } catch (CryptographicException) { rejected = true; }
        Check(rejected, "modified encrypted credentials are rejected");

        var directory = Path.Combine(Path.GetTempPath(), "puppy-vault-test-" + Guid.NewGuid().ToString("N"));
        var vault = new FirebaseCredentialVault(directory);
        var saved = new SavedGoogleIdentity {RefreshToken="fixture-only-private-refresh",UserId="fixture-google",Email="fixture@example.test"};
        vault.Save("fixture-project\nfixture-key", saved);
        Check(vault.Load("fixture-project\nfixture-key")?.RefreshToken == saved.RefreshToken, "Windows DPAPI restores the saved Google session");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Directory.GetFiles(directory).Single())).Contains(saved.RefreshToken), "the refresh token is not saved in plaintext");
        Check(vault.Load("other-project\nother-key") == null, "another project cannot read a saved Google session");
        vault.Delete("fixture-project\nfixture-key");
        Check(vault.Load("fixture-project\nfixture-key") == null, "sign-out removes the protected Google credential only");
        Directory.Delete(directory);

        using var handler = new TokenHandler(); using var http = new HttpClient(handler);
        var memory = new MemoryVault();
        var config = new FirebaseConfig {ApiKey="fixture-key",ProjectId="fixture-project"};
        var session = new FirebaseTokenSession(http, () => now, memory);
        session.UseGoogleCredential(config, new FirebaseGoogleCredential {IdToken="google-token",RefreshToken=saved.RefreshToken,UserId=saved.UserId,Email=saved.Email,ExpiresAt=now.AddHours(1)});
        Check(session.GetToken(config).GetAwaiter().GetResult() == "google-token" && handler.Paths.Count == 0, "verified Google login is used without anonymous sign-up");
        var restarted = new FirebaseTokenSession(http, () => now, memory);
        handler.Replies.Enqueue((200,"{\"id_token\":\"restored-google\",\"refresh_token\":\"rotated-google-refresh\",\"expires_in\":\"3600\",\"user_id\":\"fixture-google\"}"));
        Check(restarted.GetToken(config).GetAwaiter().GetResult() == "restored-google" && restarted.IsGoogle && handler.Paths.Last()=="/v1/token", "Windows restart refreshes the same Google account");
        Check(memory.Value?.RefreshToken == "rotated-google-refresh", "rotated Google refresh tokens are persisted through the vault");
        restarted.InvalidateAccessToken();
        handler.Replies.Enqueue((400,"{\"error\":{\"message\":\"INVALID_REFRESH_TOKEN\"}}"));
        rejected = false; try { restarted.GetToken(config).GetAwaiter().GetResult(); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected && handler.Paths.Count==2, "expired Google access never silently becomes an anonymous account");
        restarted.SignOut(config);
        Check(memory.Value == null && !restarted.IsGoogle, "sign-out removes account credentials without clearing puppy data");
    }

    sealed class MemoryVault : IFirebaseCredentialVault
    {
        internal SavedGoogleIdentity? Value;
        public SavedGoogleIdentity? Load(string identity) => Value;
        public void Save(string identity, SavedGoogleIdentity credential) { Value=credential; }
        public void Delete(string identity) { Value=null; }
    }

    sealed class TokenHandler : HttpMessageHandler
    {
        internal readonly Queue<(int Status,string Json)> Replies = new();
        internal readonly List<string> Paths = new();
        internal readonly List<string> Bodies = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            Bodies.Add(request.Content == null ? "" : await request.Content.ReadAsStringAsync());
            var response=Replies.Dequeue();
            return new HttpResponseMessage((HttpStatusCode)response.Status) {Content=new StringContent(response.Json)};
        }
    }
    static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception("Native sync test failed: " + label);
        checks++;
    }
}
