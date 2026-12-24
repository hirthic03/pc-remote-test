using System.Text.Json.Nodes;

namespace PcRemote.Gateway.Tests;

/// <summary>What code works out beside the model: the last day of an agreement, what is paid and what is open, a discount with its condition, and which of two papers holds now. Out of the wrong answers of 24 December 2026.</summary>
public sealed class WorkedOutTests
{
    [Theory]
    [InlineData("The agreement starts on 1 March 2026 and runs for 12 months.", "28 February 2027")]
    [InlineData("This contract begins on 15 January 2026 and is valid for 2 years.", "14 January 2028")]
    [InlineData("Effective 1 April 2026, it shall remain in force for a period of 6 months.", "30 September 2026")]
    [InlineData("Perjanjian ini bermula pada 1 Mac 2026 dan sah selama 12 bulan.", "28 February 2027")]
    [InlineData("The rental started on 31 August 2026 and lasts for 10 days", "9 September 2026")]
    [InlineData("The offer is valid for 60 days from 1 December 2026.", "30 January 2027")]
    public void The_last_day_is_worked_out(string text, string end) => Assert.Contains(end, Assert.Single(Terms.Facts([("a.docx", text)])), StringComparison.Ordinal);

    [Theory]
    [InlineData("The meeting starts on 1 March 2026 at 9:00 and we run for 12 months already behind.")]
    [InlineData("It starts on 1 March 2026. Notice: 2 months.")]
    [InlineData("He started on 1 March 2026 and is paid for 3 weeks")]
    public void No_last_day_out_of_something_else(string text) => Assert.DoesNotContain(Terms.Facts([("a.docx", text)]), f => f.Contains(" on end on ", StringComparison.Ordinal) && !text.Contains("is paid", StringComparison.Ordinal));

    private const string Invoices = "[sheet Invoices]\n1: No | Client | RM | Date | Due | Paid\n2: INV-0131 | Perdana Holdings | 7020 | 2026-09-01 | 2026-09-30 | yes\n3: INV-0135 | Perdana Holdings | 7020 | 2026-10-01 | 2026-10-31 | yes\n4: INV-0137 | Tasik Resort | 11250 | 2026-10-08 | 2026-11-07 | yes\n5: INV-0139 | Greenfield Farm | 3480 | 2026-10-16 | 2026-11-15 | no\n6: INV-0142 | Perdana Holdings | 7020 | 2026-11-02 | 2026-12-01 | yes\n7: INV-0147 | Perdana Holdings | 7020 | 2026-12-01 | 2026-12-31 | no\n8: INV-0148 | Lotus Hotel | 2100 | 2026-12-11 | 2027-01-10 | no";

    [Theory]
    [InlineData("How much did Perdana Holdings pay us this year according to the invoice list?", "21,060", "28,080")]
    [InlineData("How much has Perdana paid so far?", "21,060", "28,080")]
    [InlineData("How much money is still open in total?", "12,600", "44,910")]
    [InlineData("How much does Perdana still owe us?", "7,020", "28,080")]
    [InlineData("What is the total amount that has not been paid yet?", "12,600", "44,910")]
    [InlineData("Berapa jumlah yang belum dibayar?", "12,600", "44,910")]
    [InlineData("How much in total have we received?", "32,310", "44,910")]
    public void Paid_and_open_are_kept_apart(string question, string right, string wrong)
    {
        var facts = Sums.Facts([("Invoice list.xlsx", Invoices)], question);
        Assert.Contains(facts, f => f.EndsWith("= " + right, StringComparison.Ordinal));
        Assert.NotNull(Sums.Fault(facts, $"It is RM {wrong}."));
        Assert.Null(Sums.Fault(facts, $"It is RM {right}."));
    }

