namespace PcRemote.Gateway;

/// <summary>
/// Local models sometimes fall into a rut and write the same words for ever. That costs minutes and heats the PC, so code notices it and stops.
/// </summary>
internal static class Echo
{
    /// <summary>So many letters must be filled by the same words before it counts. A table with a long line of dashes stays below it.</summary>
    private const int Least = 300, LongestUnit = 400;
    public const string Stopped = "(It began to repeat itself here and was stopped.)";

    /// <summary>How long the text is without the repeats at its end, or null when nothing repeats.</summary>
    public static int? Cut(string text, int least = Least)
    {
        if (text.Length < least) return null;
        for (var unit = 2; unit <= LongestUnit; unit++)
        {
            // Four times at least, and a short piece as often as it takes to fill the length.
            var need = Math.Max(least, unit * 4);
            if (need > text.Length) return null;
            var same = 0;
            while (same + unit < text.Length && text[text.Length - 1 - same] == text[text.Length - 1 - same - unit]) same++;
            if (same + unit < need) continue;
            var at = text.Length - same;
            // To the end of the sentence, so that it reads well.
            for (var i = at; i <= Math.Min(at + unit, text.Length); i++) if (text[i - 1] is '.' or '!' or '?' or '\n') return i;
            return at;
        }
        return null;
    }

    /// <summary>Looks only at the end, and only now and then, so that it costs nothing.</summary>
    /// <param name="looked">How long the text was at the last look.</param>
    /// <param name="least">A file that is being written may hold many rows that are the same on purpose, so there it takes more.</param>
    public static int? Cut(System.Text.StringBuilder text, ref int looked, int least = Least)
    {
        if (text.Length - looked < 60) return null;
        looked = text.Length;
        var from = Math.Max(0, text.Length - Math.Max(least + LongestUnit, LongestUnit * 6));
        return Cut(text.ToString(from, text.Length - from), least) is { } at ? from + at : null;
    }
}
