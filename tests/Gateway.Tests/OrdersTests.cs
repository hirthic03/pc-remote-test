using System.Text.RegularExpressions;

namespace PcRemote.Gateway.Tests;

/// <summary>His message, cut into the single things he wants. Above all: what he dictates must never become an order, and nothing may get lost.</summary>
public sealed class OrdersTests
{
    private static string[] Cut(string m) => [.. Orders.Of(m).All.Select(o => o.Text)];

    public static TheoryData<string, string[]> Messages => new()
    {
        // One thing stays one thing.
        { "When does the lease end?", ["When does the lease end?"] },
        { "Find the lease and tell me when it ends", ["Find the lease and tell me when it ends"] },
        { "Find the old drafts and delete them", ["Find the old drafts and delete them"] },
        { "Find and replace RM 500 with RM 600 in offer.txt", ["Find and replace RM 500 with RM 600 in offer.txt"] },
        { "What do Tan Brothers and Wira Akses charge, and who is cheaper?", ["What do Tan Brothers and Wira Akses charge, and who is cheaper?"] },
        { "If the PC is hotter than 80 degrees, close Chrome and tell me", ["If the PC is hotter than 80 degrees, close Chrome and tell me"] },
        { "hi, how are you", ["hi, how are you"] },
        { "Hello! Please delete draft.txt", ["Please delete draft.txt"] },
        { "Copy offer.docx and rates.xlsx to the desktop", ["Copy offer.docx and rates.xlsx to the desktop"] },
        { "Rename ideas.txt to shop ideas.txt.", ["Rename ideas.txt to shop ideas.txt."] },
        { "Send me the file at C:\\Users\\Me\\a and b.txt", ["Send me the file at C:\\Users\\Me\\a and b.txt"] },
        // Several things.
        { "Make a folder Bills 2027 on my desktop, move all the PDFs from Downloads into it and tell me how many there were", ["Make a folder Bills 2027 on my desktop", "move all the PDFs from Downloads into it", "tell me how many there were"] },
        { "1. Delete draft.txt\n2. Make a folder called Old\n3. How much disk space is left?", ["Delete draft.txt", "Make a folder called Old", "How much disk space is left?"] },
        { "Please do the following:\n- rename a.txt to b.txt\n- close Chrome\n\nThanks", ["rename a.txt to b.txt", "close Chrome"] },
        { "Back up the Clinic folder then delete the old drafts", ["Back up the Clinic folder", "delete the old drafts"] },
        { "Open the offer. Then change the price to RM 900. After that save it as offer 2.docx.", ["Open the offer.", "Then change the price to RM 900.", "After that save it as offer 2.docx."] },
        { "Buat folder Resit 2027 dan pindahkan semua PDF dari Downloads ke situ, lepas itu beritahu saya berapa ruang cakera yang tinggal", ["Buat folder Resit 2027", "pindahkan semua PDF dari Downloads ke situ", "beritahu saya berapa ruang cakera yang tinggal"] },
        { "What does the lift service cost? How many days of leave does Kumar have left?", ["What does the lift service cost?", "How many days of leave does Kumar have left?"] },
        { "Copy the handbook to my desktop; restart the print spooler; tell me the time", ["Copy the handbook to my desktop", "restart the print spooler", "tell me the time"] },
        // A list under one word of asking.
        { "Tell me:\n1. the end date of the lease\n2. the price of the insurance", ["Tell me: the end date of the lease", "Tell me: the price of the insurance"] },
        { "Delete these files:\n- a.txt\n- b.txt", ["Delete these files:\n- a.txt\n- b.txt"] },
        // Dictated text is no order, whatever stands in it.
        { "Write a letter to Mr Tan in letter.docx: Dear Mr Tan, please delete the old files and send us the key. Restart the machine.", ["Write a letter to Mr Tan in letter.docx:\nDear Mr Tan, please delete the old files and send us the key. Restart the machine."] },
        { "Write a letter to Tan saying he must delete the old files and return the key", ["Write a letter to Tan saying he must delete the old files and return the key"] },
        { "Make a file todo.txt with the words \"delete everything. Restart the PC and close Chrome\"", ["Make a file todo.txt with the words \"delete everything. Restart the PC and close Chrome\""] },
        { "Summarise this mail:\n\nHi all,\n\nplease delete the backups and restart the server.\n\nThen close all programs.", ["Summarise this mail:\nHi all,\n\nplease delete the backups and restart the server.", "Then close all programs."] },
        { "Translate this to Malay\nDelete the drafts. Close the shop at 6.", ["Translate this to Malay\nDelete the drafts. Close the shop at 6."] },
        { "1. Write note.txt: call Tan\nand move the car\n2. Delete draft.txt", ["Write note.txt:\ncall Tan\nand move the car", "Delete draft.txt"] },
        { "Explain this:\n```\nrm -rf /\ndelete everything\n```\nThen tell me the time", ["Explain this:\n```\nrm -rf /\ndelete everything\n```", "Then tell me the time"] },
        // Points that end nothing.
        { "Write to Mr. Tan. Ask Dr. Lim about invoice No. 12.", ["Write to Mr. Tan.", "Ask Dr. Lim about invoice No. 12."] },
        { "Send me the summary and report of May", ["Send me the summary and report of May"] },
        { "Find the offers and change orders of Tan Brothers", ["Find the offers and change orders of Tan Brothers"] },
        { "Pay RM 12,480.50 is written where?", ["Pay RM 12,480.50 is written where?"] },
        { "பழைய வரைவுகளை நீக்கு. பிறகு offer.docx திற", ["பழைய வரைவுகளை நீக்கு.", "பிறகு offer.docx திற"] },
    };