    [Theory]
    [InlineData("What do all invoices come to together, paid or not?")]
    [InlineData("How many invoices are not paid?")]
    [InlineData("How much did Perdana pay in November?")]
    public void When_it_is_not_clear_both_are_given(string question)
    {
        var facts = Sums.Facts([("Invoice list.xlsx", Invoices)], question);
        Assert.Contains(facts, f => f.Contains(", paid, ", StringComparison.Ordinal) || f.Contains("\" paid, ", StringComparison.Ordinal)); Assert.Contains(facts, f => f.Contains("not paid yet", StringComparison.Ordinal));
        Assert.DoesNotContain(facts, f => f.StartsWith("The sum that he asks for, paid", StringComparison.Ordinal) || f.StartsWith("The sum that he asks for, not", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_years_in_one_list()
    {
        var two = Invoices + "\n9: INV-0099 | Perdana Holdings | 1000 | 2025-12-01 | 2025-12-31 | yes";
        Assert.Contains(Sums.Facts([("Invoice list.xlsx", two)], "How much did Perdana pay in 2026?"), f => f.EndsWith("= 21,060", StringComparison.Ordinal));
        Assert.Contains(Sums.Facts([("Invoice list.xlsx", two)], "How much did Perdana pay in 2025?"), f => f.EndsWith("= 1,000", StringComparison.Ordinal));
        Assert.DoesNotContain(Sums.Facts([("Invoice list.xlsx", two)], "How much did Perdana pay this year?"), f => f.StartsWith("The sum that he asks for, for", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("name,amount,paid\nA,100,yes\nB,200,maybe\nC,300,no")]
    [InlineData("name,amount,status\nA,100,active\nB,200,active\nC,300,new")]
    public void A_column_that_says_something_else_is_left_alone(string csv) => Assert.DoesNotContain(Sums.Facts([("a.csv", csv)], "How much is not paid?"), f => f.Contains("not paid yet", StringComparison.Ordinal));

    private const string Proposal = "Proposal for the pump house, version 3\nValid until 31 January 2027\nA discount of 5 percent is given when the hotel signs before 15 January 2027.\nItem | RM\nSite survey | 4,200.00\nDesign | 12,800.00\nSupervision | 9,000.00\nTotal | 26,000.00";
    [Theory]
    [InlineData("What would the Lotus Hotel pay if they sign on 10 January?", true, "24,700.00")]
    [InlineData("What would the Lotus Hotel pay if they sign on 15 January?", false, "26,000.00")]
    [InlineData("How much do they pay if they sign on 20 January 2027?", false, "26,000.00")]
    [InlineData("How much would they pay if they sign on 28 December?", true, "24,700.00")]
    [InlineData("What is the price with the discount?", null, "24,700.00")]
    public void A_discount_and_its_condition(string question, bool? met, string right)
    {
        var g = Assert.Single(Reckoner.Given(question, [("v3.docx", Proposal)]));
        Assert.Equal(met, g.Met); Assert.EndsWith(right, g.Text, StringComparison.Ordinal);
        Assert.Null(g.Fault($"They would pay RM {right}.")); Assert.NotNull(g.Fault($"They pay RM {(right[0] == '2' && right[1] == '4' ? "26,000.00" : "24,700.00")}."));
        Assert.Null(g.Fault("The survey is RM 4,200.00."));
    }
    [Theory]
    [InlineData("What is the total?")]
    [InlineData("Until when is it valid?")]
    public void Without_a_condition_no_discount_is_spoken_of(string question) => Assert.Empty(Reckoner.Given(question, [("v3.docx", Proposal)]));

    [Theory]
    [InlineData("Until when does Raj need for the drawings?", "C:/m/Minutes 7 December 2026.docx", "C:/m/Minutes 14 December 2026.docx")]
    [InlineData("whats the total for the lotus hotel", "C:/m/Proposal Lotus Hotel v2.docx", "C:/m/Proposal Lotus Hotel v3.docx")]
    [InlineData("What does the meter say?", "C:/m/Reading 2026-09-01.txt", "C:/m/Reading 2026-11-01.txt")]
    [InlineData("What did we decide?", "C:/m/Minutes 7 December 2026.docx", "C:/m/Minutes 14 December 2026.docx")]
    [InlineData("How high is the bill?", "C:/m/Water September 2026.pdf", "C:/m/Water November 2026.pdf")]
    public void The_newer_paper_is_read_as_well(string question, string read, string newer)
    {
        string[] found = ["C:/m/Minutes 7 December 2026.docx", "C:/m/Minutes 14 December 2026.docx", "C:/m/Minutes 14 December 2026.pdf", "C:/n/Minutes 20 December 2026.docx", "C:/m/Proposal Lotus Hotel v2.docx", "C:/m/Proposal Lotus Hotel v3.docx", "C:/m/Proposal Perdana v9.docx",
            "C:/m/Reading 2026-09-01.txt", "C:/m/Reading 2026-10-01.txt", "C:/m/Reading 2026-11-01.txt", "C:/m/Water September 2026.pdf", "C:/m/Water October 2026.pdf", "C:/m/Water November 2026.pdf", "C:/m/Rent November 2027.pdf"];
        Assert.Equal(newer, Series.Newer(question, read, found)); Assert.Null(Series.Newer(question, newer, found));
    }
    [Theory]
    [InlineData("What was in the minutes of 7 December?", "C:/m/Minutes 7 December 2026.docx")]
    [InlineData("What was the total in the old proposal?", "C:/m/Proposal Lotus Hotel v2.docx")]
    [InlineData("What was the total in version 2?", "C:/m/Proposal Lotus Hotel v2.docx")]
    [InlineData("How high was the water bill of September?", "C:/m/Water September 2026.pdf")]
    [InlineData("What does INV-0139 say?", "C:/m/INV-0139 Greenfield.pdf")]
    [InlineData("What is in it?", "C:/m/7 December 2026.docx")]
    public void He_means_the_one_that_he_names(string question, string read) =>
        Assert.Null(Series.Newer(question, read, ["C:/m/Minutes 7 December 2026.docx", "C:/m/Minutes 14 December 2026.docx", "C:/m/Proposal Lotus Hotel v2.docx", "C:/m/Proposal Lotus Hotel v3.docx", "C:/m/Water September 2026.pdf", "C:/m/Water November 2026.pdf", "C:/m/INV-0139 Greenfield.pdf", "C:/m/INV-0147 Greenfield.pdf", "C:/m/7 December 2026.docx", "C:/m/14 December 2026.docx"]));

    [Theory]
    [InlineData("How much money is still open in total?", true)]
    [InlineData("Who still owes us something?", true)]
    [InlineData("Siapa belum bayar?", true)]
    [InlineData("When does the shop open?", false)]
    [InlineData("What did we pay for the van?", false)]
    public void Money_that_is_owed_stands_in_the_invoices(string question, bool invoices)
    {
        var hint = Agent.Unsearched(ToolBook.Check("find_text", new JsonObject { ["words"] = "money" }), new System.Text.StringBuilder(), question);
        Assert.Equal(invoices, hint?.Contains("\"invoice\"", StringComparison.Ordinal) == true);
    }

    [Theory]
    [InlineData("1. The survey boat cannot come on 5 January. New date: 12 January 2027.", "The boat comes on 5 January 2027.", "It comes on 12 January 2027.")]
    [InlineData("please move our progress meeting from 5 January to 7 January 2027, 3:00 pm, at our office", "The meeting is on 5 January.", "The meeting is on 7 January 2027.")]
    [InlineData("The meeting is on 12 January instead of 5 January.", "On 5 January.", "On 12 January.")]
    [InlineData("Mesyuarat ditangguhkan dari 5 Januari ke 9 Januari 2027.", "Pada 5 Januari.", "Pada 9 Januari.")]
    [InlineData("The boat will come on 12 January and not on 5 January.", "On 5 January 2027.", "On 12 January 2027.")]
    public void A_day_that_a_paper_takes_back(string paper, string wrong, string right)
    {
        var m = Assert.Single(Moved.Of([paper]));
        Assert.NotNull(m.Fault("When is it?", wrong)); Assert.Null(m.Fault("When is it?", right)); Assert.Null(m.Fault("When is it?", $"{wrong} {right}")); Assert.Null(m.Fault("Why not on 5 January?", wrong)); Assert.Null(m.Fault("When is it?", "I do not know."));
    }
    [Theory]
    [InlineData("The work takes from 5 January to 12 January 2027.")]
    [InlineData("Not later than 5 January 2027. The next visit is on 12 January 2027.")]
    [InlineData("Rent from 1 March 2026 to 28 February 2027, not including water.")]
    [InlineData("The offer cannot be changed after 5 January 2027 and ends on 12 January 2027.")]
    public void Two_days_in_a_line_are_no_change(string paper) => Assert.Empty(Moved.Of([paper]));

    private const string Leave = "name,annual,taken\nNurul Izzah,18,11\nRaj Kumar,14,14\nTan Wei Ling,18,6\nHafiz Rahman,16,9\nSiti Mariam,12,5\n";
    [Theory]
    [InlineData("How many days of leave does Hafiz have left?", "7")]
    [InlineData("How much leave does Wei Ling still have?", "12")]
    [InlineData("Berapa hari cuti Hafiz tinggal lagi?", "7")]
    [InlineData("How many days of leave does Raj have left?", "0")]
    public void What_somebody_has_left(string question, string left)
    {
        Assert.True(Sums.Wanted(question)); Assert.False(Reckoner.HowLong(question)); Assert.False(Reckoner.AsksForDays(question));
        var facts = Sums.Facts([("Leave 2026.csv", Leave)], question);
        Assert.EndsWith("= " + left, Assert.Single(facts), StringComparison.Ordinal);
        Assert.NotNull(Sums.Fault(facts, "He has 5 days left.")); Assert.Null(Sums.Fault(facts, $"He has {left} days left."));
    }
    [Theory]
    [InlineData("Siapa sudah habis cuti?")]
    [InlineData("How much leave does everybody have left?")]
    public void What_everybody_has_left(string question) => Assert.Contains(Sums.Facts([("Leave 2026.csv", Leave)], question), f => f.Contains("Raj Kumar: 14 - 14 = 0; Tan Wei Ling: 18 - 6 = 12", StringComparison.Ordinal));
    [Theory]
    [InlineData("How many days are left until 5 January?")]
    [InlineData("How many days do I have left to pay the bill?")]
    public void Days_on_the_calendar(string question) => Assert.True(Reckoner.HowLong(question));

    [Theory]
    [InlineData("The agreement runs until 1 March 2027.", false)]
    [InlineData("The agreement runs for 12 months.", false)]
    [InlineData("The agreement ends on 28 February 2027.", true)]
    [InlineData("It runs for 12 months, until 28 February 2027.", true)]
    [InlineData("The agreement started on 1 March 2026.", true)]
    public void The_day_that_was_worked_out_is_the_one(string answer, bool right) => Assert.Equal(right, Terms.Fault(Terms.Facts([("a.docx", "The agreement starts on 1 March 2026 and runs for 12 months.")]), answer) is null);

    [Fact]
    public void A_word_looked_for_in_names_only_is_looked_for_inside_as_well()
    {
        var seen = new System.Text.StringBuilder();
        Agent.Unsearched(ToolBook.Check("find_files", new JsonObject { ["words"] = "business lesen" }), seen, "When does the business licence end?", nothing: true);
        Assert.Contains("\"lesen\"", Agent.Unsearched(ToolBook.Check("find_text", new JsonObject { ["words"] = "business licence" }), seen, "When does the business licence end?", nothing: true), StringComparison.Ordinal);
        Assert.Null(Agent.Unsearched(ToolBook.Check("find_text", new JsonObject { ["words"] = "lesen perniagaan" }), seen, "When does the business licence end?", nothing: true));
    }

    [Fact]
    public void What_was_worked_out_is_not_read_as_a_paper()
    {
        (string, string)[] paper = [("a.docx", "The agreement starts on 1 March 2026 and runs for 12 months.")];
        var one = Assert.Single(Terms.Facts(paper));
        Assert.Equal(one, Assert.Single(Terms.Facts([.. paper, (Proof.WorkedOut, one)])));
    }
}
