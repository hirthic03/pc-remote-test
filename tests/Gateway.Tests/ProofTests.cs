using System.Globalization;

namespace PcRemote.Gateway.Tests;

/// <summary>The part that compares an answer with what was read. No model is asked here.</summary>
public sealed class ProofTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.FromHours(8));
    private static Proof Look(string answer, string file, string question = "?", bool rounded = false) => Proof.Of(answer, [new Quote("paper.docx", file, rounded)], question, Now);

    [Theory]
    // The same thing, written in another way.
    [InlineData("RM 184,500", "Price: RM184500.00")]
    [InlineData("RM 312.50", "Travel | 312.5")]
    [InlineData("15 January 2027", "valid until 15/01/2027")]
    [InlineData("15 January 2027", "valid until 2027-01-15")]
    [InlineData("15 January 2027", "valid until 15.1.2027")]
    [InlineData("January 15, 2027", "valid until 15 Jan 2027")]
    [InlineData("31 Mac 2028", "ends on 31 March 2028")]
    [InlineData("5 Ogos 2026", "5 August 2026")]
    [InlineData("28 நவம்பர் 2026", "Bill date: 28 November 2026")]
    [InlineData("5 January", "Renew before 5 January 2027")]
    [InlineData("November 2026", "Bill date: 28 November 2026")]
    [InlineData("on the 7th", "payable on the 7th of each month")]
    [InlineData("7hb", "payable on the 7th of each month")]
    [InlineData("3 months", "three months' written notice")]
    [InlineData("3 bulan", "three months' written notice")]
    [InlineData("50%", "Deposit: 50 percent")]
    [InlineData("6%", "Tax | 0.06")]
    [InlineData("RM 3.2 million", "RM 3,200,000.00")]
    [InlineData("3:30 pm", "Meeting at 15:30")]
    [InlineData("3 petang", "Meeting at 3.00 pm")]
    [InlineData("9 am", "Open from 9:00")]
    [InlineData("DN150", "steel pipe DN 150")]
    [InlineData("SC-1041", "Klinik | SC-1041 | 2380")]
    [InlineData("invoice INV-2026-118", "No. INV-2026-118")]
    [InlineData("012-555 0199", "call Mr Leong 012-555 0199")]
    [InlineData("3 to 5 days", "3-5 days")]
    [InlineData("**RM 88.40**", "RM 88.40 a metre")]
    [InlineData("version 2.7.1", "Version 2.7.1")]
    [InlineData("Lot 14", "Taman Seri, lot 14")]
    [InlineData("16 days", "Kumar 16 Mei Ling 4")]
    [InlineData("16 days", "Leave: Kumar 16 May Lee 4")]
    [InlineData("16 May", "Paid on 16 May")]
    [InlineData("16 May 2027", "Paid on 16 Mei 2027")]
    public void The_same_in_other_words_is_found(string answer, string file)
    {
        var p = Look(answer, file);
        Assert.Empty(p.Missing);
        Assert.True(p.Found > 0);
        Assert.Contains(file, p.Lines[0].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("RM 184,500.00", "RM 184,600.00", "RM 184,500.00")]
    [InlineData("RM 184,500", "RM 18,450.00", "RM 184,500")]
    [InlineData("RM 412", "RM 412.60", "RM 412")]
    [InlineData("RM5000", "RM 500", "RM5000")]
    [InlineData("15 January 2027", "15 January 2026", "15 January 2027")]
    [InlineData("15 January 2027", "16 January 2027", "15 January 2027")]
    [InlineData("1 May 2027", "5 January 2027", "1 May 2027")]
    [InlineData("3:30 pm", "Meeting at 03:30 am", "3:30 pm")]
    [InlineData("SC-1041", "SC-1047", "SC-1041")]
    [InlineData("DN150", "DN100", "DN150")]
    [InlineData("012-555 0198", "012-555 0199", "0198")]
    [InlineData("4 months", "three months", "4")]
    [InlineData("60%", "50 percent", "60")]
    public void Something_else_is_not(string answer, string file, string missing) => Assert.Equal([missing], Look(answer, file).Missing);

    [Fact]
    public void His_own_words_todays_date_and_a_counted_list_need_no_proof()
    {
        Assert.Empty(Look("I changed 5 January to 10 January.", "x", "change \"5 January\" to \"10 January\"").Missing);
        Assert.Empty(Look("Today is Wednesday, 23 December 2026.", "x").Missing);
        Assert.Empty(Look("You have 3 offers.", "1. a.docx (x)\n2. b.docx (x)\n3. c.docx (x)").Missing);
        Assert.Equal(["4"], Look("You have 4 offers.", "1. a.docx (x)\n2. b.docx (x)\n3. c.docx (x)").Missing);
        // The numbers of a list in the answer are no facts.
        Assert.Empty(Look("1. Milk\n2. Rice\n3. Eggs", "milk\nrice\neggs").Missing);
    }

    [Fact]
    public void A_date_never_runs_over_the_end_of_a_line()
    {
        Assert.Equal(["16", "4"], FactReader.Of("Kumar | 16\nMei Ling | 4").Select(f => f.Value));
        Assert.Equal("number number", string.Join(' ', FactReader.Of("lot 3\nMarch").Concat(FactReader.Of("May\n2027")).Select(f => f.Kind)));
    }

    [Fact]
    public void A_wrong_day_of_the_week_is_seen()
    {
        Assert.Empty(Look("Friday, 15 January 2027", "15 January 2027").Missing);
        Assert.Equal(["15 January 2027 (it is a Friday)"], Look("Monday, 15 January 2027", "15 January 2027").Missing);
        Assert.Equal(["15 Januari 2027 (it is a Friday)"], Look("Isnin, 15 Januari 2027", "15 January 2027").Missing);
    }

    [Fact]
    public void A_meter_may_be_rounded_and_a_paper_may_not()
    {
        Assert.Empty(Look("About 63 percent", "Processor: 63.4 percent busy.", rounded: true).Missing);
        Assert.Equal(["64"], Look("About 64 percent", "Processor: 63.4 percent busy.", rounded: true).Missing);
        Assert.Equal(["63"], Look("About 63 percent", "Discount: 63.4 percent").Missing);
    }

    [Fact]
    public void A_row_of_a_table_is_shown_with_its_headings()
    {
        const string sheet = "[Sheet Owe]\n1: Customer | Invoice | RM | Due\n2: Klinik Damai | SC-1041 | 2380 | 2026-12-05\n3: Bengkel Jaya | SC-1050 | 4420 | 2026-11-30";
        Assert.Equal(["Customer | Invoice | RM | Due\nBengkel Jaya | SC-1050 | 4420 | 2026-11-30"], Look("Bengkel Jaya owes RM 4,420, due 30 November 2026.", sheet).Lines.Select(l => l.Text));
        Assert.Equal(["Pipe | 88.4"], Look("RM 88.40", "Pipe | 88.4\nSand | 45").Lines.Select(l => l.Text));
    }

    [Fact]
    public void The_line_beside_the_right_name_is_chosen()
    {
        var p = Look("Kumar has taken 16 days.", "16 people work here.\nKumar: 16 days taken\nAisyah: 9 days taken", "How many days did Kumar take?");
        Assert.Equal("Kumar: 16 days taken", p.Lines[0].Text);
    }

    [Fact]
    public void A_long_line_is_cut_around_the_fact_and_never_changed()
    {
        var line = string.Concat(Enumerable.Repeat("many words before it ", 40)) + "the price is RM 7,777.00 in all " + string.Concat(Enumerable.Repeat("and many words after it ", 40)).Trim();
        var shown = Assert.Single(Look("RM 7,777", line).Lines).Text;
        Assert.Contains("the price is RM 7,777.00 in all", shown, StringComparison.Ordinal);
        Assert.InRange(shown.Length, 100, 250);
        Assert.Contains(shown.Trim('…', ' '), line, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_number_the_closest_lines_are_shown()
    {
        var p = Look("The guarantor is Bank Contoh Berhad.", "PERFORMANCE BOND\nGuarantor: Bank Contoh Berhad\nContractor: Kota Emas Builders", "Who is the guarantor on the bond?");
        Assert.Equal((0, "Guarantor: Bank Contoh Berhad"), (p.Found, p.Lines[0].Text));
    }

    [Fact]
    public void Nothing_odd_makes_it_fall_over()
    {
        foreach (var odd in new[] { "", "   ", "99999999999999999999999999999999999999999999.99%", "31 February 2027", "Monday, 31 February 2027", "0/0/0", "25:99", "1-2-3-4-5", "|||", "-", "..", "٣٤", "RM", "12 million million", "0000", "0.0", new string('9', 5000), string.Concat(Enumerable.Repeat("1,", 3000)) })
        {
            _ = Look(odd, odd, odd, rounded: true);
            _ = Look(odd, "RM 5", odd);
        }
    }

    [Fact]
    public void A_large_file_is_compared_quickly()
    {
        var file = string.Join('\n', Enumerable.Range(1, 4000).Select(i => $"{i}: Customer {i} | SC-{i} | {i * 7}.50 | 2026-11-{(i % 28) + 1:00}"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Empty(Look("Customer 3999 owes RM 27,993.50.", file).Missing);
        Assert.InRange(watch.ElapsedMilliseconds, 0, 4000);
    }

    [Theory]
    [InlineData("184,500.00 - 171,200.00", "13300")]
    [InlineData("4500 * 12 / 100", "540")]
    [InlineData("(3150 + 88.40) * 12", "38860.8")]
    [InlineData("18350 * 17.5%", "3211.25")]
    [InlineData("0.1 + 0.2", "0.3")]
    [InlineData("10 - 2 - 3", "5")]
    [InlineData("100 / 10 / 5", "2")]
    [InlineData("2 + 3 * 4", "14")]
    [InlineData("-5 + 8", "3")]
    [InlineData("((((1+1))))", "2")]
    public void Sums_are_exact(string sum, string result) => Assert.Equal(decimal.Parse(result, CultureInfo.InvariantCulture), Calculator.Work(sum));

    [Theory]
    [InlineData("none")] [InlineData("")] [InlineData("4500")] [InlineData("1 / 0")] [InlineData("5 +")] [InlineData("(5 + 3")] [InlineData("5 5 + 1")] [InlineData("1..2 + 1")] [InlineData("99999999999999999999999 * 99999999999999999999999")] [InlineData("+")] [InlineData("a + b")]
    public void What_is_no_sum_gives_nothing(string sum) => Assert.Null(Calculator.Work(sum));

    [Fact]
    public void A_sum_that_goes_too_deep_ends()
    {
        Assert.Null(Calculator.Work(new string('(', 5000) + "1+1" + new string(')', 5000)));
        Assert.Null(Calculator.Work(new string('-', 5000) + "1+1"));
        Assert.Equal(2, Calculator.Work("1+1"));
    }

    [Fact]
    public void The_line_that_is_shown_is_the_one_that_proves_it()
    {
        Quote file = new("leave.xlsx", "Documents/leave.xlsx (16 KB, 23 Dec 2026 09:19), the whole file:\nKumar | 16 | 0\nAisyah | 4 | 1\nPay by 27 December 2026"),
            search = new("Looking inside files for cuti: nothing found", "No file holds \"cuti\". 16 files were looked into.", Shown: false),
            order = new(Proof.WorkedOut, "the smallest first: Aisyah: 4; Kumar: 16"), day = new(Proof.WorkedOut, "Sunday, 27 December 2026 is 4 days from today.", Result: true);
        string[] Lines(string answer, params Quote[] read) => [.. Proof.Of(answer, read, "?", Now).Lines.Select(l => l.Text)];
        Assert.Equal(["Kumar | 16 | 0"], Lines("Kumar took 16 days.", search, order, file));
        // "In 4 days" is what the calendar says, and not the 4 of somebody else.
        Assert.Equal([day.Text], Lines("It is due in 4 days.", file, order, day));
        Assert.Contains("Pay by 27 December 2026", Lines("Pay by 27 December 2026, in 4 days.", file, order, day));
        // The line with the name of the file is no answer to anything but a question about the file.
        Assert.Equal(["Documents/leave.xlsx (16 KB, 23 Dec 2026 09:19), the whole file:"], Lines("It was changed at 09:19.", file));
        Assert.DoesNotContain(Proof.Of("The leave of all documents.", [file], "Whose leave is in the documents?", Now).Lines, l => l.Text.Contains("whole file", StringComparison.Ordinal));
        // What only tells how a search went is never shown.
        Assert.Empty(Lines("I looked into 16 files.", search));
    }

    [Theory]
    [InlineData("Which customers owe us more than RM 2,000?", "You owe RM 2,380 to Klinik Damai and RM 4,420 to Bengkel Jaya.", true)]
    [InlineData("Which customers owe us more than RM 2,000?", "Klinik Damai owes you RM 2,380 and Bengkel Jaya owes you RM 4,420.", false)]
    [InlineData("Which customer owes us the most?", "Bengkel Jaya owes the most, with RM 4420.", false)]
    [InlineData("How much does Klinik Damai owe?", "You owe Klinik Damai RM 2,380.", true)]
    [InlineData("How much does Klinik Damai owe?", "Klinik Damai owes RM 2,380.", false)]
    [InlineData("How much do we owe Celcom?", "Celcom owes you RM 268.00.", true)]
    [InlineData("How much do we owe Celcom?", "You owe Celcom RM 268.00.", false)]
    [InlineData("How much must we pay Celcom?", "You must pay Celcom RM 268.00.", false)]
    [InlineData("How fast must the lift company come when the lift is stuck?", "You must call the lift company within 45 minutes if the lift is stuck.", true)]
    [InlineData("How fast must the lift company come when the lift is stuck?", "The lift company must come within 45 minutes.", false)]
    [InlineData("From which day on does an employee need a sick note?", "You need a sick note starting from the second day.", true)]
    [InlineData("From which day on does an employee need a sick note?", "An employee needs a sick note from the second day on.", false)]
    [InlineData("How much notice must be given to end the tenancy?", "You must give three months' written notice.", false)]
    [InlineData("When must the Celcom bill be paid and how much is it?", "You must pay the Celcom bill by 27 December 2026.", false)]
    [InlineData("What documents do we need for the tender?", "You need the form and the bond.", false)]
    [InlineData("What does our company need for the tender?", "You need the form and the bond.", false)]
    [InlineData("When do I have to pay the rent?", "You have to pay it on the 7th.", false)]
    [InlineData("How many hours did Aisyah work in October and November together?", "You worked 78 hours in October and November.", true)]
    [InlineData("How many hours did Aisyah work in October and November together?", "Aisyah worked 78 hours in October and November.", false)]
    [InlineData("Berapa hari cuti Kumar?", "Anda ambil 16 hari cuti.", true)]
    [InlineData("How many days in December did I work?", "You worked 20 days.", false)]
    [InlineData("What is in Documents?", "You have 13 items there.", false)]
    [InlineData("Berapa Klinik Damai hutang kita?", "Anda berhutang RM 2,380 kepada Klinik Damai.", true)]
    [InlineData("Berapa Klinik Damai hutang kita?", "Klinik Damai berhutang RM 2,380 kepada anda.", false)]
    [InlineData("Where is the shop lot?", "You can find it at 12G, Jalan Mawar 3.", false)]
    public void An_answer_that_turns_it_round_is_found_out(string question, string answer, bool turned) => Assert.Equal(turned, Roles.Fault(question, answer) is not null);
}