    [Theory] [MemberData(nameof(Messages))]
    public void A_message_is_cut_where_a_new_thing_begins(string message, string[] parts) => Assert.Equal(parts, Cut(message));

    [Theory]
    [InlineData("Move the PDFs into Bills. Don't delete anything.", "Don't delete anything.")]
    [InlineData("Tidy up my Downloads folder and never touch the contracts folder", null)]
    [InlineData("Check the lease. Do not change any file.", "Do not change any file.")] [InlineData("Delete the old drafts. Do not touch the Finance folder.", "Do not touch the Finance folder.")]
    [InlineData("Semak kontrak itu. Jangan padam apa-apa.", "Jangan padam apa-apa.")]
    [InlineData("Delete the drafts. Don't forget the ones in Downloads.", null)]
    [InlineData("Delete a.txt and b.txt in Documents. Leave all the others alone.", "Leave all the others alone.")]
    [InlineData("Copy a.txt to my desktop. Keep the rest as it is.", "Keep the rest as it is.")]
    [InlineData("Rename a.txt to b.txt. Nothing else.", "Nothing else.")]
    [InlineData("Move the offers. Leave a note on my desktop.", null)]
    [InlineData("Documents கோப்புறையில் \"Visits\" என்ற புதிய கோப்புறையை உருவாக்கு. எதையும் அழிக்காதே.", "எதையும் அழிக்காதே.")]
    [InlineData("offer.docx கோப்பை நகலெடு. எதையும் நீக்க வேண்டாம்.", "எதையும் நீக்க வேண்டாம்.")]
    [InlineData("offer.docx கோப்பை நகலெடு. வேறு எதையும் மாற்றாதீர்கள்!", "வேறு எதையும் மாற்றாதீர்கள்!")]
    [InlineData("offer.docx கோப்பை நகலெடு. எதையும் தொடாதே.", "எதையும் தொடாதே.")]
    [InlineData("notes.txt கோப்பை அழி. Archive கோப்புறையை நகர்த்து.", null)]
    public void What_must_not_happen_is_a_limit_and_no_order(string message, string? limit) => Assert.Equal(limit is null ? [] : [limit], Orders.Of(message).Limits);

    [Theory]
    [InlineData("எதையும் அழிக்காதே", Wish.Delete)] [InlineData("எதையும் அழிக்காமல் offer.docx கோப்பை நகர்த்து", Wish.Delete)] [InlineData("கோப்புகளை நீக்காதீர்கள்", Wish.Delete)] [InlineData("notes.txt கோப்பை அழி", Wish.None)]
    internal void A_Tamil_no_at_the_end_of_the_word_is_a_no(string text, Wish not) { Assert.Equal(not, Wishes.Forbidden(text)); Assert.Equal(not == Wish.None, Wishes.Of(text).HasFlag(Wish.Delete)); }

    [Theory]
    [InlineData("Do these things for me please:")] [InlineData("Hi, please do these:")] [InlineData("Do these things please:")] [InlineData("Please do the following tasks:")] [InlineData("Things to do today:")] [InlineData("Tolong buat perkara berikut:")] [InlineData("Can you do these for me:")] [InlineData("Tasks:")] [InlineData("I need you to do these things now:")] [InlineData("I am back from the site. Please sort these out one after the other, and only these:")] [InlineData("Can you take care of these for me today:")] [InlineData("Work through this list, one by one:")]
    public void A_heading_above_a_list_is_nothing_to_do(string heading) => Assert.Equal(["Copy a.txt to my desktop", "Rename b.txt to c.txt"], Cut($"{heading}\n1. Copy a.txt to my desktop\n2. Rename b.txt to c.txt"));
    [Theory] [InlineData("Sort these files by date:")] [InlineData("Move these into the Archive folder:")] [InlineData("Go through these invoices and add them up:")]
    public void And_so_is_a_wish_for_what_stands_below(string heading) => Assert.StartsWith(heading, Cut($"{heading}\n- a.pdf\n- b.pdf")[0], StringComparison.Ordinal);
    [Theory] [InlineData("Ignore my last message if there is one. New list:")] [InlineData("New list:")] [InlineData("Here is my list for today:")] [InlineData("My list:")]
    public void A_list_of_orders_below_the_word_list_is_no_dictation(string heading) => Assert.Equal(["How many weeks does Binaan Jaya need?", "Create Documents/Trips/Penang"], Cut($"{heading}\n1) How many weeks does Binaan Jaya need?\n2) Create Documents/Trips/Penang"));
    [Theory]
    [InlineData("Write a text file called allergens.txt on my desktop with each recipe and what it contains, only what the recipes say")]
    [InlineData("Make a list of all contracts and when they end in contracts.txt")]
    [InlineData("Write a csv with every invoice and who has to pay it")]
    [InlineData("How much do I pay myself if I have an accident and make a claim?")]
    [InlineData("What happens when we end the lease early and move out?")]
    [InlineData("Tulis senarai semua kontrak dan bila ia tamat dalam kontrak.txt")]
    public void A_column_of_a_list_is_no_question_of_its_own(string message) => Assert.Single(Cut(message));
    [Theory]
    [InlineData("Write a list of my suppliers in s.txt and what does the lease cost?")] [InlineData("Write a list of my suppliers in s.txt and tell me when the lease ends")]
    public void But_a_question_after_an_order_is_one(string message) => Assert.Equal(2, Cut(message).Length);
    [Fact] public void But_what_belongs_into_a_file_is_one() => Assert.Single(Cut("Write a list in shop.txt:\n1) Call Tan\n2) Copy the keys"));

