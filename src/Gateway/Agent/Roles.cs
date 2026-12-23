using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// Who does what to whom. Every number can be right and the answer still wrong: asked which customers owe him money, the small model wrote "You owe RM 2,380 to Klinik Damai",
/// and asked how fast the lift company must come, "You must call the lift company within 45 minutes". No comparison of numbers sees that.
/// </summary>
internal static partial class Roles
{
    /// <summary>What is turned round in an answer, said to the model. Null when nothing is.</summary>
    public static string? Fault(string question, string answer)
    {
        if (TheyOwe().IsMatch(question) && !HeOwes().IsMatch(question) && YouOwe().IsMatch(answer)) return "It is the other way round. They owe him money, he does not owe them. Write that they owe \"you\".";
        if (HeOwes().IsMatch(question) && !TheyOwe().IsMatch(question) && OwesYou().IsMatch(answer)) return "It is the other way round. He owes the money, nobody owes it to him. Write \"You owe\".";
        // Somebody else has to do something, and the answer puts it on him.
        if (Actor().Match(question) is { Success: true } m && !Himself().IsMatch(m.Groups["who"].Value) && YouMust().IsMatch(answer) && !HisDuty().IsMatch(question))
            return $"In his question it is \"{m.Groups["who"].Value.Trim()}\" who does this, and not he. Begin with that one and not with \"You\".";
        return null;
    }

    /// <summary>The same for the owner, when the model does not see it either.</summary>
    public const string Told = "it may have mixed up who does what to whom";

    private const RegexOptions How = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\b(owes?|owed|owing|pays?|paid)\s+(money\s+)?(to\s+)?(us|me)\b|\b(does|do|did|has|have)\s+(?!we\b|i\b|you\b)[\p{L}\d .&'-]{2,40}?\s+(still\s+)?(owe|to pay us)\b|\bhutang\s+(\p{L}+\s+)?(kepada|dengan|pada|pada)?\s*(kita|kami|saya)\b|எங்களுக்கு.*(கடன்|தர வேண்டும்|கொடுக்க)", How)] private static partial Regex TheyOwe();
    [GeneratedRegex(@"\b(do|did|must|should|have)\s+(we|i)\s+(still\s+|have\s+to\s+|to\s+)?(owe|pay)\b|\b(we|i)\s+(still\s+)?(owe|must pay|have to pay)\b|\b(kita|kami|saya)\s+(masih\s+)?(ber)?hutang\b|நாங்கள்.*(கொடுக்க|கடன்)", How)] private static partial Regex HeOwes();
    [GeneratedRegex(@"\byou\s+(still\s+|also\s+|currently\s+)?owe\b|\banda\s+(masih\s+)?(ber)?hutang\b", How)] private static partial Regex YouOwe();
    [GeneratedRegex(@"\bowes?\s+(you|it to you)\b|\bhutang\s+(\p{L}+\s+)?(kepada|dengan)\s+anda\b", How)] private static partial Regex OwesYou();
    [GeneratedRegex(@"\b(must|should|does|do|will|can|has|have)\s+(?<who>(the|our|his|their|an?|my|every|each)?\s*[\p{L}][\p{L}\d&'.-]*(\s+(?!come\b|have\b|need\b|pay\b|do\b|be\b|get\b|give\b|send\b|finish\b|start\b|take\b|arrive\b|respond\b|answer\b|reply\b|call\b|deliver\b|bring\b|to\b)[\p{L}\d&'.-]+){0,3})\s+(to\s+)?(come|need|pay|do|get|give|send|finish|start|take|arrive|respond|answer|reply|call|deliver|bring|have to|work)\b", How)] private static partial Regex Actor();
    [GeneratedRegex(@"^\s*((i|we|you|he|it|there|that|this|one)\b|(our|my) (shop|company|office|firm|business)\b)", How)] private static partial Regex Himself();
    [GeneratedRegex(@"^\W*you\s+(must|should|have to|need to|need|can|will|call|pay|come)\b", How)] private static partial Regex YouMust();
    [GeneratedRegex(@"\b(i|we)\s+(must|should|have|need|can|do)\b|\b(must|should|do|can)\s+(i|we)\b", How)] private static partial Regex HisDuty();
}
