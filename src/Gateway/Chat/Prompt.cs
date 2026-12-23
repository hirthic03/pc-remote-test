using System.Text;

namespace PcRemote.Gateway;

/// <summary>Builds the text the model reads. Built by us and not by a template, so that every control word in it is one we wrote.</summary>
public static class Prompt
{
    /// <summary>A rough and safe guess: English takes about 4 letters a token, Malay and Tamil fewer.</summary>
    public static int Tokens(string text) => Encoding.UTF8.GetByteCount(text) / 3 + 1;

    /// <summary>
    /// Text that comes from a person, a file or a screen may hold the model's own control words, for example the one that ends a message.
    /// They are broken up with an invisible character, so they stay readable but can never act.
    /// </summary>
    public static string Tame(string text)
    {
        var s = new StringBuilder(text.Length + 16);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsControl(c) && c is not ('\n' or '\t')) continue;
            s.Append(c);
            if (c == '<' && i + 1 < text.Length && (text[i + 1] == '|' || IsControlName(text, i + 1))) s.Append('\u200b');
        }
        return s.ToString();
    }

    private static readonly string[] Names = ["think", "/think", "tool_call", "/tool_call", "tool_response", "/tool_response", "tools>", "/tools>"];
    private static bool IsControlName(string text, int at) => Names.Any(n => string.Compare(text, at, n, 0, n.Length, StringComparison.OrdinalIgnoreCase) == 0);

    /// <summary>The fixed beginning. Nothing that changes, such as the time, may stand in it.</summary>
    public static string System(string text) => $"<|im_start|>system\n{text}<|im_end|>\n";
    public static StringBuilder User(this StringBuilder s, string text) => s.Append("<|im_start|>user\n").Append(Tame(text)).Append("<|im_end|>\n");
    public static StringBuilder Ai(this StringBuilder s, string text) => s.Append("<|im_start|>assistant\n").Append(Tame(text)).Append("<|im_end|>\n");
    /// <summary>The empty thought tells this family of models to answer at once. Long thinking is too slow on this PC.</summary>
    public static string Answer(this StringBuilder s) => s.Append("<|im_start|>assistant\n<think>\n\n</think>\n\n").ToString();

    private const int Step = 12;

    /// <summary>
    /// The newest part of a conversation that fits. The newest question is always in it, cut if it must be.
    /// Old lines are left out twelve at a time, so that the beginning stays the same for a while and the server need not read everything again for every question.
    /// </summary>
    public static IReadOnlyList<ChatLine> Fit(IReadOnlyList<ChatLine> lines, int tokens)
    {
        var keep = new List<ChatLine>();
        for (var i = lines.Count - 1; i >= 0 && tokens > 0; i--)
        {
            var line = lines[i];
            var need = Tokens(line.Text) + (line.Data?.Length ?? 0) / 3 + 8;
            if (need > tokens)
            {
                if (keep.Count > 0) break;
                // What he wants to know stands at the beginning or at the end. So the middle gives way.
                var most = Math.Max(200, tokens * 3 / Math.Max(1, Encoding.UTF8.GetByteCount(line.Text) / Math.Max(1, line.Text.Length)) - 100);
                if (line.Text.Length > most) line = line with { Text = $"{line.Text[..(most / 2)]}\n(… the middle was too long and is left out …)\n{line.Text[^(most / 2)..]}" };
            }
            keep.Add(line);
            tokens -= need;
        }
        keep.Reverse();
        var first = lines.Count - keep.Count;
        if (first % Step != 0 && (first / Step + 1) * Step is var round && round < lines.Count - 1) keep.RemoveRange(0, round - first);
        // An answer without its question would confuse the model.
        while (keep.Count > 1 && keep[0].Who != "you") keep.RemoveAt(0);
        return keep;
    }
}