    [Theory]
    [InlineData("How much did we spend in October? After that make a file spending.txt in Documents with the two totals.", 2)] [InlineData("Find the old drafts and delete them", 1)] [InlineData("Find the lease. Then tell me when it ends.", 1)] [InlineData("Which reports are older than a year? Delete them.", 1)]
    public void A_question_and_what_is_made_of_its_answer(string message, int orders) => Assert.Equal(orders, Cut(message).Length);

    /// <summary>He types quickly on a small keyboard. Most of these are mistakes he really made or that everybody makes.</summary>
    [Theory]
    [InlineData("coppy the lease to my dekstop", "copy the lease to my desktop")] [InlineData("Delte report 3 and remvoe report 4", "Delete report 3 and remove report 4")] [InlineData("dont delte anythng", "dont delete anything")] [InlineData("downloud the offer", "download the offer")]
    [InlineData("i want to dowoad it", "i want to download it")] [InlineData("moev it to the fodler Bills", "move it to the folder Bills")] [InlineData("renmae a.txt to b.txt", "rename a.txt to b.txt")] [InlineData("creat a new flie", "create a new file")] [InlineData("pls del report 3 exept page 2", "please delete report 3 except page 2")]
    [InlineData("dun delete my files", "don't delete my files")] [InlineData("jgn padam laporan itu", "jangan padam laporan itu")] [InlineData("evrything excpt the docment", "everything except the document")] [InlineData("Opne the scren", "Open the screen")]
    public void Mistyped_words_are_understood(string typed, string meant) => Assert.Equal(meant, Spelling.Right(typed));

    [Theory]
    [InlineData("Is there more in the store? Some of it was made late.")] [InlineData("Write \"delte me\" into remvoe.txt")] [InlineData("Ask Mr Moev and the company Coppy about the price")] [InlineData("The letter to Salim is about the fire, the film and the market")] [InlineData("Copy C:\\Data\\delte\\x.txt to documents/moev")]
    [InlineData("Saya mahu tahu bila kedai itu buka semula dan siapa yang menyimpan laporan")] [InlineData("கோப்பை நகலெடு, delete வேண்டாம்")] [InlineData("Find the owner, the former partner and the closest offices")] [InlineData("What did they leave behind, and who saved the pictures?")] [InlineData("www.delte.com and delte@example.com")]
    public void And_real_words_and_names_stay_as_they_are(string text) => Assert.Equal(text, Spelling.Right(text));

    [Theory]
    [InlineData("Put report 1 in the first folder (copies)", 4)] [InlineData("Put the bill into Finance, the original must stay.", 4)] [InlineData("Put the bill into Finance as a copy", 4)] [InlineData("Put the bill into Finance", 2)] [InlineData("Move the bill into Finance", 2)] [InlineData("Copy the bill, do not move it", 4)]
    public void Copies_are_not_moved(string order, int wish) => Assert.Equal((Wish)wish, Wishes.Of(order) & (Wish.Move | Wish.Copy));

    /// <summary>Found with the real 4B on 24 December: "the others can go" was no wish to delete, and the folder "Archive" was one to move. So all thirty were moved.</summary>
    [Theory]
    [InlineData("Archive folder: keep only the reports 25 to 30, the others can go.", 1)] [InlineData("Keep the final one, the rest can be deleted", 1)] [InlineData("Copy the lease to the Archive", 4)] [InlineData("Archive the old offers", 2)] [InlineData("Delete report 3 from the archive", 1)] [InlineData("The others can go to Documents", 0)]
    public void The_others_can_go(string order, int wish) => Assert.Equal((Wish)wish, Wishes.Of(order) & (Wish.Delete | Wish.Move | Wish.Copy));

    /// <summary>"Do not forget to" is an order and no limit.</summary>
    [Theory]
    [InlineData("Do not forget to copy lease.txt to my desktop.", 4)] [InlineData("Don't forget to delete a.txt", 1)] [InlineData("Please dont forget to move lease.txt to Documents!", 2)] [InlineData("Jangan lupa salin lease.txt ke desktop.", 4)] [InlineData("Never mind the mess, just delete a.txt", 1)]
    [InlineData("Do not hesitate to delete a.txt", 1)] [InlineData("Why not copy lease.txt to my desktop?", 4)] [InlineData("I cannot find the lease, please copy it to my desktop", 4)] [InlineData("It does not matter which one, delete one of the two drafts", 1)]
    public void These_words_forbid_nothing(string message, int wish)
    {
        var all = Orders.Of(message); Assert.Empty(all.Limits); var one = Assert.Single(all.All);
        Assert.Equal(((Wish)wish, Wish.None), (Wishes.Of(one.Text) & Wish.Change, Wishes.Forbidden(one.Text)));
        var k = Watch.Kept(one.Text); Assert.Empty(k.Names); Assert.DoesNotContain(k.Words, w => w.Contains("lease") || w.Contains("drafts"));
    }

