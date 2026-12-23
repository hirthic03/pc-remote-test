using PcRemote.Core;

namespace PcRemote.Gateway;

/// <summary>Actions that only work for someone sitting at the PC with administrator rights: the private folder is closed to everyone else.</summary>
internal static class AtThePc
{
    public static int NewCode(AppPaths paths) => Guard(() =>
    {
        if (new PhoneStore(paths).Current is not null)
        {
            Console.WriteLine("A phone is already added. To replace it, remove that phone first.");
            return 1;
        }
        Note(paths, "setup", "a setup code was made at the PC");
        // Shown once, here. It is kept nowhere in readable form.
        Console.WriteLine(new SetupCode(paths, TimeProvider.System).Create());
        return 0;
    });

    public static int ForgetPhone(AppPaths paths) => Guard(() =>
    {
        // Taking access away comes first and never waits for the log or for anything else.
        Console.WriteLine(new PhoneStore(paths).Forget() ? "The phone is removed. It cannot get in any more." : "No phone was added.");
        // Without its key here it cannot sign administrator commands either. Without the phone's own record it could not have sent one already.
        if (File.Exists(paths.AdminPin)) File.Delete(paths.AdminPin);
        Note(paths, "setup", "the phone was removed at the PC");
        return 0;
    });

    /// <summary>Lets the added phone sign administrator commands. The helper gets its own copy of the phone's key, which the gateway cannot change.</summary>
    public static int AllowAdmin(AppPaths paths) => Guard(() =>
    {
        if (new PhoneStore(paths).Current is not { } phone) { Console.WriteLine("No phone is added yet. Add your phone first."); return 1; }
        var pin = new AdminPin(phone, phone.Host ?? GatewayConfig.Load(paths.Config).Host, TimeProvider.System.GetUtcNow());
        Directory.CreateDirectory(paths.Admin);
        AtomicFile.Write(paths.AdminPin, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(pin, GatewayJson.Default.AdminPin));
        Note(paths, "setup", "administrator commands were allowed at the PC");
        Console.WriteLine($"Allowed for {phone.DeviceName}, added {phone.AddedAt.ToLocalTime():d MMM yyyy HH:mm}. Every command still needs your face or finger.");
        return 0;
    });

    public static int DenyAdmin(AppPaths paths) => Guard(() =>
    {
        var had = File.Exists(paths.AdminPin);
        File.Delete(paths.AdminPin);
        Console.WriteLine(had ? "Administrator commands are off." : "Administrator commands were not allowed.");
        Note(paths, "setup", "administrator commands were switched off at the PC");
        return 0;
    });

    public static int OpenDoor(AppPaths paths) => Guard(() =>
    {
        var sign = new ClosedSign(paths, TimeProvider.System);
        if (!sign.IsUp)
        {
            Console.WriteLine("The door was not closed.");
            return 0;
        }
        Note(paths, "opened", "the door was opened at the PC");
        sign.TakeDown();
        Console.WriteLine("The door is open again.");
        return 0;
    });

    /// <summary>For a log that does not hold together any more. The old one is kept beside the new one, never deleted.</summary>
    public static int NewLog(AppPaths paths) => Guard(() =>
    {
        var old = ChainedLog.FileIn(paths.Log);
        var aside = Path.Combine(paths.Log, $"set-aside-{DateTime.UtcNow:yyyyMMdd-HHmmss}.jsonl");
        if (File.Exists(old)) File.Move(old, aside);
        Note(paths, "new-log", $"a new log was started at the PC, the old one is kept as {Path.GetFileName(aside)}");
        Console.WriteLine("A new log is started. The old one is kept. Your phone will ask you about it once.");
        return 0;
    });

    public static int Check(AppPaths paths) => Guard(() =>
    {
        var config = GatewayConfig.Load(paths.Config);
        var log = ChainedLog.Look(paths.Log, 1, null);
        Console.WriteLine($"Address   {config.Origin}");
        Console.WriteLine($"Phone     {(new PhoneStore(paths).Current is { } p ? $"{p.DeviceName}, added {p.AddedAt.ToLocalTime():d MMM yyyy HH:mm}" : "none")}");
        Console.WriteLine($"Admin     {(File.Exists(paths.AdminPin) ? "allowed for this phone, with face or finger each time" : "off")}");
        Console.WriteLine($"Door      {(new ClosedSign(paths, TimeProvider.System).IsUp ? "closed" : "open")}");
        Console.WriteLine($"Log       {log.Problem ?? $"{log.Count} lines, whole"}");
        return log.Problem is null ? 0 : 1;
    });

    public static int Help()
    {
        Console.WriteLine("Use one of: run, new-code, forget-phone, allow-admin, deny-admin, open-door, new-log, check");
        return 2;
    }

    private static void Note(AppPaths paths, string what, string detail) => new ChainedLog(paths.Log, TimeProvider.System).Write(what, detail);

    private static int Guard(Func<int> work)
    {
        try { return work(); }
        catch (UnauthorizedAccessException)
        {
            Console.Error.WriteLine("This needs administrator rights at the PC.");
            return 5;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or LogUnavailableException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }
}
