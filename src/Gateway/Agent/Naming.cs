using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>What stands before or behind every old name: "so that they start with 2026".</summary>
internal sealed record Affix(string Text, bool End);

/// <summary>Orders that only give files new names. The files stay in their folder, and what the new name is, code works out where it can.</summary>
internal static partial class Naming
{
    /// <summary>Is a new name all he wants, and no other place?</summary>
    public static bool Only(string order)
    {
        var free = Orders.Mask(order);
        if (!Renaming().IsMatch(free) && Of(order) is null) return false;
        return (Wishes.Of(Renaming().Replace(Before().Replace(free, " "), " ")) & Wish.Move) == 0;
    }

    public static Affix? Of(string order)
    {
        if (StartOrEnd().Match(order) is { Success: true } m && Renaming().IsMatch(Orders.Mask(order))) return new Affix(Said(m), m.Groups["end"].Success);
        if (Before().Match(order) is { Success: true } b) return new Affix(Said(b), b.Groups["end"].Success);
        return null;
    }
    private static string Said(Match m) => m.Groups["q"].Success ? m.Groups["q"].Value : m.Groups["w"].Value.TrimEnd('.', ',', '!', ';', ':');

    /// <summary>The new name of one file. Its ending stays what it was.</summary>
    public static string New(Affix a, string old)
    {
        var ending = Path.GetExtension(old) is { Length: >= 2 and <= 6 } e && e.Skip(1).All(char.IsLetterOrDigit) ? e : "";
        var name = old[..^ending.Length];
        return a.End ? name + (char.IsLetterOrDigit(a.Text[0]) ? " " : "") + a.Text + ending : a.Text + (char.IsLetterOrDigit(a.Text[^1]) ? " " : "") + name + ending;
    }

    /// <summary>"2026 offer", "2026_offer" and "2026-offer" are all as he wants it, when he did not write what stands between.</summary>
    public static bool Fits(Affix a, string old, string made)
    {
        if (made.Equals(New(a, old), StringComparison.OrdinalIgnoreCase)) return true;
        if (!char.IsLetterOrDigit(a.End ? a.Text[0] : a.Text[^1])) return false;
        var ending = Path.GetExtension(old); var (o, n) = (old[..^ending.Length], made.EndsWith(ending, StringComparison.OrdinalIgnoreCase) ? made[..^ending.Length] : made);
        var (first, last) = a.End ? (o, a.Text) : (a.Text, o);
        return n.StartsWith(first, StringComparison.OrdinalIgnoreCase) && n.EndsWith(last, StringComparison.OrdinalIgnoreCase) && n.Length - first.Length - last.Length is >= 0 and <= 3 && n[first.Length..^last.Length].All(c => c is ' ' or '_' or '-' or '.');
    }

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Piece = """(?:(?:the|a)\s+)?(?:(?:word|year|number|prefix|suffix|date|letters?|text|perkataan|tahun)\s+)?(?:["“](?<q>[^"”\n]{1,60})["”]|(?<![\p{L}])'(?<q>[^'\n]{1,60})'|(?<w>[\p{L}\p{M}\d_.-]{1,40}))""";
    [GeneratedRegex(@"\b(?:rename|re-name|new (?:file ?)?names?|(?:change|switch) (?:the |its |their |all )*(?:file ?)?names?|tukar nama|ubah nama|namakan)\b|பெயர்? ?மாற்ற|பெயரை மாற்று", How)] internal static partial Regex Renaming();
    /// <summary>"so that they start with X", "to begin with X", "each must end with X". But "the files that start with X" says which files he means.</summary>
    [GeneratedRegex(@"\b(?:so|to|should|must|shall|will|supaya|biar|agar)\b[^.!?\n""“]{0,50}?(?<!\b(?:that|which|yang)\s+)\b(?:start|begin|bermula|mula|(?<end>end|berakhir))(?:s|ing)?\s+(?:with|in|dengan)\s+" + Piece, How)] private static partial Regex StartOrEnd();
    /// <summary>"Put 2026 in front of the names of the offers", "add _old at the end of every file name".</summary>
    [GeneratedRegex(@"\b(?:put|add|write|place|insert|prepend|append|letak\w*|tambah\w*)\s+" + Piece + @"\s+(?:in\s+front\s+of|before|(?:at|to|on)\s+the\s+(?:beginning|start|front)(?:\s+of)?|di\s+(?:depan|hadapan|awal)|(?<end>(?:at|to|on)\s+the\s+end(?:\s+of)?|behind|after|di\s+(?:belakang|akhir)))\s+(?:(?:the|all|every|each|its|their|both|of|semua|setiap)\s+)*(?:file\s*)?(?:names?|nama)\b", How)] private static partial Regex Before();
}