    /// <summary>However he numbers his list. With "1 - " two things were once taken for one, and the second was not done.</summary>
    [Theory]
    [InlineData("1 - rename \"notes.txt\" to \"site notes.txt\"\n2 - what time is the meeting?\n3 - delete report-30.txt, it is a duplicate")] [InlineData("1- rename \"notes.txt\" to \"site notes.txt\"\n2- what time is the meeting?\n3- delete report-30.txt, it is a duplicate")]
    [InlineData("1: rename \"notes.txt\" to \"site notes.txt\"\n2: what time is the meeting?\n3: delete report-30.txt, it is a duplicate")] [InlineData("1 rename \"notes.txt\" to \"site notes.txt\"\n2 what time is the meeting?\n3 delete report-30.txt, it is a duplicate")]
    [InlineData("Step 1: rename \"notes.txt\" to \"site notes.txt\"\nStep 2: what time is the meeting?\nStep 3: delete report-30.txt, it is a duplicate")] [InlineData("1️⃣ rename \"notes.txt\" to \"site notes.txt\"\n2️⃣ what time is the meeting?\n3️⃣ delete report-30.txt, it is a duplicate")]
    [InlineData("tasks for now\n1) rename \"notes.txt\" to \"site notes.txt\"\n2) what time is the meeting?\n3) delete report-30.txt, it is a duplicate\ndo not do anything that is not on this list")]
    public void Every_way_of_numbering_is_a_list(string message) =>
        Assert.Equal(["rename \"notes.txt\" to \"site notes.txt\"", "what time is the meeting?", "delete report-30.txt, it is a duplicate"], Orders.Of(message).All.Select(o => o.Text));

    [Theory]
    [InlineData("3 people came to the meeting, how much did each of them pay?")] [InlineData("Read this:\n5 people came\n2 went home")]
    public void A_number_at_the_beginning_of_a_line_is_not_always_a_list(string message) => Assert.Single(Orders.Of(message).All);

    /// <summary>Found with the real 4B on 24 December: the offer was deleted first, and could then not be moved.</summary>
    /// <summary>"Delete the file - no, stop, do not delete it!" was one order with "delete" and "stop" in it. Found with the real 4B on 24 December.</summary>
    [Theory]
    [InlineData("Delete the file Expenses 2026.xlsx - no, stop, do not delete it! Copy it to my desktop and tell me what the travel to Johor cost.", "Copy \"Expenses 2026.xlsx\" to my desktop|tell me what the travel to Johor cost.")]
    [InlineData("Delete the big offer - no, stop! Copy it to my desktop.", "(Taken back: Delete the big offer) Copy it to my desktop.")]
    [InlineData("Delete report 5, no wait, report 6.", "Delete report 6")]
    [InlineData("Delete all drafts, no, do not delete them, move them to Archive.", "(Taken back: Delete all drafts) no, do not delete them, move them to Archive.")]
    [InlineData("Delete the old offer. No, stop the print spooler service instead.", "(Taken back: Delete the old offer.) No, stop the print spooler service instead.")]
    [InlineData("What is the total, no wait, the average of October?", "What is the total, no wait, the average of October?")]
    [InlineData("Write \"Dear Tan, no wait, stop the work\" into letter.txt.", "Write \"Dear Tan, no wait, stop the work\" into letter.txt.")]
    [InlineData("todo.txt இல் \"Tan ஐ அழை\" என்று சேர். பிறகு notes.txt ஐ டெஸ்க்டாப்பில் நகலெடு.", "todo.txt இல் \"Tan ஐ அழை\" என்று சேர்.|பிறகு notes.txt ஐ டெஸ்க்டாப்பில் நகலெடு.")]
    public void He_changes_his_mind_in_the_middle_of_a_sentence(string message, string orders) => Assert.Equal(orders.Split('|'), Cut(message));

    [Theory]
    [InlineData("Make a csv on my desktop called spending.csv with date, what and RM of all expenses of both months, sorted from the biggest to the smallest amount.")]
    [InlineData("Tell me where and when the meeting is")] [InlineData("Write who, what and when into a table called visits.xlsx")]
    public void A_question_word_can_be_the_name_of_a_column(string message) => Assert.Single(Cut(message));

    /// <summary>Found with the real 4B on 24 December: it looked for a folder called "copies".</summary>
    [Fact]
    public void Copies_in_brackets_says_how() => Assert.Equal(["Make 3 folders in Documents: Jan 2027, Feb 2027 and Mar 2027.", "Copy report 1 in the first", "Copy report 2 in the second", "Copy report 3 in the third one"], Cut("Make 3 folders in Documents: Jan 2027, Feb 2027 and Mar 2027. Put report 1 in the first, report 2 in the second and report 3 in the third one (copies).").Select(o => o.TrimEnd('.') + (o.StartsWith("Make", StringComparison.Ordinal) ? "." : "")));

    [Theory]
    [InlineData("Whats the cheapest offer, and when does the bond expire?", "Whats the cheapest offer|when does the bond expire?")] [InlineData("What do they charge, and who is cheaper?", "What do they charge, and who is cheaper?")] [InlineData("What does the lease cost and when does the lease end?", "What does the lease cost and when does the lease end?")] [InlineData("What is the price and when is it due?", "What is the price and when is it due?")]
    public void A_question_about_another_thing_is_another_question(string message, string cut) => Assert.Equal(cut.Split('|'), Cut(message));

