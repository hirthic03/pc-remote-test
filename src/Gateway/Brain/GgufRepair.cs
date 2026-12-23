using System.Buffers.Binary;
using System.Text;

namespace PcRemote.Gateway;

/// <summary>
/// Makes a copy of a qwen3.5 model file from Ollama that plain llama.cpp can read. The original is only read.
/// The differences are the ones Ollama itself repairs while loading (its llama/compat/llama-ollama-compat.cpp, handle_qwen35):
/// one number stored as a list, one list with three numbers instead of four, one tensor name without its ending, and picture parts we do not use.
/// </summary>
public static class GgufRepair
{
    private sealed record Pair(string Key, uint Kind, byte[] Raw);
    private sealed record Tensor(string Name, ulong[] Shape, uint Kind, ulong Offset);

    /// <summary>Returns null when the file needs no repair, else the number of tensors in the repaired copy.</summary>
    public static int? Repair(string from, string to, IProgress<double>? progress = null, CancellationToken stop = default)
    {
        using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        var (pairs, tensors, dataStart, alignment) = ReadHead(input);
        var family = pairs.FirstOrDefault(p => p.Key == "general.architecture") is { Kind: 8 } a ? Encoding.UTF8.GetString(a.Raw.AsSpan(8)) : "";
        if (family is not ("qwen35" or "qwen35moe")) throw new InvalidDataException($"This repair knows the qwen3.5 family only, not \"{family}\".");

        bool Unused(string name) => name.StartsWith("v.", StringComparison.Ordinal) || name.StartsWith("mm.", StringComparison.Ordinal) || name.StartsWith("mtp.", StringComparison.Ordinal);
        var needed = pairs.Any(p => p.Key == $"{family}.attention.head_count_kv" && p.Kind == 9)
            || pairs.Any(p => p.Key == $"{family}.rope.dimension_sections" && CountOf(p) == 3)
            || tensors.Any(t => Unused(t.Name) || t.Name.EndsWith(".ssm_dt", StringComparison.Ordinal));
        if (!needed) return null;

        var keep = new List<Pair>();
        foreach (var p in pairs)
        {
            if (p.Key.StartsWith($"{family}.vision.", StringComparison.Ordinal) || p.Key == $"{family}.ssm.v_head_reordered" || p.Key == $"{family}.rope.mrope_interleaved"
                || p.Key == $"{family}.image_token_id" || p.Key == $"{family}.vision_start_token_id" || p.Key == $"{family}.vision_end_token_id") continue;
            if (p.Key == $"{family}.attention.head_count_kv" && p.Kind == 9) keep.Add(new Pair(p.Key, 4, U32(Math.Max(Largest(p), 0) is > 0 and var n ? n : 2)));
            else if (p.Key == $"{family}.rope.dimension_sections" && CountOf(p) == 3) keep.Add(new Pair(p.Key, 9, [.. p.Raw[..4], .. U64(4), .. p.Raw[12..], .. new byte[4]]));
            else keep.Add(p);
        }

        var end = (ulong)input.Length - dataStart;
        var ordered = tensors.OrderBy(t => t.Offset).ToList();
        var parts = ordered.Select((t, i) => (Tensor: t, Size: (i + 1 < ordered.Count ? ordered[i + 1].Offset : end) - t.Offset)).Where(x => !Unused(x.Tensor.Name)).ToList();

        var temp = to + ".part";
        using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            using var w = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
            w.Write("GGUF"u8); w.Write(3u); w.Write((ulong)parts.Count); w.Write((ulong)keep.Count);
            foreach (var p in keep) { Text(w, p.Key); w.Write(p.Kind); w.Write(p.Raw); }
            ulong offset = 0;
            foreach (var (t, size) in parts)
            {
                Text(w, t.Name.EndsWith(".ssm_dt", StringComparison.Ordinal) ? t.Name + ".bias" : t.Name);
                w.Write((uint)t.Shape.Length);
                foreach (var n in t.Shape) w.Write(n);
                w.Write(t.Kind); w.Write(offset);
                offset += Up(size, alignment);
            }
            w.Flush();
            Pad(output, alignment);
            var buffer = new byte[4 << 20];
            ulong done = 0, all = parts.Aggregate(0ul, (a, x) => a + x.Size);
            foreach (var (t, size) in parts)
            {
                input.Position = (long)(dataStart + t.Offset);
                for (var left = size; left > 0;)
                {
                    stop.ThrowIfCancellationRequested();
                    var n = input.Read(buffer, 0, (int)Math.Min((ulong)buffer.Length, left));
                    if (n == 0) throw new InvalidDataException("The model file ends too early.");
                    output.Write(buffer, 0, n);
                    left -= (ulong)n; done += (ulong)n;
                }
                Pad(output, alignment);
                progress?.Report((double)done / all);
            }
            output.Flush(flushToDisk: true);
        }
        File.Move(temp, to, overwrite: true);
        return parts.Count;
    }

    private static (List<Pair> Pairs, List<Tensor> Tensors, ulong DataStart, ulong Alignment) ReadHead(Stream s)
    {
        var r = new BinaryReader(s, Encoding.UTF8, leaveOpen: true);
        if (!r.ReadBytes(4).AsSpan().SequenceEqual("GGUF"u8)) throw new InvalidDataException("This is not a model file.");
        if (r.ReadUInt32() != 3) throw new InvalidDataException("This model file has another version than expected.");
        ulong nTensors = r.ReadUInt64(), nPairs = r.ReadUInt64();
        if (nTensors > 100_000 || nPairs > 10_000) throw new InvalidDataException("The head of the model file is damaged.");
        var pairs = new List<Pair>();
        for (ulong i = 0; i < nPairs; i++)
        {
            var key = Read(r);
            var kind = r.ReadUInt32();
            pairs.Add(new Pair(key, kind, Raw(r, kind)));
        }
        var tensors = new List<Tensor>();
        for (ulong i = 0; i < nTensors; i++)
        {
            var name = Read(r);
            var shape = new ulong[r.ReadUInt32() is <= 8 and var d ? d : throw new InvalidDataException("The head of the model file is damaged.")];
            for (var k = 0; k < shape.Length; k++) shape[k] = r.ReadUInt64();
            tensors.Add(new Tensor(name, shape, r.ReadUInt32(), r.ReadUInt64()));
        }
        var alignment = pairs.FirstOrDefault(p => p.Key == "general.alignment") is { Kind: 4 } a ? BinaryPrimitives.ReadUInt32LittleEndian(a.Raw) : 32ul;
        return (pairs, tensors, Up((ulong)s.Position, alignment), alignment);
    }

    private static string Read(BinaryReader r)
    {
        var n = r.ReadUInt64();
        if (n > 1 << 20) throw new InvalidDataException("The head of the model file is damaged.");
        return Encoding.UTF8.GetString(r.ReadBytes((int)n));
    }

    /// <summary>The value exactly as it stands in the file, so that everything we do not repair is copied to the letter.</summary>
    private static byte[] Raw(BinaryReader r, uint kind)
    {
        switch (kind)
        {
            case 8:
            {
                var n = r.ReadUInt64();
                if (n > 64 << 20) throw new InvalidDataException("The head of the model file is damaged.");
                return [.. U64(n), .. r.ReadBytes((int)n)];
            }
            case 9:
            {
                var inner = r.ReadUInt32();
                var count = r.ReadUInt64();
                if (count > 10_000_000) throw new InvalidDataException("The head of the model file is damaged.");
                using var all = new MemoryStream();
                all.Write(U32(inner)); all.Write(U64(count));
                if (inner == 8 || inner == 9) for (ulong i = 0; i < count; i++) all.Write(Raw(r, inner));
                else all.Write(r.ReadBytes(checked((int)(count * (ulong)Size(inner)))));
                return all.ToArray();
            }
            default: return r.ReadBytes(Size(kind));
        }
    }

    private static int Size(uint kind) => kind switch { 0 or 1 or 7 => 1, 2 or 3 => 2, 4 or 5 or 6 => 4, 10 or 11 or 12 => 8, _ => throw new InvalidDataException("The model file holds a kind of value that is not known.") };
    private static ulong CountOf(Pair p) => p.Kind == 9 ? BinaryPrimitives.ReadUInt64LittleEndian(p.Raw.AsSpan(4)) : 1;

    private static uint Largest(Pair p)
    {
        uint best = 0;
        for (var i = 12; i + 4 <= p.Raw.Length; i += 4) best = Math.Max(best, (uint)Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(p.Raw.AsSpan(i))));
        return best;
    }

    private static byte[] U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); return b; }
    private static byte[] U64(ulong v) { var b = new byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b, v); return b; }
    private static ulong Up(ulong n, ulong alignment) => (n + alignment - 1) / alignment * alignment;
    private static void Text(BinaryWriter w, string s) { var b = Encoding.UTF8.GetBytes(s); w.Write((ulong)b.Length); w.Write(b); }
    private static void Pad(Stream s, ulong alignment) { while ((ulong)s.Position % alignment != 0) s.WriteByte(0); }
}
