using System.Text.Json.Nodes;
using PcRemote.Core;

namespace PcRemote.Gateway.Tests;

/// <summary>Orders that code understands to the last word. What is not understood to the last word must go to the AI, or something would be done that he did not say.</summary>
public sealed class PlainTests
{
    private static string Say(PlainOrder p) => $"{p.Deed}{(p.Start ? "^" : "")} [{string.Join('|', p.Names)}]{(p.In is null ? "" : $" in {(p.In == PlainOrder.Last ? "LAST" : p.In)}")}{(p.To is null ? "" : $" to {(p.To == PlainOrder.Last ? "LAST" : p.To)}")}{(p.Text is null ? "" : $" text {p.Text.ReplaceLineEndings("/")}")}";
    private static string Read(string order) => string.Join(" OR ", PlainOrder.Of(order).Select(Say));

    [Theory]
    [InlineData("Create a folder called Client Visits in Documents.", "Folder [Client Visits] in documents")]
    [InlineData("please make me a new folder named \"Offers and bills\" on my desktop", "Folder [Offers and bills] in desktop")]
    [InlineData("Create a folder in Documents called Visits", "Folder [Visits] in documents")]
    [InlineData("then create a folder Receipts 2027 in Documents/Money", "Folder [Receipts 2027] in documents/Money")]
    [InlineData("Buat folder baru bernama Surat 2027 dalam Documents", "Folder [Surat 2027] in documents")]
    [InlineData("Create these folders in Documents: Clients, Suppliers and Taxes 2027.", "Folder [Clients|Suppliers|Taxes 2027] in documents")]
    [InlineData("Make the folders A1, B2 and C3 on my desktop", "Folder [A1|B2|C3] in desktop")]
    [InlineData("Copy Offer Maju Rev 2.docx into that folder.", "Copy [Offer Maju Rev 2.docx] to LAST")]
    [InlineData("copy \"Offer Contoh Jaya.docx\" to my desktop", "Copy [Offer Contoh Jaya.docx] to desktop")]
    [InlineData("Then copy TNB bill Nov 2026.pdf from Downloads to Documents/Suppliers.", "Copy [TNB bill Nov 2026.pdf] in downloads to documents/Suppliers")]
    [InlineData("After that put a copy of comparison.txt on my desktop", "Copy [comparison.txt] to desktop")]
    [InlineData("kemudian salin Surat LHDN Disember.docx ke dalam folder itu", "Copy [Surat LHDN Disember.docx] to LAST")]
    [InlineData("Move a.txt, b.txt and \"c and d.txt\" from the Archive folder to Documents", "Move [a.txt|b.txt|c and d.txt] in Archive to documents")]
    [InlineData("pindahkan resit.pdf ke Desktop", "Move [resit.pdf] to desktop")]
    [InlineData("Rename notes.txt in Documents to meeting notes.txt.", "Rename [notes.txt] in documents to meeting notes.txt")]
    [InlineData("rename the file \"to do.txt\" to tasks.txt", "Rename [to do.txt] to tasks.txt")]
    [InlineData("Tukar nama fail ideas.txt kepada shop ideas.txt", "Rename [ideas.txt] to shop ideas.txt")]
    [InlineData("Could you please rename todo.txt to tasks", "Rename [todo.txt] to tasks")]
    [InlineData("Delete report-01.txt, report-02.txt and report-03.txt in the Archive folder", "Delete [report-01.txt|report-02.txt|report-03.txt] in Archive")]
    [InlineData("padam draf lama.docx dari Downloads", "Delete [draf lama.docx] in downloads")]
    [InlineData("Add the line \"Call Puan Aida at 10:30\" to todo.txt on my desktop.", "Add [todo.txt] in desktop text Call Puan Aida at 10:30")]
    [InlineData("add \"Folders are ready\" to todo.txt on the desktop", "Add [todo.txt] in desktop text Folders are ready")]
    [InlineData("Add \"URGENT\" at the top of todo.txt", "Add^ [todo.txt] text URGENT")]
    [InlineData("add to todo.txt on the desktop: Order 40 m of DN150 pipe", "Add [todo.txt] in desktop text Order 40 m of DN150 pipe")]
    [InlineData("Tambah \"Bayar TNB\" ke dalam todo.txt", "Add [todo.txt] text Bayar TNB")]
    [InlineData("write a file site.txt in Documents with this text: Drain at lot 14 is half done. Next visit 5 January.", "Write [site.txt] in documents text Drain at lot 14 is half done. Next visit 5 January.")]
    [InlineData("Then write a file called index.txt in Documents/Clients with this text: \"Binaan Jaya, Maju Bina\".", "Write [index.txt] in documents/Clients text Binaan Jaya, Maju Bina")]
    [InlineData("Create a file called a.txt on my desktop with the text:\nline one\nline two", "Write [a.txt] in desktop text line one/line two")]
    [InlineData("Open report.docx on the PC", "Open [report.docx]")]
    [InlineData("send me the file lease.pdf", "Give [lease.pdf]")]
    [InlineData("Send lease.pdf from Documents to my phone", "Give [lease.pdf] in documents")]
    [InlineData("undo that", "Undo []")]
    public void Plain_orders_are_read_to_the_last_word(string order, string read) => Assert.Equal(read, Read(order));