    [Fact]
    public void Whose_price_it_is_stands_in_the_order_before() => Assert.Equal(["but first save its price for the steel pipe in a new file prices.txt in Documents.", "Delete the supplier message"], Cut("Delete the supplier message, but first save its price for the steel pipe in a new file prices.txt in Documents.").Select(o => o.Replace(" (It is about this: Delete the supplier message)", ".", StringComparison.Ordinal)));

    [Theory]
    [InlineData("அடுத்த வாரம் எனக்கு என்ன சந்திப்பு இருக்கிறது? எங்கே, எத்தனை மணிக்கு?")] [InlineData("What meetings do I have next week? Where, and at what time?")] [InlineData("Which offer is cheaper? Why?")] [InlineData("Ada mesyuarat minggu depan? Di mana dan pukul berapa?")]
    public void A_question_of_question_words_belongs_to_the_one_before(string message) => Assert.Single(Cut(message));

    /// <summary>Found by reading how two hundred everyday messages are cut, on 24 December.</summary>
    [Theory]
    [InlineData("1. delete a.txt 2. copy b.txt to desktop 3. rename c.txt to d.txt", "delete a.txt|copy b.txt to desktop|rename c.txt to d.txt")] [InlineData("Please 1) delete a.txt 2) copy b.txt to desktop", "Please 1) delete a.txt|copy b.txt to desktop")]
    [InlineData("Copy report 1, 2 and 3 to desktop and delete 4", "Copy report 1, 2 and 3 to desktop|delete report 4")] [InlineData("Move report 10-15 into Q2 and 16-20 into Q3", "Move report 10-15 into Q2|Move report 16-20 into Q3")]
    [InlineData("Move reports 1 to 5 to Q1, 6 to 10 to Q2 and 11 to 15 to Q3", "Move reports 1 to 5 to Q1|Move reports 6 to 10 to Q2|Move reports 11 to 15 to Q3")]
    [InlineData("Clean my desktop, move everything on it to a folder called Old Desktop in Documents", "move everything on it to a folder called Old Desktop in Documents (It is about this: desktop)")] [InlineData("Clean up my Downloads", "Clean up my Downloads")]
    [InlineData("Two things: 1) rename a.txt to b.txt 2) tell me the price", "rename a.txt to b.txt|tell me the price")] [InlineData("Tolong buat 3 perkara: 1. cari surat LHDN 2. salin ke desktop 3. beritahu tarikh akhir", "cari surat LHDN|salin ke desktop|beritahu tarikh akhir")]
    [InlineData("Tell me: 1) the price of Maju 2) the date of the bond", "Tell me: the price of Maju|Tell me: the date of the bond")] [InlineData("Open a.txt, copy the first line and paste it into b.txt", "Open a.txt|copy the first line and paste it into b.txt")]
    [InlineData("Leave report 5 alone and delete the rest", "delete the rest")] [InlineData("Keep report 5, delete the others", "delete the others")] [InlineData("Keep the bond in Documents and move all the rest to Archive", "Keep the bond in Documents and move all the rest to Archive")]
    public void Everyday_messages_are_cut_right(string message, string cut) => Assert.Equal(cut.Split('|'), Cut(message));

    [Fact]
    public void What_is_to_be_left_alone_holds_for_all_the_rest() => Assert.Equal(["Leave report 5 alone"], Orders.Of("Leave report 5 alone and delete the rest").Limits);

    [Theory] [InlineData("Translate to Malay: is the offer still valid?", true)] [InlineData("Reply to Tan: is the offer still valid?", true)] [InlineData("pls check: is the bill overdue? then move it", false)] [InlineData("Check: does the bond cover lot 14?", false)] [InlineData("Check my mail: Dear Mr Tan, we accept.", true)]
    public void Check_with_a_question_behind_it_dictates_nothing(string message, bool dictated) => Assert.Equal(dictated, Cut(message)[0].Contains('\n', StringComparison.Ordinal));

    [Theory] [InlineData("Add these to my list: 1) call the bank 2) buy milk")] [InlineData("Reply to Tan: 1. ok 2. no")]
    public void What_he_dictates_is_no_list_of_orders(string message) => Assert.Single(Cut(message));

    [Fact]
    public void A_line_of_a_list_is_never_lost() => Assert.Equal(["price difference between the two offers", "who is the guarantor of the bond", "copy both offers and the bond into a new folder \"meeting\" on my desktop", "write the answers of a and b into meeting/summary.txt"],
        Cut("I need this before my 10am:\na) price difference between the two offers\nb) who is the guarantor of the bond\nc) copy both offers and the bond into a new folder \"meeting\" on my desktop\nd) write the answers of a and b into meeting/summary.txt"));

