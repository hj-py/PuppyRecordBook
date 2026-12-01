using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class SyncDiagnostics
{
    // This mode only reads supplied snapshots. It never opens the widget or contacts Firebase.
    internal static void Run(string localPath, string cloudPath, string? exportPath = null)
    {
        try
        {
            var local = JsonSerializer.Deserialize<AppState>(File.ReadAllText(localPath), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
                ?? throw new InvalidDataException("Invalid local snapshot");
            using var document = JsonDocument.Parse(File.ReadAllText(cloudPath));
            var payload = WidgetForm.FromFirestoreValue(document.RootElement.GetProperty("fields").GetProperty("bookData"));
            if (payload is not Dictionary<string, object?> envelope) throw new InvalidDataException("Unsupported cloud envelope");
            var data = envelope.GetValueOrDefault("data") as Dictionary<string, object?> ?? envelope;
            AppState.ValidateRemoteData(data);
            var remote = AppState.FromUntyped(payload);
            var merged = local.Snapshot();
            WidgetForm.MergeInto(merged, remote);
            var roundTrip = AppState.FromUntyped(merged.ToUntyped());
            if (exportPath != null)
            {
                var copy = WidgetForm.GetSyncPayload(merged);
                var copyData = (Dictionary<string, object?>)copy["data"]!;
                copyData["sync"] = new Dictionary<string, object?> { ["code"] = "", ["firebaseConfig"] = "", ["lastSync"] = "" };
                using var output = new FileStream(exportPath, FileMode.CreateNew, FileAccess.Write);
                using var writer = new Utf8JsonWriter(output);
                JsonSerializer.Serialize(writer, copy);
            }
            var recordKeys = merged.Records.SelectMany(day => day.Value.Select(record => WidgetForm.Pack(new[] {
                record.Id, WidgetForm.VersionTime(record.UpdatedAt).ToString(System.Globalization.CultureInfo.InvariantCulture), WidgetForm.RecordConflictKey(day.Key, record)
            }))).OrderBy(value => value, StringComparer.Ordinal);
            using var hash = SHA256.Create();
            var digest = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(WidgetForm.Pack(recordKeys)))).Replace("-", "").ToLowerInvariant();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                cloudValidated = true,
                localRecords = local.Records.Values.Sum(records => records.Count),
                cloudRecords = remote.Records.Values.Sum(records => records.Count),
                mergedRecords = merged.Records.Values.Sum(records => records.Count),
                receiptRoundTripMatches = WidgetForm.RemoteContainsSnapshot(merged, roundTrip),
                remoteContainsMerged = WidgetForm.RemoteContainsSnapshot(merged, remote),
                mergedRecordDigest = digest
            }));
        }
        catch (Exception error)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { snapshotCheckFailed = error.GetType().Name, message = error.Message }));
            Environment.ExitCode = 1;
        }
    }
}
