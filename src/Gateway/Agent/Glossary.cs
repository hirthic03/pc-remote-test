
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// The words of business in English, Malay and Tamil. His papers and his questions are in all three, and the small model mixes things up in Malay:
/// it took a phone bill for "bil air", the water bill. Code knows these words, so it can search for both and say what is meant.
/// </summary>
internal static partial class Glossary
{
    /// <summary>One thing for each line: English, Malay, Tamil, and names that are a sign of it. Celcom is a phone company, but Celcom is not Maxis.</summary>
    private const string Words = """
        water|air|தண்ணீர்,நீர்
        electricity,electric|elektrik,api|மின்சாரம்,மின்|tnb,tenaga
        gas|gas|எரிவாயு
        phone,telephone,mobile|telefon,bimbit|தொலைபேசி,போன்|celcom,maxis,digi,umobile
        internet,broadband|internet,jalur|இணையம்|unifi
        rent,rental,lease,tenancy|sewa,sewaan,penyewaan|வாடகை
        shop|kedai|கடை
        store,storage,warehouse|stor,gudang|கிடங்கு
        office|pejabat|அலுவலகம்
        house,home|rumah|வீடு
        salary,salaries,wage,wages,payroll|gaji,upah|சம்பளம்
        leave,holiday|cuti|விடுமுறை,விடுப்பு
        sick,medical|sakit,perubatan|நோய்,மருத்துவ
        car,vehicle,motor|kereta,kenderaan|கார்,வாகனம்
        lorry,truck|lori,trak|லாரி
        tax|cukai|வரி
        road|jalan|சாலை
        insurance,takaful|insurans,insuran,takaful|காப்பீடு
        contract,agreement|kontrak,perjanjian|ஒப்பந்தம்
        company|syarikat|நிறுவனம்
        business|perniagaan,bisnes|வணிகம்
        licence,license,permit|lesen,permit|உரிமம்
        fee,fees|yuran,bayaran|கட்டணம்
        renewal,renew|pembaharuan,perbaharui|புதுப்பித்தல்
        council|majlis,perbandaran|மாநகராட்சி
        school|sekolah|பள்ளி
        certificate|sijil|சான்றிதழ்
        application|permohonan|விண்ணப்பம்
        customer,client|pelanggan|வாடிக்கையாளர்
        supplier|pembekal|சப்ளையர்
        owe,owes,debt,outstanding,unpaid|hutang,berhutang,tertunggak|கடன்
        payment,fee,pay,paid|bayaran,yuran,dibayar|கட்டணம்
        bill,invoice|bil,invois|பில்
        receipt|resit|ரசீது
        quotation,quote,offer|sebutharga,sebut,tawaran|மேற்கோள்
        guarantee,warranty,bond|jaminan,waranti,bon|உத்தரவாதம்
        guarantor|penjamin|ஜாமீன்
        end,ends,expiry,expire,expires|tamat,luput,berakhir|முடிவு,முடியும்
        start,starts,begin|mula,bermula|தொடக்கம்
        meeting|mesyuarat|கூட்டம்,சந்திப்பு
        letter|surat|கடிதம்
        employee,employees,staff,worker,workers|pekerja,kakitangan,staf|ஊழியர்
        cleaning,cleaner|pembersihan,cuci,pencuci|சுத்தம்
        security,guard|keselamatan,pengawal|பாதுகாப்பு
        scaffold,scaffolding|perancah|சாரம்
        pipe,pipes|paip|குழாய்
        cement|simen|சிமெண்ட்
        sand|pasir|மணல்
        steel,iron|besi,keluli|இரும்பு,எஃகு
        wood,timber|kayu|மரம்
        paint,painting|cat,mengecat|வண்ணம்
        roof|bumbung|கூரை
        drain,drainage|longkang,parit,perparitan|வடிகால்
        lift,elevator|lif|லிஃப்ட்
        machine|mesin,jentera|இயந்திரம்
        printer|pencetak|பிரிண்டர்
        website|laman|இணையதளம்
        version|versi|பதிப்பு
        server|pelayan|சர்வர்
        address|alamat|முகவரி
        account|akaun|கணக்கு
        list|senarai|பட்டியல்
        stock|stok|சரக்கு
        delivery,deliver|penghantaran,dihantar|டெலிவரி
        project|projek|திட்டம்
        overtime|lebihmasa,kerja lebih|கூடுதல்
        meal,meals,food|makan,makanan|உணவு
        parking|parkir,letak|பார்க்கிங்
        limit|had|வரம்பு
        claim,claims|tuntutan,menuntut|கோரிக்கை
        interest|faedah|வட்டி
        loan|pinjaman|கடன்தொகை
        penalty,fine|denda,penalti|அபராதம்
        late|lewat,kelewatan|தாமதம்
        landlord,owner|tuan,pemilik|உரிமையாளர்
        tenant|penyewa|வாடகைதாரர்
        yearly,annual,annually|tahunan|வருடாந்திர
        monthly|bulanan,sebulan|மாதாந்திர
        lawyer,solicitor|peguam|வழக்கறிஞர்
        visit|lawatan|வருகை
        repair,repairs|baiki,pembaikan|பழுது
        price,cost|harga,kos|விலை
        notice|notis|அறிவிப்பு
        doctor,physician|doktor|மருத்துவர்,டாக்டர்
        dentist,dental|pergigian,gigi|பல்
        clinic|klinik|கிளினிக்
        hospital|hospital|மருத்துவமனை
        appointment|temujanji|சந்திப்பு
        flight,plane|penerbangan,kapal terbang|விமானம்
        ticket|tiket|டிக்கெட்
        hotel|hotel|ஹோட்டல்,விடுதி
        bank|bank|வங்கி
        recipe|resipi|செய்முறை
        wedding,marriage|perkahwinan,kahwin|திருமணம்,கல்யாணம்
        birthday|harijadi|பிறந்தநாள்
        exam,examination|peperiksaan|தேர்வு
        shift|syif|ஷிப்ட்
        order,orders|pesanan|ஆர்டர்
        january|januari|ஜனவரி
        february|februari|பிப்ரவரி
        march|mac|மார்ச்
        may|mei|மே
        june|jun|ஜூன்
        july|julai|ஜூலை
        august|ogos|ஆகஸ்ட்
        september|september|செப்டம்பர்
        october|oktober|அக்டோபர்
        november|november|நவம்பர்
        december|disember|டிசம்பர்
        """;

