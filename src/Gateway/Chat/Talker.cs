using System.Globalization;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>Plain conversation: the model answers in words and can do nothing.</summary>
public sealed partial class Talker(ILanes lanes, TimeProvider time)
{
    public const int AnswerTokens = 1200;
    /// <summary>How much of the conversation the small brain reads. On a processor every 1000 tokens cost some seconds.</summary>
    public const int SmallMemory = 3000;

    internal static readonly string Fixed = Prompt.System("""
        You are PC Remote, the assistant on the owner's own Windows PC. You run on that PC, offline.
        Answer in the language of the question: English, Malay, Tamil, or a mix. Be short and clear. Use plain words.
        Right now you cannot see or change anything on the PC, and you have no internet. Never pretend that you looked or did something.
        When he says "the" or "our" company, contract, bill, customer, machine or building, he means his own. You do not know it: write only the word LOOK.
        What a word means, how something is usually done, and other general questions you answer from what you know.
        Only if a question is about the owner's own papers, money, customers, appointments or his PC, and the conversation does not already hold the answer, write the single word LOOK and nothing else.
        When he asks you to write something, write the text itself, ready to send, in his name.
        If you do not know, say that you do not know.
        Every question comes with the PC's clock. That is today's date and time now. Use it when a question is about time, else leave it out.
        """);

    public const string Look = "LOOK";

    /// <summary>Returns false, and shows nothing, when the model says that it must look something up first.</summary>
    /// <param name="said">The answer it gave just now, if it is to be written again.</param>
    /// <param name="more">What was wrong with it.</param>
    public async Task<bool> WorkAsync(TurnContext turn, IReadOnlyList<ChatLine> lines, CancellationToken stop, bool mayLook = false, string? said = null, string? more = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            var brain = await lanes.PickAsync(wantMain: true, turn.State, stop);
            turn.Brain = brain.Name;
            turn.Tell("brain", brain.Name);
            try
            {
                // The first letters are held back until it is clear that they are an answer.
                var held = "";
                var looked = 0;
                await foreach (var words in brain.WriteAsync(new ModelAsk(Fixed, Rest(lines, brain, time, said, more), null, AnswerTokens, said is null ? 0.3 : 0.1), stop))
                {
                    if (held is null)
                    {
                        turn.Write(words);
                        if (Echo.Cut(turn.Answer, ref looked) is { } at) { turn.Keep(at, Echo.Stopped); break; }
                        continue;
                    }
                    held += words;
                    var start = held.TrimStart(' ', '\n', '"', '*', '`');
                    if (mayLook && start.StartsWith(Look, StringComparison.Ordinal)) return false;
                    if (start.Length >= Look.Length || !Look.StartsWith(start, StringComparison.Ordinal)) { turn.Write(held); held = null; }
                }
                if (held is not null) turn.Write(held);
                // Sometimes it writes a sentence first and the word after it.
                if (mayLook && EndsInLook().IsMatch(turn.Answer.ToString())) { turn.Clear(); return false; }
                break;
            }
            catch (ModelException e) when (e.Lost && attempt < 3)
            {
                // The worker took the graphics card back, or the server fell over. The answer is started again, not left half done.
                turn.Clear();
                turn.State(brain.IsMain ? "The graphics card is needed by another program. The answer starts again." : "The AI stopped. The answer starts again.");
                // A moment for the old server to be really gone, so that the next question goes to a living one.
                await Task.Delay(400, stop);
            }
        }
        if (turn.Answer.ToString().Trim().Length == 0) throw new ModelException("The AI gave an empty answer. Ask again in other words.");
        return true;
    }

    [GeneratedRegex(@"(^|\s)[""'*`(]*LOOK[""'*`).!]*\s*$|(^|[.!?:]\s+|\n)[""'*`(]*(?i:look)[""'*`).!]*\s*$", RegexOptions.CultureInvariant)] private static partial Regex EndsInLook();

    internal static string Clock(DateTimeOffset at, TimeProvider time) => $"Clock: {TimeZoneInfo.ConvertTime(at, time.LocalTimeZone).ToString("dddd, d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)}\n\n";

    internal static string Rest(IReadOnlyList<ChatLine> lines, IBrain brain, TimeProvider time, string? said = null, string? more = null)
    {
        var room = brain.Context - AnswerTokens - Prompt.Tokens(Fixed) - 200;
        var p = new System.Text.StringBuilder();
        // What was carried out earlier is told by the answers. The raw results would only confuse a plain conversation.
        foreach (var l in Prompt.Fit([.. lines.Where(l => l.Who != "did")], brain.IsMain ? room : Math.Min(room, Math.Max(SmallMemory, Prompt.Tokens(lines[^1].Text) + 800))))
        {
            if (l.Who == "you") p.User(Clock(l.At, time) + l.Text);
            else p.Ai(l.Text);
        }
        if (said is not null) p.Ai(said).User(more ?? "");
        return p.Answer();
    }
}