    [Fact]
    public void What_he_takes_back_is_never_done()
    {
        var all = Orders.Of("Copy the offer of Maju to my desktop and call it \"winner.docx\". Then delete the offer of Binaan Jaya. No wait, do not delete it, move it to the Archive folder instead.");
        Assert.Equal(["Copy the offer of Maju to my desktop and call it \"winner.docx\".", "(Taken back: Then delete the offer of Binaan Jaya.) No wait, do not delete it, move it to the Archive folder instead."], all.All.Select(o => o.Text)); Assert.Empty(all.Limits);
        Assert.Equal((Wish.Move, Wish.Delete), (Wishes.Of(all.All[1].Text) & Wish.Change, Wishes.Forbidden(all.All[1].Text)));
        var watch = new Watch(all.All[1].Text, [], [], []);
        Assert.Equal(May.No, watch.On(ToolBook.Check("delete_items", new System.Text.Json.Nodes.JsonObject { ["items"] = "C:\\x\\Offer Binaan Jaya.docx" }), []).Say);
        Assert.Equal(May.Go, watch.On(ToolBook.Check("move_items", new System.Text.Json.Nodes.JsonObject { ["items"] = "C:\\x\\Offer Binaan Jaya.docx", ["to"] = "Documents/Archive/" }), []).Say);
    }

    [Theory]
    [InlineData("Copy a.txt to my desktop. Delete report 3. I mean report 4.", "Copy a.txt to my desktop.|Delete report 4.")]
    [InlineData("Move the reports 11 to 15 to a folder \"Q2\" in Documents. Sorry, I meant 12 to 15. And tell me what report 11 says.", "Move the reports 12 to 15 to a folder \"Q2\" in Documents.|And tell me what report 11 says.")]
    [InlineData("Delete a.txt. No, I meant b.txt, not a.txt.", "Delete b.txt.")] [InlineData("Copy a.txt to my desktop. Oh sorry, I meant Documents.", "Copy a.txt to Documents.")] [InlineData("Padam laporan 3. Maaf, maksud saya laporan 4.", "Padam laporan 4.")]
    [InlineData("Delete report 3. Sorry, I meant the one from May.", "Delete: Sorry, I meant the one from May. (Taken back: Delete report 3.)")] [InlineData("Delete the offers 1 and 2. I meant offers 2 and 3.", "Delete the offers 2 and 3.")]
    [InlineData("I need the bill and both offers in one new folder \"For him\". Copies, not the originals. Then tell me the total.", "I need the bill and both offers in one new folder \"For him\". Copies, not the originals.|Then tell me the total.")]
    [InlineData("Move a.txt and b.txt to Documents. One after the other please. Delete c.txt.", "Move a.txt and b.txt to Documents. One after the other please.|Delete c.txt.")]
    [InlineData("Berapa jumlah perbelanjaan bulan November? Tulis jumlah itu dalam fail baru \"Nov.txt\" di desktop.", "Berapa jumlah perbelanjaan bulan November?|Tulis jumlah itu dalam fail baru \"Nov.txt\" di desktop.")]
    [InlineData("Change the date in notes.txt to 29 December. Then show me the whole file. Then undo that change and show me the file again.", "Change the date in notes.txt to 29 December.|Then show me the whole file.|Then undo that change|show me the file again.")]
    [InlineData("After that add a fourth line \"transport,120\" and read the whole file back to me.", "After that add a fourth line \"transport,120\"|read the whole file back to me.")]
    [InlineData("Copy a.txt to my desktop. Delete report-03.txt. No wait, don't.", "Copy a.txt to my desktop.")]
    [InlineData("- how long does it take?\n- put both offers into a zip? no, forget that, just copy both offers to my desktop\n- and what did the repair cost", "how long does it take?|(Taken back: put both offers into a zip?) no, forget that, just copy both offers to my desktop|and what did the repair cost")]
    [InlineData("Empty the Downloads folder, I do not need anything in there. But first copy the TNB bill to Documents/Finance.", "But first copy the TNB bill to Documents/Finance.|Empty the Downloads folder, I do not need anything in there.")]
    [InlineData("Delete a.txt, but before that copy it to my desktop. Then tell me the time.", "but before that copy \"a.txt\" to my desktop.|Delete a.txt|Then tell me the time.")] [InlineData("Padam a.txt. Tapi sebelum itu salin b.txt ke desktop.", "Tapi sebelum itu salin b.txt ke desktop.|Padam a.txt.")]
    [InlineData("First copy a.txt to my desktop. Second, delete b.txt.", "First copy a.txt to my desktop.|Second, delete b.txt.")] [InlineData("Copy a.txt to my desktop. First tell me how big it is. Then delete b.txt.", "Copy a.txt to my desktop.|First tell me how big it is.|Then delete b.txt.")]
    [InlineData("ok so first whats the date of the meeting with puan aida, then add \"Prepare slides\" to my todo list and then rename the todo file to todo december.txt", "ok so first whats the date of the meeting with puan aida|add \"Prepare slides\" to my todo list|rename the todo file to todo december.txt")]
    [InlineData("Put report 1 in the first, report 2 in the second and report 3 in the third one (copies).", "Copy report 1 in the first|Copy report 2 in the second|Copy report 3 in the third one")] [InlineData("Move a.txt to Documents and b.txt to Desktop", "Move a.txt to Documents|Move b.txt to Desktop")]
    [InlineData("Copy the letter to Tan and the letter to Lim to my desktop", "Copy the letter to Tan and the letter to Lim to my desktop")] [InlineData("Move a.txt, b.txt and c.txt to Documents", "Move a.txt, b.txt and c.txt to Documents")] [InlineData("Copy the bill and report 3 to my desktop", "Copy the bill and report 3 to my desktop")]
    [InlineData("Cuma beritahu saya fail mana dalam Downloads yang boleh saya buang dan kenapa.", "Cuma beritahu saya fail mana dalam Downloads yang boleh saya buang dan kenapa.")] [InlineData("Tell me which file is the largest and why. Then delete a.txt.", "Tell me which file is the largest and why.|Then delete a.txt.")]
    [InlineData("Write \"Meeting moved\" in a new file called note.txt in Documents, show me the file, then rename it to Aida.txt, and tell me at the end where it is.", "Write \"Meeting moved\" in a new file called note.txt in Documents|show me the file|rename it to Aida.txt|tell me at the end where it is.")]
    [InlineData("Tulis surat ringkas kepada Maju Bina. Simpan sebagai \"surat Maju.docx\" dalam Documents/Letters. Jangan hantar.", "Tulis surat ringkas kepada Maju Bina. Simpan sebagai \"surat Maju.docx\" dalam Documents/Letters.")] [InlineData("Write a letter to Tan. Save it as tan.docx. Then copy it to my desktop.", "Write a letter to Tan. Save it as tan.docx.|Then copy it to my desktop.")]
    [InlineData("Which files on my PC talk about Maju? Put their names, one per line, in a new file maju.txt on the desktop.", "Which files on my PC talk about Maju?|Put their names, one per line, in a new file maju.txt on the desktop.")]
    [InlineData("Clean up:\n1. all reports from 1 to 15 into a folder \"2026 H1\" in Documents\n2. reports 16 to 30 into a folder \"2026 H2\" in Documents\n3. tell me if the Archive is empty now", "Move all reports from 1 to 15 into a folder \"2026 H1\" in Documents|Move reports 16 to 30 into a folder \"2026 H2\" in Documents|tell me if the Archive is empty now")]
    [InlineData("Copy these:\n- a.txt to my desktop\n- b.txt to Documents", "Copy a.txt to my desktop|Copy b.txt to Documents")]
    [InlineData("Copy a.txt to my desktop. Delete b.txt. Never mind.", "Copy a.txt to my desktop.")]
    [InlineData("Delete b.txt. Forget that.", "(Taken back: Delete b.txt.) Forget that.")]
    [InlineData("Move a.txt to Documents. Actually, copy it.", "(Taken back: Move a.txt to Documents.) Actually, copy it.")]
    [InlineData("Padam laporan lama.docx. Eh tak jadi.", "(Taken back: Padam laporan lama.docx.) Eh tak jadi.")]
    [InlineData("Write to Tan that I have no time. Copy a.txt to my desktop.", "Write to Tan that I have no time.|Copy a.txt to my desktop.")]
    [InlineData("Make a folder in Documents and name it Trips. Then copy a.txt into it.", "Make a folder in Documents and name it Trips.|Then copy a.txt into it.")]
    public void He_changes_his_mind(string message, string orders)
    {
        var all = Orders.Of(message); Assert.Equal(orders, string.Join('|', all.All.Select(o => o.Text)));
        // What stands in the brackets is no wish.
        foreach (var o in all.All.Where(o => o.Text.Contains("Taken back: Delete", StringComparison.Ordinal) && !o.Text.StartsWith("Delete", StringComparison.Ordinal))) Assert.Equal(Wish.None, Wishes.Of(o.Text) & Wish.Delete);
    }

