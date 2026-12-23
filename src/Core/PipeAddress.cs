namespace PcRemote.Core;

/// <param name="Owner">Who must have made this pipe, as a Windows identifier. Null in tests: ourselves.</param>
public sealed record PipeAddress(string Name, string? Owner);

public static class ServiceSid
{
    public const string System = "S-1-5-18";

    /// <summary>The identifier Windows gives to a service's own account. It follows from the name alone.</summary>
    public static string Of(string service)
    {
#pragma warning disable CA5350 // Windows itself builds these identifiers with SHA-1. It protects nothing here.
        var hash = global::System.Security.Cryptography.SHA1.HashData(global::System.Text.Encoding.Unicode.GetBytes(service.ToUpperInvariant()));
#pragma warning restore CA5350
        return "S-1-5-80-" + string.Join('-', Enumerable.Range(0, 5).Select(i => BitConverter.ToUInt32(hash, i * 4)));
    }
}
