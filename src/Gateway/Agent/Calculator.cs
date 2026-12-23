using System.Globalization;

namespace PcRemote.Gateway;

/// <summary>Works out a small calculation exactly, with decimal numbers. The AI writes down what is to be calculated, and never the result.</summary>
internal static class Calculator
{
    /// <returns>Null when it is no calculation.</returns>
    public static decimal? Work(string text)
    {
        var at = 0;
        text = text.Replace(",", "", StringComparison.Ordinal).Replace('×', '*').Replace('x', '*').Replace('÷', '/').Replace('−', '-');
        void Skip() { while (at < text.Length && text[at] == ' ') at++; }
        bool Is(char c) { Skip(); if (at >= text.Length || text[at] != c) return false; at++; return true; }
        decimal Sum() { var v = Product(); while (true) { if (Is('+')) v += Product(); else if (Is('-')) v -= Product(); else return v; } }
        decimal Product() { var v = One(0); while (true) { if (Is('*')) v *= One(0); else if (Is('/')) v /= One(0); else return v; } }
        decimal One(int deep)
        {
            if (deep > 40) throw new FormatException();
            if (Is('-')) return -One(deep + 1);
            decimal v;
            if (Is('(')) { if (++_open.Value > 40) throw new FormatException(); try { v = Sum(); } finally { _open.Value--; } if (!Is(')')) throw new FormatException(); }
            else
            {
                Skip();
                var start = at;
                while (at < text.Length && (char.IsAsciiDigit(text[at]) || text[at] == '.')) at++;
                v = decimal.Parse(text[start..at], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            }
            while (Is('%')) v /= 100;
            return v;
        }
        try { var v = Sum(); Skip(); return at == text.Length && text.AsSpan().IndexOfAny("+-*/%") >= 0 ? v : null; }
        catch (Exception e) when (e is FormatException or OverflowException or DivideByZeroException) { return null; }
    }
    private static readonly ThreadLocal<int> _open = new();

    /// <summary>As it is shown: "3,150.00 × 12 = 37,800".</summary>
    public static string Show(string text, decimal result) => $"{string.Join(' ', text.Replace("*", " × ", StringComparison.Ordinal).Replace("/", " ÷ ", StringComparison.Ordinal).Replace("+", " + ", StringComparison.Ordinal).Split(' ', StringSplitOptions.RemoveEmptyEntries))} = {Number(result)}";
    public static string Number(decimal d) => (d == Math.Round(d, 2) && d != Math.Truncate(d) ? d.ToString("#,0.00", CultureInfo.InvariantCulture) : d.ToString("#,0.####", CultureInfo.InvariantCulture));
}
