namespace PcRemote.Gateway;

public enum Say { Go, Tap, Passkey, Never }

/// <param name="ReadOutside">The model has read text in this turn that others may have written.</param>
/// <param name="CleanUses">How often this tool was used before with the owner's tap and without trouble.</param>
public sealed record Facts(bool ReadOutside, int CleanUses);

/// <summary>
/// The one place that decides whether an action may happen. It is plain code and does not ask the model.
/// The gateway asks it before anything is sent, and the part that carries the action out asks it again.
/// </summary>
public static class Judge
{
    public const int TrustAfter = 50;

    public static (Say Say, string Why) On(Tool tool, Facts facts) => tool.Level switch
    {
        0 => (Say.Go, "It only looks."),
        1 when facts.ReadOutside => (Say.Tap, "The AI has just read text that others may have written, so it asks first."),
        1 when facts.CleanUses < TrustAfter => (Say.Tap, $"This can be undone. It asks until it went well {TrustAfter} times ({facts.CleanUses} so far)."),
        1 => (Say.Go, "It can be undone."),
        2 => (Say.Tap, "This cannot simply be undone, so it needs your tap."),
        3 => (Say.Passkey, "This changes the PC with administrator rights, so it needs your face or finger."),
        _ => (Say.Never, "This is never done."),
    };
}
