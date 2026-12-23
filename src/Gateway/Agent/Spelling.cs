using System.Text;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// He writes quickly on a small keyboard: "dont delte anything", "coppy the lease to my dekstop". Whoever reads his words by code must understand that as he means it, and a limit all the more.
/// Only words that are no words are changed, only into the few words that an order is made of, and never a name: nothing in quotes, no file name, nothing with a capital letter in the middle of a sentence.
/// </summary>
internal static partial class Spelling
{
    /// <summary>The words that orders are made of.</summary>
    private static readonly HashSet<string> Keys = Set("""
        delete remove copy move rename create write make open close send download downloads undo restart folder folders file files document documents desktop archive report reports except nothing anything everything
        change replace show find search print install click press screen window windows keep leave touch upload letter contract invoice invoices offer offers total compare summary summarize photo photos picture
        pictures please never without instead before after already same email excel padam salin pindahkan buka tutup hantar jangan kecuali semua tolong tukar tambah laporan dokumen
        """);

    /// <summary>Real words of English and Malay that look much like one of those. They stay as they are: "more" is not "move". From the word lists of wordfreq (English, Malay, Indonesian).</summary>
    private static readonly HashSet<string> Words = Set("""
        alter archie archival archived archives asme aster baka buak buda bukak bukan buku bundo burka busa buta buya chance chang changed changer changers changes changi charge chick chose clack cleave clicks clink
        clock clone clos closed closer closes closet clove cody coffers compared compares construct contact contacts contracted contractor contracts contradict contrary contrast contrasts copa copd cope cops cory cosy
        counteract cozy crate crease created creates creatine creative creature cremated crete crick delegate deleted deletes deplete depleted desktops didownload documented downloaded emails emil excels excepted
        excerpt excerpts expel fend fide fides fielders fiend fife filed filem filet fill fills film films fina finds fine fined fines fink finn fins fire fires five fives fixes flies fodder folded foles fond founders
        freeport fund hangar hantam hantaran hanyar instal installed installer installs instill involves jagan jangkaan jangkang jantan jaringan keel keen keeps kelp kemp lampiran laporkan lapuran latter lease leaved
        leaves lecter lester lettered letters litter mace made maek mage maka maker makes maki mako maks makwe male mame mane mare mate maze mike mode moge mole more mose mote moved mover moves movie mundo neuer neve
        neves newer nothin nothings noticing noting notting oden officers omen opec opel opens oper oren oven owen oxen pada padah padamu padan padat padma paham paint palam param pastures pdam pease photon photons
        pictured pindahan pinjamkan pint pisahkan pleas pleased pleaser pleases pleasure point postures poto pres presse preys prints proto puncture punctures rafter raport remote removed remover removes renamed
        replaced replaces replayed reportase reported reporter reporters repost repot resort resorts restarted restarts retort sabin sade safe sage sain saje sake sale sali salib salih salim salina saline saling salon
        sama sami samin sampe sams sand sane sape sarin sate satin save savin saxe saye sayin screened screens searah searched searches seed sema semau semu semuda semula semur semut sena sendi sends sendu sendy seng
        seni seno sens sent setua shame shaw shoe shoo shop shot shou shown shows showy sime sind slain slow smua snow some spend sprint stalin starch stow submarine summaries summarily summarise summarised summarises
        summarized summarizes summery tabah tamah tambahan tambak tambal taubah tikar tokong tonal torch totals touche touchy tough tutu tutul tutupi tutur undi undp unload unto uploaded uploads waite white widow
        widows writ writer writes writs wrote
        """);

    private static HashSet<string> Set(string words) => [.. words.Split([' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)];

    public static string Right(string text)
    {
        if (text.Length > 60_000) return text;
        var free = Orders.Mask(text);
        var all = new StringBuilder();
        var at = 0;
        foreach (Match m in Word().Matches(free))
        {
            // At the beginning of a sentence every word has a capital letter. In the middle it is a name.
            if (char.IsUpper(m.Value[0]) && !Begins().IsMatch(free[..m.Index])) continue;
            if (Means(m.Value.ToLowerInvariant()) is not { } right) continue;
            all.Append(text, at, m.Index - at).Append(char.IsUpper(m.Value[0]) ? char.ToUpperInvariant(right[0]) + right[1..] : right);
            at = m.Index + m.Length;
        }
        return at == 0 ? text : all.Append(text, at, text.Length - at).ToString();
    }

    /// <summary>What a mistyped word means, or null when it is a real word or when it is not clear.</summary>
    internal static string? Means(string word)
    {
        if (Short.TryGetValue(word, out var known)) return known;
        if (word.Length < 4 || Keys.Contains(word) || Words.Contains(word)) return null;
        var most = word.Length < 8 ? 1 : 2;
        // The first letter is seldom wrong, and if it is, the first two are turned round.
        var near = Keys.Where(k => Math.Abs(k.Length - word.Length) <= most && (k[0] == word[0] || k[0] == word[1] && k[1] == word[0])).Select(k => (Word: k, Far: Apart(word, k))).Where(k => k.Far <= most).OrderBy(k => k.Far).ToList();
        if (near.Count == 0) return null;
        var best = near.Where(k => k.Far == near[0].Far).ToList();
        // "fils" can be file and files: the ending says which.
        return best.Count == 1 ? best[0].Word : best.Where(k => k.Word[^1] == word[^1]).ToList() is [var one] ? one.Word : null;
    }

    /// <summary>What people type short, and what they are often seen to mistype more than a letter or two.</summary>
    private static readonly Dictionary<string, string> Short = new(StringComparer.Ordinal)
    {
        ["donot"] = "do not", ["dnt"] = "don't", ["dun"] = "don't", ["doont"] = "don't", ["dotn"] = "don't", ["del"] = "delete", ["mv"] = "move", ["pls"] = "please", ["plz"] = "please", ["plss"] = "please", ["dowoad"] = "download", ["donload"] = "download", ["dwnload"] = "download", ["dl"] = "download",
        ["renme"] = "rename", ["mve"] = "move", ["cpy"] = "copy", ["dlt"] = "delete", ["dlte"] = "delete", ["exept"] = "except", ["xcept"] = "except", ["evrthing"] = "everything", ["nothin"] = "nothing", ["nuthing"] = "nothing", ["jgn"] = "jangan", ["tlg"] = "tolong", ["fldr"] = "folder", ["dektop"] = "desktop",
    };

    /// <summary>Letters that are missing, too many, wrong, or changed places.</summary>
    private static int Apart(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
            {
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        return d[a.Length, b.Length];
    }

    // A word of plain letters that stands alone: nothing with a digit, a point, a dash or a stroke at it.
    [GeneratedRegex(@"(?<![\p{L}\p{M}\d_.\\/@#'’-])[A-Za-z]{2,24}(?![\p{L}\p{M}\d_\\/@'’-]|\.[\p{L}\d])")] private static partial Regex Word();
    [GeneratedRegex(@"(?:^|[.!?:\n]|\n\s*(?:\d{1,2}[.):]|[-*•]))\s*(?:\(?\d{1,2}[.):-]\s*|[-*•]\s*)?$")] private static partial Regex Begins();
}
