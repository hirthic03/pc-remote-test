using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// Which questions need thought and not only a look. Plain rules, so that it costs nothing and is always the same: looking up "when does the contract end" is easy, "should I sign the contract" is not.
/// </summary>
internal static partial class Hard
{
    /// <summary>He asks for the big model himself.</summary>
    public static bool Wished(string question) => Wish().IsMatch(question);

    /// <summary>The question without "ask DeepSeek", which would only confuse the quick model.</summary>
    public static string Plain(string question) => Name().Replace(question, "").Trim(' ', ',', ':', '.', '-') is { Length: >= 8 } left ? left : question;

    public static bool Is(string question)
    {
        if (Wished(question)) return true;
        var q = question.Trim();
        if (q.Length < 12) return false;
        if (Judgement().IsMatch(q)) return true;
        // A paper with many sides, or a text that has to be good. But who only wants to know a date or a price out of it gets that at once.
        return Matter().IsMatch(q) && !LookUp().IsMatch(q);
    }

    [GeneratedRegex(@"\bdeep ?seek\b|\bthink (really |very |extra |extremely |more )*(hard|harder|deep|deeply|carefully)\b|\bfikir (betul|dalam|teliti|masak)|ஆழமாக (யோசி|சிந்தி)|நன்றாக யோசி", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Wish();
    [GeneratedRegex(@"\b(please\s+)?((ask|use|let|tell|call|guna|gunakan|tanya|suruh|minta)\s+(the\s+)?|with\s+|dengan\s+)?deep ?seek(\s+(to|about|for|untuk|tentang|think|fikir))*\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Name();
    [GeneratedRegex("""
        \b(should|shall)\ (i|we|he|she|they)\b | \b(is|was|would|will)\ (it|this|that)\ (be\ )?(worth|wise|fair|safe|better|legal|smart|a\ good\ idea|a\ mistake)\b | \bworth\ it\b | \bgood\ idea\b
        | \b(advice|advise|recommend(ation)?s?|suggest(ions?)?|strateg(y|ies)|pros\ and\ cons|trade-?offs?|risks?|risky|negotiat\w*|weakness(es)?|loopholes?|evaluate|assess|analy[sz]e|analysis|decide|decision|reasons?|implications?|consequences?)\b
        | \bwhat\ (would|will|could)\ happen\b | \bwhat\ if\b | \bhow\ (can|could|do|should)\ (i|we)\ (improve|grow|win|save|reduce|convince|get\ more|best|avoid|protect|reply|respond|answer)\b
        | \bwhy\ (is|are|was|were|did|do|does|has|have|should|would|not|am)\b | \bwhich\ (\w+\ ){0,3}(is|would\ be|should|do\ you)\ (the\ )?(better|best|think|i|we|you)\b
        | \b(compare|comparison|versus|vs)\b | \bdifferences?\ between\b | \bmake\ (me\ )?a\ plan\b | \bplan\ (for|how|to|my|our)\b | \bbusiness\ plan\b
        | \b(patut|patutkah|wajarkah|berbaloi(kah)?|nasihat|cadang\w*|cadangan|strategi|risiko|bandingkan|perbandingan|beza|kenapa|mengapa|analisis|analisa|rundingan|kelemahan|kebaikan\ dan\ keburukan|keputusan|macam\ mana\ nak|bagaimana\ (saya|kita|kami)\ (boleh|patut))\b
        | ஏன் | வேண்டுமா | வேண்டாமா | லாமா\b | ஒப்பிடு | ஒப்பீடு | வித்தியாசம் | ஆலோசனை | பரிந்துரை | ஆபத்து | நல்லதா | எப்படி\ மேம்படுத்த | உத்தி | அறிவுரை
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)] private static partial Regex Judgement();
    [GeneratedRegex(@"\b(contracts?|agreements?|clauses?|tenders?|proposals?|terms and conditions|policy|legal|lawsuit|dispute|complaint|kontrak|perjanjian|klausa|tender|kertas cadangan|aduan)\b|ஒப்பந்த|புகார்", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Matter();
    [GeneratedRegex(@"\b(when|how much|how many|how long|who|whose|where|what (is|was|are) the (\w+ )?(date|price|amount|fee|rent|total|number|name|value|deposit|period|term|address|phone)|which (file|folder|page|day|month)|find|open|show|list|rename|move|copy|delete|save|is there|do (i|we) have|bila|bilakah|berapa|siapa|siapakah|di ?mana|cari|buka|tunjuk\w*|senarai\w*|ada(kah)?|tarikh|jumlah|harga|sewa|expir\w*|tamat)\b|எப்போது|எவ்வளவு|எத்தனை|யார்|எங்கே|தேதி|காட்டு|தேடு|திற", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex LookUp();
}
