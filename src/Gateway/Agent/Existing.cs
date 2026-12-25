using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// "Do we have an agreement with Tasik Resort?" The small model found an invoice of theirs, and said yes. An invoice is no agreement. A yes needs a paper that speaks of both.
/// </summary>
/// <param name="Thing">What he asks for: "agreement".</param>
/// <param name="Name">With whom or for what: "Tasik Resort".</param>
internal sealed partial record Existing(string Thing, string Name, string? Language)
{
    public static Existing? Of(string question) => (Have().Match(question) is { Success: true } a ? a : Ada().Match(question)) is { Success: true } m && m.Groups["n"].Value.Trim(' ', '?', '.', '!') is { Length: > 2 } name && !Vague().IsMatch(name)
        ? new(m.Groups["t"].Value, name, AgentPrompts.Language(question)) : null;

    public string Words => $"{Thing} {Name}";

    /// <summary>Does one of these papers speak of the thing and of the name, in its text or in its own name?</summary>
    public bool StandsIn(IEnumerable<(string From, string Text)> read)
    {
        var names = Name.Split([' ', ',', '-'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2 && !AgentPrompts.IsSmallWord(w)).ToList();
        if (names.Count == 0) return true;
        // A list of names is not one paper: there each line stands for itself.
        return read.SelectMany(r => Path.HasExtension(r.From) ? [$"{r.From} {r.Text}"] : r.Text.Split('\n')).Any(all => names.All(n => all.Contains(n, StringComparison.OrdinalIgnoreCase)) && (all.Contains(Stem(Thing), StringComparison.OrdinalIgnoreCase) || Glossary.StandsIn(Thing, all, Language) || Glossary.StandsIn(Thing, all, null)));
    }
    private static string Stem(string w) => w.Length > 5 && w.EndsWith('s') ? w[..^1] : w;

    /// <summary>It says that there is one, and nothing that was found speaks of one.</summary>
    public string? Fault(string answer) => Denies().IsMatch(answer) ? null
        : $"No paper on this PC that was found speaks of \"{Thing}\" together with \"{Name}\". That {Name} stands in another paper, such as an invoice or a list, is no {Thing}. Say that no {Thing} with {Name} was found, and say what was found instead.";

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"^\s*(?:(?:hi|hey|ok(?:ay)?|and|so|please)[\s,]+)*(?:(?:do|did)\s+(?:we|i|you)\s+(?:(?:already|still|actually|currently)\s+)*(?:have|keep|got)|have\s+(?:we|i)\s+(?:got)|is\s+there|are\s+there)\s+(?:an?|any|some)\s+(?:(?:signed|written|current|valid|new|old|open)\s+)*(?!(?:files?|documents?|papers?|folders?|pictures?|photos?|thing|chance|way|need|reason|problem|difference)\b)(?<t>\p{L}{4,})\s+(?:with|from|for|by|of|about|to)\s+(?<n>[^?\n]{3,60})\??\s*$", How)] private static partial Regex Have();
    [GeneratedRegex(@"^\s*(?:ada(?:kah)?|apakah)\s+(?:(?:kita|kami|saya)\s+)?(?:(?:ada|mempunyai)\s+)?(?:sebarang\s+|apa-apa\s+)?(?!(?:fail|dokumen|folder|gambar|cara|masalah)\b)(?<t>\p{L}{4,})\s+(?:dengan|daripada|dari|untuk)\s+(?<n>[^?\n]{3,60})\??\s*$", How)] private static partial Regex Ada();
    /// <summary>"Is there a file about this?" names nothing that could be looked for.</summary>
    [GeneratedRegex(@"^(?:it|this|that|them|me|us|him|her|today|tomorrow|now|ini|itu|kami|saya)\b", How)] private static partial Regex Vague();
    [GeneratedRegex(@"\b(?:no|not|none|nothing|never|without|tidak|tiada|tak|belum|bukan)\b|n['’]t\b|இல்லை", How)] private static partial Regex Denies();
}