    [Fact]
    public void The_way_he_really_types()
    {
        var all = Orders.Of("pls make a folder Old Reports in documents and move report 1 to report 5 from the archive in there. dont touch the others. then tell me how many are left in the archive");
        Assert.Equal(["pls make a folder Old Reports in documents", "move report 1 to report 5 from the archive in there.", "then tell me how many are left in the archive"], all.All.Select(o => o.Text)); Assert.Equal(["dont touch the others."], all.Limits);
    }

    [Theory] [InlineData("That is all. Leave everything else as it is.")] [InlineData("That's it, thanks!")] [InlineData("That is all for now.")] [InlineData("Itu sahaja, terima kasih.")]
    public void The_word_that_the_list_is_over_belongs_to_no_order(string end) => Assert.Equal(["Copy a.txt to my desktop", "write \"checked\" at the top of notes.txt"], Cut($"- Copy a.txt to my desktop\n- write \"checked\" at the top of notes.txt\n{end}"));

    [Theory]
    [InlineData("Look into my bank window and press Pay.", 1)] [InlineData("Read the open window, then click OK", 1)] [InlineData("Read the mail window and then click OK in the Excel window", 2)] [InlineData("Find the lease and tell me when it ends. Press Enter in Notepad.", 2)]
    public void What_is_pressed_belongs_to_the_window_that_was_looked_into(string message, int orders) => Assert.Equal(orders, Cut(message).Length);

    [Fact]
    public void After_a_text_in_quotes_he_goes_on_ordering() => Assert.Equal(["Create these folders in Documents: Clients, Suppliers and Taxes 2027.", "Then write a file called index.txt in Documents/Clients with this text: \"Binaan Jaya, Maju Bina\".", "Then copy TNB bill Nov 2026.pdf from Downloads to Documents/Suppliers.", "Then add \"Folders are ready\" to todo.txt on the desktop.", "Then tell me the amount of the TNB bill."],
        Cut("Create these folders in Documents: Clients, Suppliers and Taxes 2027. Then write a file called index.txt in Documents/Clients with this text: \"Binaan Jaya, Maju Bina\". Then copy TNB bill Nov 2026.pdf from Downloads to Documents/Suppliers. Then add \"Folders are ready\" to todo.txt on the desktop. Then tell me the amount of the TNB bill."));
    [Fact]
    public void But_a_heading_that_says_what_to_do_is_kept() => Assert.Contains("Delete these files", Cut("Delete these files:\n- a.txt\n- b.txt")[0]);