    private sealed record Thing(string[] English, string[] Malay, string[] Tamil, string[] Signs) { public IEnumerable<string> All => English.Concat(Malay).Concat(Tamil).Concat(Signs); }
    private static readonly Thing[] Things = [.. Words.Split('\n').Select(l => l.Trim().Split('|')).Select(p => new Thing(p[0].Split(','), p[1].Split(','), p[2].Split(','), p.Length > 3 ? p[3].Split(',') : []))];
    private static readonly Dictionary<string, Thing> FromEnglish = Index(t => t.English), FromMalay = Index(t => t.Malay), FromTamil = Index(t => t.Tamil);
    private static Dictionary<string, Thing> Index(Func<Thing, string[]> words) => Things.SelectMany(t => words(t).Select(w => (w, t))).DistinctBy(x => x.w).ToDictionary(x => x.w, x => x.t, StringComparer.OrdinalIgnoreCase);

    /// <summary>"air" is water in a Malay question, and air in an English one.</summary>
    private static Thing? Of(string word, string? language) => language switch
    {
        "Malay" => FromMalay.GetValueOrDefault(word) ?? FromEnglish.GetValueOrDefault(word),
        "Tamil" => FromTamil.GetValueOrDefault(word) ?? FromEnglish.GetValueOrDefault(word),
        "English" => FromEnglish.GetValueOrDefault(word),
        // Mixed: a word that is only one of them, or the same in both.
        _ => FromMalay.TryGetValue(word, out var m) && FromEnglish.TryGetValue(word, out var e) && m != e ? null : FromMalay.GetValueOrDefault(word) ?? FromEnglish.GetValueOrDefault(word) ?? FromTamil.GetValueOrDefault(word),
    };

    /// <summary>The English word for one in Malay or Tamil. Null when it is English already, or not known.</summary>
    public static string? English(string word, string? language) => Of(word, language) is { } t && !t.English.Contains(word, StringComparer.OrdinalIgnoreCase) ? t.English[0] : null;

    /// <summary>The Malay word for an English one. His question is in English, and the letter of the council is not.</summary>
    public static string? Malay(string word) => (FromEnglish.GetValueOrDefault(word) ?? (word.Length > 4 && word.EndsWith('s') ? FromEnglish.GetValueOrDefault(word[..^1]) : null)) is { } t && !t.Malay[0].Equals(word, StringComparison.OrdinalIgnoreCase) ? t.Malay[0] : null;

    /// <summary>Does the thing stand in a text, in any of the three languages?</summary>
    public static bool StandsIn(string word, string text, string? language) => Of(word, language) is { } t && t.All.Any(w => w.Length > 4 ? text.Contains(w, StringComparison.OrdinalIgnoreCase) : Whole(w, text));

    /// <summary>A short word must stand alone: "air" is not in "repair".</summary>
    internal static bool Whole(string word, string text)
    {
        for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
            if ((at == 0 || !char.IsLetter(text[at - 1])) && (at + word.Length == text.Length || !char.IsLetter(text[at + word.Length]))) return true;
        return false;
    }

    /// <summary>
    /// "Who is in the house on 31 December?" Both models looked for "house", "December" and never for the bookings, because none of his words stands in them. The words that such a paper has in its headings are looked for as well.
    /// </summary>
    public static IReadOnlyList<string> Around(string question) => Stays().IsMatch(question) ? ["guest", "arrives", "booking"] : Away().IsMatch(question) ? ["leave", "cuti"] : [];
    [GeneratedRegex(@"\b(?:who|how\s+many\s+(?:people|guests|persons)|which\s+guests?|siapa|berapa\s+orang)\b[^?\n]{0,30}\b(?:in\s+the\s+(?:house|room|rooms|hotel|homestay|villa|chalet)|stay\w*|sleep\w*|with\s+us|here|di\s+rumah|menginap|tinggal)\b|\b(?:is|are)\s+(?:the\s+|any\s+)?(?:room|rooms|house|villa|chalet)\b[^?\n]{0,30}\b(?:free|empty|available|taken|occupied|booked)\b", How_)] private static partial Regex Stays();
    [GeneratedRegex(@"\b(?:who|how\s+many\s+(?:people|staff)|siapa|berapa\s+orang)\b[^?\n]{0,30}\b(?:away|absent|not\s+(?:in|at\s+work|working)|off\s+(?:work|on)|tidak\s+(?:masuk|bekerja)|bercuti)\b", How_)] private static partial Regex Away();
    private const RegexOptions How_ = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
}
