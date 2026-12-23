using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcRemote.Core;

/// <summary>What the phone is shown about the Night worker. Nothing else from the worker's files is passed on.</summary>
public sealed record NightStatus
{
    [JsonPropertyName("readAt")] public required DateTimeOffset ReadAt { get; init; }
    [JsonPropertyName("beatAt")] public DateTimeOffset? BeatAt { get; init; }
    /// <summary>When its list of jobs was changed last. Only the folder listing says so; the list itself is never opened.</summary>
    [JsonPropertyName("jobsAt")] public DateTimeOffset? JobsAt { get; init; }
    [JsonPropertyName("note")] public string? Note { get; init; }
    [JsonPropertyName("job")] public string? Job { get; init; }
    [JsonPropertyName("model")] public string? Model { get; init; }
    [JsonPropertyName("done")] public int? Done { get; init; }
    [JsonPropertyName("total")] public int? Total { get; init; }
    [JsonPropertyName("gpuTempC")] public double? GpuTempC { get; init; }
    [JsonPropertyName("gpuTempMaxC")] public double? GpuTempMaxC { get; init; }
    [JsonPropertyName("problem")] public string? Problem { get; init; }

    public const int MaxBytes = 16 * 1024;
    public const string NoFile = "No heartbeat file was found.";

    /// <summary>Shares the file fully: the worker may write, replace or delete it at the same moment. See <see cref="HeartbeatWatch"/>.</summary>
    internal static NightStatus ReadHeartbeat(string path, DateTimeOffset now)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[MaxBytes + 1];
            var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return read <= MaxBytes
                ? ParseHeartbeat(buffer.AsMemory(0, read), now)
                : new NightStatus { ReadAt = now, Problem = "The heartbeat file is larger than expected." };
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new NightStatus { ReadAt = now, Problem = NoFile };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new NightStatus { ReadAt = now, Problem = "The heartbeat file could not be read just now." };
        }
    }

    public static NightStatus ParseHeartbeat(ReadOnlyMemory<byte> json, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new NightStatus { ReadAt = now, Problem = "The heartbeat file does not hold what was expected." };
            }
            var current = root.TryGetProperty("current", out var c) && c.ValueKind == JsonValueKind.Object ? c : default;
            return new NightStatus
            {
                ReadAt = now,
                BeatAt = Date(root, "time"),
                Note = Text(root, "note"),
                Job = Text(current, "id"),
                Model = Text(current, "model"),
                Done = Whole(current, "done"),
                Total = Whole(current, "total"),
                GpuTempC = Number(root, "gpu_temp_c"),
                GpuTempMaxC = Number(root, "gpu_temp_max_c"),
            };
        }
        catch (JsonException)
        {
            // The worker may be in the middle of a write. The next read a few seconds later settles it.
            return new NightStatus { ReadAt = now, Problem = "The heartbeat file was being written. Trying again." };
        }
    }

    private static JsonElement? Find(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) ? v : null;

    private static string? Text(JsonElement parent, string name)
    {
        if (Find(parent, name) is not { ValueKind: JsonValueKind.String } v) return null;
        var s = v.GetString()!;
        var clean = new string(s.Where(ch => !char.IsControl(ch)).ToArray());
        return clean.Length <= 200 ? clean : clean[..200];
    }

    private static DateTimeOffset? Date(JsonElement parent, string name) =>
        Find(parent, name) is { ValueKind: JsonValueKind.String } v && v.TryGetDateTimeOffset(out var d) ? d : null;

    private static double? Number(JsonElement parent, string name) =>
        Find(parent, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    private static int? Whole(JsonElement parent, string name) =>
        Find(parent, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var i) ? i : null;
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(NightStatus))]
[JsonSerializable(typeof(TailnetNote))]
public sealed partial class CoreJson : JsonSerializerContext;