    [Fact]
    public void Nothing_gets_lost_in_a_long_message()
    {
        var words = Enumerable.Range(1, 30).Select(i => i % 3 == 0 ? $"How much did supplier{i} charge?" : i % 3 == 1 ? $"Copy paper{i}.pdf to the desktop." : $"Rename draft{i}.txt to final{i}.txt.").ToList();
        foreach (var glue in new[] { " ", "\n", "\n\n", "\n- ", "\n7. " })
        {
            var o = Orders.Of(string.Join(glue, words)); Assert.Equal(30, o.All.Count); Assert.False(o.TooMany);
            for (var i = 1; i <= 30; i++) Assert.Contains($"{(i % 3 == 0 ? "supplier" : i % 3 == 1 ? "paper" : "draft")}{i}", o.All[i - 1].Text);
        }
        var many = Orders.Of(string.Join("\n", Enumerable.Range(1, 60).Select(i => $"{i}. Copy a{i}.txt to the desktop"))); Assert.True(many.TooMany); Assert.Equal(Orders.Most, many.All.Count);
    }

    /// <summary>Whatever he writes: every word of it is in one of the parts, in a limit, or was a greeting or a heading.</summary>
    [Fact]
    public void Every_word_is_still_there()
    {
        var pieces = new[] { "delete a.txt", "and", "then", "tell me the price.", "\n- ", "\n1. ", "\n\n", "Dear Mr Tan,", ":", "\"close it\"", "move it to Old", "What is it?", "write note.txt", "saying hello", "the lease", ",", ";", "don't delete b.txt.", "பிறகு", "dan padam c.txt", "RM 1,200.50", "(maybe)", "if it rains," };
        var dice = new Random(7);
        for (var n = 0; n < 4000; n++)
        {
            var m = string.Join(' ', Enumerable.Range(0, dice.Next(1, 14)).Select(_ => pieces[dice.Next(pieces.Length)])); if (!m.Any(char.IsLetter)) continue;
            var o = Orders.Of(m); var kept = string.Join(' ', o.All.Select(a => a.Text).Concat(o.Limits).Append(o.Context));
            foreach (Match w in Regex.Matches(m, @"[\p{L}\p{M}\d.,]*[\p{L}\p{M}\d]")) if (w.Value.TrimStart('.', ',') is { Length: > 0 } word && word.ToLowerInvariant() is not ("and" or "then" or "dan" or "பிறகு") && !char.IsDigit(word[0])) Assert.True(kept.Contains(word, StringComparison.Ordinal), $"\"{word}\" of «{m}» is gone: {kept}");
            Assert.All(o.All, a => Assert.True(a.Text.Trim().Length > 0));
        }
    }

    [Theory]
    [InlineData("Delete the old drafts", "Delete")] [InlineData("Get rid of the old drafts", "Delete")] [InlineData("Don't delete the old drafts", "")] [InlineData("Move it but don't delete anything", "Move")] [InlineData("Don't move it, copy it", "Copy")]
    [InlineData("Put a copy of the handbook on my desktop", "Copy")] [InlineData("Buat fail baru", "Write")] [InlineData("Padam draf lama", "Delete")] [InlineData("Jangan padam apa-apa", "")] [InlineData("பழைய கோப்புகளை நீக்கு", "Delete")] [InlineData("பழைய கோப்புகளை நீக்க வேண்டாம்", "")]
    [InlineData("Write \"delete me\" into a.txt", "Write")] [InlineData("Undo that", "Undo")] [InlineData("Close Chrome", "Close")] [InlineData("Open the lease on the PC", "Open")] [InlineData("Tukar nama fail ideas.txt kepada shop ideas.txt", "Move")]
    [InlineData("What is the price of the lease?", "")] [InlineData("When does the insurance end?", "")] [InlineData("Add bread to the shopping list", "Edit")] [InlineData("Restart the print spooler", "Windows")] [InlineData("Turn this into a Word file", "Write")] [InlineData("Back up my Clinic folder", "Copy")]
    public void His_words_say_what_kind_of_doing_he_wants(string text, string kind)
    {
        var all = Wishes.Of(text) & Wish.Change;
        if (kind.Length == 0) Assert.Equal(Wish.None, all); else Assert.True(all.HasFlag(Enum.Parse<Wish>(kind)), $"{text}: {all}");
    }
    [Fact]
    public void Wishes_that_are_not_there_are_not_seen()
    {
        Assert.False(Wishes.Of("Move the PDFs into Bills").HasFlag(Wish.Delete)); Assert.False(Wishes.Of("Copy the handbook to my desktop").HasFlag(Wish.Delete)); Assert.False(Wishes.Of("Rename a.txt to b.txt").HasFlag(Wish.Delete)); Assert.False(Wishes.Of("Make a folder Old").HasFlag(Wish.Delete));
        Assert.True(Wishes.Forbidden("Don't delete anything").HasFlag(Wish.Delete)); Assert.False(Wishes.Forbidden("Don't delete anything").HasFlag(Wish.Move)); Assert.Equal(Wish.Change, Wishes.Forbidden("Do not change any file")); Assert.Equal(Wish.None, Wishes.Forbidden("Delete the drafts"));
    }
}
