using System.Security.Cryptography;
using System.Text.Json;

namespace PcRemote.Gateway;

/// <summary>Finds a model that Ollama has already downloaded, and makes our own copy of it. Ollama's files are only read.</summary>
internal static class OllamaStore
{
    private const string ModelLayer = "application/vnd.ollama.image.model";

    /// <summary>The model file behind a name such as "qwen3.5:4b", or null when it is not there.</summary>
    public static (string File, string Digest)? Find(string store, string name)
    {
        var parts = name.Split(':');
        // The name becomes part of a path, so it may hold nothing that leads elsewhere.
        if (parts.Length != 2 || parts.Any(p => p.Length == 0 || p[0] == '.' || !p.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '-' or '_'))) return null;
        var manifest = Path.Combine(store, "manifests", "registry.ollama.ai", "library", parts[0], parts[1]);
        if (!File.Exists(manifest)) return null;
        using var d = JsonDocument.Parse(File.ReadAllBytes(manifest));
        foreach (var layer in d.RootElement.GetProperty("layers").EnumerateArray())
        {
            if (layer.GetProperty("mediaType").GetString() != ModelLayer) continue;
            var digest = layer.GetProperty("digest").GetString()!;
            if (!digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 71 || !digest.Skip(7).All(char.IsAsciiHexDigitLower)) return null;
            var file = Path.Combine(store, "blobs", digest.Replace(':', '-'));
            return File.Exists(file) ? (file, digest[7..]) : null;
        }
        return null;
    }

    public static int Prepare(string store, string name, string to)
    {
        if (Find(store, name) is not var (file, digest)) { Console.WriteLine($"{name} was not found in Ollama's folder."); return 3; }
        // The same model from the last installation is used again.
        var note = to + ".from";
        if (File.Exists(to) && File.Exists(note) && File.ReadAllText(note) == digest) { Console.WriteLine($"{name}: already there."); return 0; }
        var size = new FileInfo(file).Length;
        var free = new DriveInfo(Path.GetDirectoryName(Path.GetFullPath(to))!).AvailableFreeSpace;
        if (free < size + (5L << 30)) { Console.WriteLine($"Not enough room on the drive: {free >> 30} GB free, {(size >> 30) + 5} GB needed."); return 4; }
        // A damaged original would give a damaged copy.
        using (var s = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            if (Convert.ToHexStringLower(SHA256.HashData(s)) != digest) { Console.WriteLine($"Ollama's file of {name} is damaged."); return 5; }
        try
        {
            if (GgufRepair.Repair(file, to) is { } count) Console.WriteLine($"{name}: copied and adapted, {count} parts.");
            else { File.Copy(file, to + ".part", overwrite: true); File.Move(to + ".part", to, overwrite: true); Console.WriteLine($"{name}: copied."); }
            File.WriteAllText(note, digest);
            return 0;
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { File.Delete(to + ".part"); Console.WriteLine($"{name} cannot be used: {e.Message}"); return 6; }
    }
}