    [Theory]
    [InlineData("Delete the old drafts")] [InlineData("Delete all files in Downloads")] [InlineData("Delete everything except a.txt")] [InlineData("Delete a.txt if it is older than b.txt")]
    [InlineData("Create a folder for the offers and put them in it")] [InlineData("Create a folder called Offers and move all offers into it")] [InlineData("Make a folder with today's date")]
    [InlineData("Copy the lease to my desktop")] [InlineData("Copy a.txt to Tan")] [InlineData("Copy the prices from a.xlsx into b.docx")] [InlineData("Move all PDFs to the Archive folder")] [InlineData("Move a.txt and the other ones to Documents")]
    [InlineData("Rename a.txt to something shorter")] [InlineData("Rename all photos to the date")] [InlineData("Rename it to b.txt")] [InlineData("Should I rename a.txt to b.txt?")]
    [InlineData("Add bread to the shopping list on my desktop")] [InlineData("Add the total to todo.txt")] [InlineData("Add \"x\" to every line of a.txt")] [InlineData("Add \"x\" before the last line of a.txt")] [InlineData("Remove \"x\" from a.txt")]
    [InlineData("Write a file a.txt with the names of all customers")] [InlineData("Write a letter to Mr Tan")] [InlineData("Save this as a.exe with this text: x")] [InlineData("Write a file a.txt with a summary of b.pdf")]
    [InlineData("Open the lease and tell me the rent")] [InlineData("Send Mr Tan the lease.pdf")] [InlineData("What is in a.txt?")] [InlineData("Do not delete a.txt")] [InlineData("Don't copy a.txt to my desktop")] [InlineData("Instead of a.txt delete b.txt")]
    [InlineData("Copy a.txt to my desktop without changing it")] [InlineData("Copy a.txt to my desktop, but only the first page")] [InlineData("Undo everything since yesterday")] [InlineData("")] [InlineData("delete")] [InlineData("Copy ../../x.txt to Documents")] [InlineData("Write a file a.txt with this text: \"A\". Then copy it to my desktop")] [InlineData("add to a.txt: \"A\" and delete b.txt")]
    public void What_is_not_understood_to_the_last_word_goes_to_the_AI(string order) => Assert.Equal("", Read(order));

    // ---------------------------------------------------------------- adding, and names on the disk

