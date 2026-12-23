using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PcRemote.Gateway;

/// <summary>
/// What is never done with administrator rights, whoever asks and whoever signs. Level 4 of the plan, in code.
/// A script is judged by what PowerShell's own parser finds in it, so commands cannot hide behind spelling. Whatever cannot be read plainly is refused.
/// </summary>
public static partial class AdminRules
{
    private static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        // Running text as a command, loading foreign code, other PowerShells inside this one.
        "Invoke-Expression", "iex", "Add-Type", "Invoke-Command", "icm", "Enter-PSSession", "New-PSSession", "Import-Module", "ipmo", "powershell", "pwsh", "powershell_ise", "cmd", "wscript", "cscript", "mshta", "rundll32", "regsvr32", "msiexec", "bash", "wsl", "node", "python", "py", "Start-Job", "Start-ThreadJob", "Invoke-WmiMethod", "Invoke-CimMethod", "wmic", "Set-Alias", "New-Alias", "sal", "nal",
        // Ways out of the PC and into it.
        "Invoke-WebRequest", "iwr", "wget", "curl", "Invoke-RestMethod", "irm", "Start-BitsTransfer", "bitsadmin", "certutil", "certreq", "ftp", "tftp", "scp", "sftp", "ssh", "nslookup", "Resolve-DnsName", "Send-MailMessage", "Enable-PSRemoting", "winrm", "New-SmbShare", "net", "net1", "netsh", "route", "New-PSDrive", "tailscale",
        // Protection, accounts, logs, keys.
        "Clear-EventLog", "Remove-EventLog", "Limit-EventLog", "wevtutil", "auditpol", "vaultcmd", "cmdkey", "New-LocalUser", "Set-LocalUser", "Enable-LocalUser", "Add-LocalGroupMember", "New-LocalGroup", "secedit", "gpupdate", "sc", "Set-ExecutionPolicy", "Unblock-File", "ConvertTo-SecureString", "ConvertFrom-SecureString", "Export-PfxCertificate", "Import-Certificate", "Import-PfxCertificate",
        // Erasing what cannot be brought back.
        "format", "Format-Volume", "Clear-Disk", "Initialize-Disk", "Remove-Partition", "Resize-Partition", "Set-Partition", "New-Partition", "diskpart", "cipher", "vssadmin", "wbadmin", "bcdedit", "bootrec", "manage-bde", "sdelete", "fsutil", "takeown", "icacls", "cacls", "Set-Acl", "Reset-ComputerMachinePassword", "systemreset",
    };

    [GeneratedRegex(@"(^(Set|Add|Remove|New|Disable|Enable|Rename|Copy)-(Mp|NetFirewall|NetIPsec))|BitLocker|^Uninstall-Windows|^Disable-Windows|^Remove-Windows", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NeverLike();

    // Words that name a protected thing, wherever they stand in the script.
    [GeneratedRegex("""
        DisableRealtimeMonitoring | DisableAntiSpyware | DisableAntiVirus | \bEnableLUA\b | ConsentPromptBehavior | fDenyTSConnections | -Enc(odedCommand)?\b | \bWinDefend\b | \bMpsSvc\b | \bWdNisSvc\b | \bWdFilter\b | \bSecurityHealthService\b | \bwscsvc\b | \bSense\b | Windows\ Defender | FirewallPolicy
        | PcRemote | pc-remote | \blsass\b | \\SAM\b | \\SECURITY\b | HKLM:?\\S(AM|ECURITY) | \bNTDS\b | \bInvoke-Expression\b | \biex\b | DownloadString | DownloadFile | FromBase64 | \\Microsoft\\(Protect|Credentials|Vault) | Login\ Data | \\\\\.\\ | Image\ File\ Execution
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex Protected();

    // The Night worker, Buddy and the model server must never be stopped or changed from here.
    [GeneratedRegex(@"\b(night|buddy)([-_\s]|\b)|owner-briefs|\bnode(\.exe)?\b|\bollama|postgres", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Work();

    /// <summary>Takes a script apart. It runs in PowerShell and reads the script as text only.</summary>
    internal const string Reader = """
        param([string]$File)
        $mistakes = $null; $words = $null
        $tree = [Management.Automation.Language.Parser]::ParseFile($File, [ref]$words, [ref]$mistakes)
        $all = { param($kind) @($tree.FindAll({ param($n) $n.GetType().Name -eq $kind }.GetNewClosure(), $true)) }
        $commands = @($tree.FindAll({ param($n) $n -is [Management.Automation.Language.CommandAst] }, $true) | ForEach-Object { @{ name = $_.GetCommandName(); text = "$($_.Extent.Text)" } })
        $calls = @($tree.FindAll({ param($n) $n -is [Management.Automation.Language.InvokeMemberExpressionAst] }, $true) | ForEach-Object { "$($_.Extent.Text)" })
        $strings = @($tree.FindAll({ param($n) $n -is [Management.Automation.Language.StringConstantExpressionAst] -or $n -is [Management.Automation.Language.ExpandableStringExpressionAst] }, $true) | ForEach-Object { "$($_.Value)" })
        $using = @($tree.FindAll({ param($n) $n -is [Management.Automation.Language.UsingStatementAst] }, $true)).Count
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        @{ mistakes = @($mistakes | Select-Object -First 5 | ForEach-Object { "Line $($_.Extent.StartLineNumber): $($_.Message)" }); commands = $commands; calls = $calls; strings = $strings; using = $using } | ConvertTo-Json -Depth 5 -Compress
        """;

    /// <summary>Null when the script may be shown to the owner, else the reason why it is never run.</summary>
    /// <param name="parts">What <see cref="Reader"/> found.</param>
    public static string? WhyNot(string script, JsonObject parts)
    {
        static IEnumerable<string> List(JsonNode? n) => n switch { JsonArray a => a.Select(i => i?.ToString() ?? ""), null => [], var one => [one.ToString()] };
        if (List(parts["mistakes"]).FirstOrDefault(m => m.Length > 0) is { } wrong) return $"The script has mistakes and was not run. {wrong}";
        if (script.Length > 8000) return "The script is too long to be read on a phone. Keep it short.";
        // Letters that look like others or cannot be seen would show the owner something else than what runs.
        if (script.FirstOrDefault(c => c is '`' || char.IsControl(c) && c is not ('\r' or '\n' or '\t') || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.PrivateUse or System.Globalization.UnicodeCategory.OtherNotAssigned) is var odd and not '\0') return $"The script holds a letter that hides what it does ({(odd == '`' ? "a backtick" : $"U+{(int)odd:X4}")}). Write it plainly.";
        if (parts["using"]?.GetValue<int>() > 0) return "\"using\" is not allowed in an administrator script.";
        if (List(parts["calls"]).FirstOrDefault(c => c.Length > 0) is { } call) return $"Only commands are allowed in an administrator script, no .NET calls such as {PathRules.Cut(call)}.";
        var commands = parts["commands"] switch { JsonArray a => a.OfType<JsonObject>().ToList(), JsonObject one => [one], _ => new List<JsonObject>() };
        if (commands.Count == 0) return "The script holds no command.";
        foreach (var c in commands)
        {
            if (c["name"]?.GetValue<string>() is not { Length: > 0 } said) return $"The command \"{PathRules.Cut(c["text"]?.ToString() ?? "")}\" cannot be read before it runs. Write its name plainly.";
            var name = Regex.Replace(said[(said.LastIndexOfAny(['\\', '/']) + 1)..], @"\.(exe|cmd|bat|com|ps1|vbs)$", "", RegexOptions.IgnoreCase);
            if (Never.Contains(name) || NeverLike().IsMatch(name) || said.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) || said.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) || said.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || said.EndsWith(".vbs", StringComparison.OrdinalIgnoreCase)) return $"{name} is never run from the phone, not even with your face or finger. It can only be done at the PC.";
        }
        foreach (var text in List(parts["strings"]).Append(script)) if (WhyNotNamed(text) is { } why) return why;
        return null;
    }

    /// <summary>For anything that is named: a service, a program, words in a script.</summary>
    public static string? WhyNotNamed(string text) => Protected().Match(text) is { Success: true } p ? $"\"{p.Value.Trim()}\" belongs to the protection of this PC or to PC Remote itself. It can only be changed at the PC."
        : Work().Match(text) is { Success: true } w ? $"\"{w.Value.Trim()}\" may belong to the Night worker, Buddy or their database, so it is not touched from the phone." : null;
}