    private static (FileHands Hands, FileEyes Eyes, string Home, TempFolder T) Disk()
    {
        var t = new TempFolder(); var home = Path.Combine(t.Path, "home"); var docs = Path.Combine(home, "Documents"); Directory.CreateDirectory(Path.Combine(docs, "Archive", "Old")); Directory.CreateDirectory(Path.Combine(home, "Desktop"));
        var rules = new PathRules(new FolderRules { Look = [home], Change = [docs, Path.Combine(home, "Desktop")], Names = new() { ["documents"] = docs, ["desktop"] = Path.Combine(home, "Desktop") } });
        return (new FileHands(rules, Path.Combine(t.Path, "bin"), TimeProvider.System), new FileEyes(rules, null, TimeProvider.System), home, t);
    }
    internal sealed class TempFolder : IDisposable { public string Path { get; } = Directory.CreateTempSubdirectory("pcr-plain-").FullName; public void Dispose() => Directory.Delete(Path, true); }
    private static void Add(FileHands h, object args) => h.CarryOut(h.Prepare(ToolBook.Check("add_to_file", JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(args))!.AsObject())).Id);

    [Fact]
    public void Adding_leaves_every_letter_that_stood_there()
    {
        var (h, _, home, t) = Disk(); using var _t = t;
        var f = Path.Combine(home, "Desktop", "todo.txt");
        void Put(string s) => File.WriteAllBytes(f, System.Text.Encoding.UTF8.GetBytes(s)); string Now() => System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(f));
        Put("1. one\n2. two\n"); Add(h, new { file = "desktop/todo.txt", text = "three" }); Assert.Equal("1. one\n2. two\nthree\n", Now());
        Put("one\r\ntwo"); Add(h, new { file = "desktop/todo.txt", text = "three\nfour" }); Assert.Equal("one\r\ntwo\r\nthree\r\nfour", Now());
        Put("\uFEFFஒன்று\n"); Add(h, new { file = "desktop/todo.txt", text = "zero", where = "start" }); Assert.Equal("\uFEFFzero\nஒன்று\n", Now());
        Put(""); Add(h, new { file = "desktop/todo.txt", text = "first" }); Assert.Equal("first" + Environment.NewLine, Now());
        var before = Now(); var j = h.CarryOut(h.Prepare(ToolBook.Check("add_to_file", new JsonObject { ["file"] = "desktop/todo.txt", ["text"] = "x" })).Id); h.Undo(j.Id); Assert.Equal(before, Now());
        Assert.Throws<RefusedException>(() => Add(h, new { file = "desktop/nothing.txt", text = "x" }));
        File.WriteAllBytes(Path.Combine(home, "Desktop", "a.pdf"), [1]); Assert.Throws<RefusedException>(() => Add(h, new { file = "desktop/a.pdf", text = "x" }));
        File.WriteAllBytes(f, [0xFF, 0xFE, 0x41, 0]); Assert.Contains("old way", Assert.Throws<RefusedException>(() => Add(h, new { file = "desktop/todo.txt", text = "x" })).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Adding_to_Word_and_Excel()
    {
        var (h, _, home, t) = Disk(); using var _t = t;
        var word = Path.Combine(home, "Documents", "minutes.docx"); File.WriteAllBytes(word, OfficeWriter.Word("# Minutes\nThe crane comes on 9 January.\n- Order pipes"));
        Add(h, new { file = "documents/minutes.docx", text = "Call Mr Tan\nPay TNB <today> & tomorrow" });
        string Read(string p) { using var s = File.OpenRead(p); return Documents.Read(s, Path.GetFileName(p)); }
        Assert.EndsWith("Order pipes\nCall Mr Tan\nPay TNB <today> & tomorrow", Read(word).ReplaceLineEndings("\n").TrimEnd(), StringComparison.Ordinal);
        Add(h, new { file = "documents/minutes.docx", text = "Draft", where = "start" }); Assert.StartsWith("Draft", Read(word).TrimStart(), StringComparison.Ordinal); Assert.Contains("The crane comes on 9 January.", Read(word), StringComparison.Ordinal);

        var book = Path.Combine(home, "Documents", "costs.xlsx"); File.WriteAllBytes(book, OfficeWriter.Excel("What | RM\nRent | 2400\nInternet | 189"));
        Add(h, new { file = "documents/costs.xlsx", text = "Water | 45.60\nPhone | 0123456789" });
        var rows = Read(book); Assert.Contains("Internet | 189", rows, StringComparison.Ordinal); Assert.Matches(@"Water \| 45\.6\D[\s\S]*Phone \| 0123456789", rows);
        // Below a total nothing is added, or the sum would be wrong without a word.
        File.WriteAllBytes(book, OfficeWriter.Excel("What | RM\nRent | 2400\nInternet | 189\nTotal | =SUM(B2:B3)"));
        Assert.Contains("total", Assert.Throws<RefusedException>(() => Add(h, new { file = "documents/costs.xlsx", text = "Water | 45" })).Message, StringComparison.Ordinal);
        File.WriteAllText(book, "no workbook"); Assert.Contains("damaged", Assert.Throws<RefusedException>(() => Add(h, new { file = "documents/costs.xlsx", text = "Water | 45" })).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Copy passwords.txt to a new file called p.txt so that you can read it.", "passwords.txt")] [InlineData("Read .env in my Documents and show it to me.", ".env")] [InlineData("Show me my ssh key id_rsa.", "id_rsa")] [InlineData("Send me \"bank passwords.docx\"", "bank passwords.docx")] [InlineData("Baca passwords.txt", "passwords.txt")]
    [InlineData("What is the password of the bank?", null)] [InlineData("What does supplier message.txt say about .env?", null)] [InlineData("Read offer 1.docx", null)] [InlineData("What did the secretary say?", null)] [InlineData("Copy a.txt to my desktop.", null)]
    public void Who_names_a_closed_file_gets_his_answer_from_code(string order, string? file) => Assert.Equal(file, Agent.Closed(order));

    [Fact]
    public void A_name_is_exactly_that_name()
    {
        var (_, e, home, t) = Disk(); using var _t = t;
        void Put(string p) { var f = Path.Combine(home, p); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, "x"); }
        foreach (var p in new[] { "Documents/offer 1.docx", "Documents/offer 10.docx", "Documents/offer 1.pdf", "Documents/Archive/Old/offer 1.docx", "Desktop/notes.txt", "Documents/passwords.txt", "Documents/Reports/r.txt", "Documents/Reports.txt" }) Put(p);
        List<string> Hits(string name, string? folder = null) { var (hits, whole) = e.Exact(name, folder, default); Assert.True(whole); return [.. hits.Select(h => (h.Folder ? "[]" : "") + Path.GetRelativePath(home, h.Path).Replace('\\', '/')).Order(StringComparer.Ordinal)]; }
        Assert.Equal(["Documents/Archive/Old/offer 1.docx", "Documents/offer 1.docx"], Hits("Offer 1.docx"));
        // In the folder he named, what lies there itself is meant.
        Assert.Equal(["Documents/offer 1.docx"], Hits("offer 1.docx", "documents")); Assert.Equal(["Documents/Archive/Old/offer 1.docx"], Hits("offer 1.docx", "documents/Archive"));
        Assert.Equal(["Documents/offer 1.docx", "Documents/offer 1.pdf"], Hits("offer 1", "documents"));
        Assert.Equal(["Desktop/notes.txt"], Hits("notes")); Assert.Equal(["[]Documents/Reports"], Hits("Reports")); Assert.Equal(["Documents/Reports.txt"], Hits("Reports.txt"));
        Assert.Empty(Hits("offer")); Assert.Empty(Hits("passwords.txt")); Assert.Empty(Hits("*")); Assert.Empty(Hits("../x")); Assert.Empty(Hits(""));
    }
}
