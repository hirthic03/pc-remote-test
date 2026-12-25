using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using PcRemote.Core;

namespace PcRemote.Gateway.Tests;

/// <summary>What he says, on Thursday, 24 December 2026, at 14:20, and when the reminder has to come.</summary>
public sealed class ReminderTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 24, 14, 20, 0);
    private readonly AppPaths _paths = AppPaths.Under(Path.Combine(Path.GetTempPath(), "pcr-" + Guid.NewGuid().ToString("N")));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 6, 20, 0, TimeSpan.Zero));
    public ReminderTests() { _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("MYT", TimeSpan.FromHours(8), "MYT", "MYT")); Directory.CreateDirectory(_paths.Data); }
    public void Dispose() => Rig.Sweep(Path.GetDirectoryName(_paths.Data)!);

    [Theory]
    // English
    [InlineData("Remind me tomorrow at 9 to call Azlan", "2026-12-25 09:00", "call Azlan")]
    [InlineData("remind me to call Azlan tomorrow at 9am", "2026-12-25 09:00", "call Azlan")]
    [InlineData("Remind me to call Azlan tomorrow at 9.30 am.", "2026-12-25 09:30", "call Azlan")]
    [InlineData("Remind me in 20 minutes to check the oven", "2026-12-24 14:40", "check the oven")]
    [InlineData("remind me in an hour about the crane", "2026-12-24 15:20", "the crane")]
    [InlineData("Remind me in half an hour to go", "2026-12-24 14:50", "go")]
    [InlineData("Remind me in 2 hours and 15 minutes to go", "2026-12-24 16:35", "go")]
    [InlineData("remind me in one and a half", null, null)]
    [InlineData("Remind me at 5 to leave", "2026-12-24 17:00", "leave")]
    [InlineData("Remind me at 9 to take my pills", "2026-12-24 21:00", "take my pills")]
    [InlineData("Remind me at 2 pm to eat", "2026-12-25 14:00", "eat")]
    [InlineData("Remind me at 14:30 to eat", "2026-12-24 14:30", "eat")]
    [InlineData("Remind me at 0800 tomorrow to eat", "2026-12-25 08:00", "eat")]
    [InlineData("Can you please remind me tonight to send the drawings?", "2026-12-24 20:00", "send the drawings")]
    [InlineData("Remind me tonight at 9 to send the drawings", "2026-12-24 21:00", "send the drawings")]
    [InlineData("Remind me at midnight to sleep", "2026-12-25 00:00", "sleep")]
    [InlineData("Remind me tomorrow morning to sign the lease", "2026-12-25 09:00", "sign the lease")]
    [InlineData("Remind me tomorrow afternoon at 3 to sign the lease", "2026-12-25 15:00", "sign the lease")]
    [InlineData("Remind me tomorrow evening to sign the lease", "2026-12-25 19:00", "sign the lease")]
    [InlineData("Remind me the day after tomorrow at noon to sign", "2026-12-26 12:00", "sign")]
    [InlineData("Remind me on Monday at 8.30 am to pay the bill", "2026-12-28 08:30", "pay the bill")]
    [InlineData("Remind me on Friday to pay the bill", "2026-12-25 09:00", "pay the bill")]
    [InlineData("Remind me next Friday at 10 to pay the bill", "2027-01-01 10:00", "pay the bill")]
    [InlineData("Remind me next week to pay the bill", "2026-12-28 09:00", "pay the bill")]
    [InlineData("Remind me on Wednesday next week at 4pm to pay the bill", "2026-12-30 16:00", "pay the bill")]
    [InlineData("Remind me on Thursday at 1 pm to pay", "2026-12-31 13:00", "pay")]
    [InlineData("Remind me on 5 January at 11 to ring Madam Goh", "2027-01-05 11:00", "ring Madam Goh")]
    [InlineData("Remind me on January 5th at 11:15 to ring Madam Goh", "2027-01-05 11:15", "ring Madam Goh")]
    [InlineData("Remind me on 5/1/2027 at 11 to ring Madam Goh", "2027-01-05 11:00", "ring Madam Goh")]
    [InlineData("Remind me on 2027-01-05 at 11 to ring Madam Goh", "2027-01-05 11:00", "ring Madam Goh")]
    [InlineData("Remind me on the 5th to ring Madam Goh", "2027-01-05 09:00", "ring Madam Goh")]
    [InlineData("Remind me on the 31st at half past 9 to close the books", "2026-12-31 09:30", "close the books")]
    [InlineData("Remind me at quarter to 5 to leave", "2026-12-24 16:45", "leave")]
    [InlineData("Remind me at the end of the month to close the books", "2026-12-31 09:00", "close the books")]
    [InlineData("Remind me in 3 days at 10 to call back", "2026-12-27 10:00", "call back")]
    [InlineData("Remind me in 2 weeks to call back", "2027-01-07 09:00", "call back")]
    [InlineData("Set a reminder for tomorrow 9am to call Azlan", "2026-12-25 09:00", "call Azlan")]
    [InlineData("Set a reminder: call Azlan, tomorrow 9am", "2026-12-25 09:00", "call Azlan")]
    [InlineData("Set a reminder to call Azlan at 5pm today", "2026-12-24 17:00", "call Azlan")]
    [InlineData("create a reminder for friday 4pm that says buy a gift for mum", "2026-12-25 16:00", "says buy a gift for mum")]
    [InlineData("Reminder: dentist, 28 December 10 am", "2026-12-28 10:00", "dentist")]
    [InlineData("don't let me forget to call the bank tomorrow at 10", "2026-12-25 10:00", "call the bank")]
    [InlineData("Wake me up tomorrow at 6", "2026-12-25 18:00", "")]
    [InlineData("Tomorrow at 9 remind me to call Azlan", "2026-12-25 09:00", "call Azlan")]
    // What he wants to be reminded of holds a day or a time of its own.
    [InlineData("Remind me tomorrow at 9 to call Azlan about the meeting on 7 January at 3 pm", "2026-12-25 09:00", "call Azlan about the meeting on 7 January at 3 pm")]
    [InlineData("Remind me to pay the bill of 5 December tomorrow at 9", "2026-12-25 09:00", "pay the bill of 5 December")]
    [InlineData("Remind me tomorrow at 9 to delete the old files and send the invoice", "2026-12-25 09:00", "delete the old files and send the invoice")]
    [InlineData("Remind me tomorrow at 9 to pay RM 12.30 for 3 pieces", "2026-12-25 09:00", "pay RM 12.30 for 3 pieces")]
    [InlineData("Remind me tomorrow 4 to call Azlan", "2026-12-25 16:00", "call Azlan")]
    [InlineData("remind me Friday 10", "2026-12-25 10:00", "")]
    [InlineData("Remind me tomorrow to buy 3 lamps", "2026-12-25 09:00", "buy 3 lamps")]
    [InlineData("Remind me on 5 January 3 lamps are to come", "2027-01-05 09:00", "3 lamps are to come")]
    [InlineData("Remind me at 5 to buy 10 lamps at 12 ringgit each", "2026-12-24 17:00", "buy 10 lamps at 12 ringgit each")]
    // Spoken, and written down in words
    [InlineData("Remind me tomorrow at nine to call Azlan", "2026-12-25 09:00", "call Azlan")]
    [InlineData("Remind me at five thirty to leave", "2026-12-24 17:30", "leave")]
    [InlineData("Remind me tomorrow at nine in the morning to buy two lamps", "2026-12-25 09:00", "buy two lamps")]
    [InlineData("Remind me at eight pm to buy two lamps", "2026-12-24 20:00", "buy two lamps")]
    [InlineData("Ingatkan saya esok pukul sembilan pagi untuk telefon Azlan", "2026-12-25 09:00", "telefon Azlan")]
    [InlineData("நாளை காலை ஒன்பது மணிக்கு அஸ்லானை அழைக்க நினைவூட்டு", "2026-12-25 09:00", "அஸ்லானை அழைக்க")]
    [InlineData("இன்று மாலை ஆறு மணிக்கு பால் வாங்க நினைவூட்டு", "2026-12-24 18:00", "பால் வாங்க")]
    // Malay
    [InlineData("Ingatkan saya esok pukul 9 pagi untuk telefon Azlan", "2026-12-25 09:00", "telefon Azlan")]
    [InlineData("Tolong ingatkan saya esok jam 3 petang untuk bayar bil", "2026-12-25 15:00", "bayar bil")]
    [InlineData("ingatkan saya malam ini pukul 8 untuk makan ubat", "2026-12-24 20:00", "makan ubat")]
    [InlineData("Ingatkan saya dalam 20 minit untuk tutup paip", "2026-12-24 14:40", "tutup paip")]
    [InlineData("Ingatkan saya sejam lagi untuk tutup paip", "2026-12-24 15:20", "tutup paip")]
    [InlineData("Ingatkan saya hari Isnin pukul 10 untuk mesyuarat", "2026-12-28 10:00", "mesyuarat")]
    [InlineData("Ingatkan saya Jumaat depan pukul 10 pagi untuk mesyuarat", "2027-01-01 10:00", "mesyuarat")]
    [InlineData("Ingatkan saya pada 5 Januari pukul 2 petang untuk mesyuarat", "2027-01-05 14:00", "mesyuarat")]
    [InlineData("Ingatkan saya lusa untuk mesyuarat", "2026-12-26 09:00", "mesyuarat")]
    // Tamil
    [InlineData("நாளை காலை 9 மணிக்கு அஸ்லானை அழைக்க நினைவூட்டு", "2026-12-25 09:00", "அஸ்லானை அழைக்க")]
    [InlineData("எனக்கு 20 நிமிடத்தில் அடுப்பை அணைக்க நினைவூட்டு", "2026-12-24 14:40", "அடுப்பை அணைக்க")]
    [InlineData("இன்று மாலை 6 மணிக்கு பால் வாங்க நினைவூட்டவும்", "2026-12-24 18:00", "பால் வாங்க")]
    [InlineData("திங்கட்கிழமை காலை 10 மணிக்கு கூட்டம் என்று நினைவூட்டு", "2026-12-28 10:00", "கூட்டம்")]
    public void A_reminder_is_read_out_of_his_words(string said, string? at, string? about)
    {
        var o = ReminderOrder.Of(said, Now)!;
        Assert.Equal(Remind.Set, o.Kind);
        Assert.Equal(at, o.At?.At?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        if (about is not null) Assert.Equal(about, o.About);
    }

    [Theory]
    [InlineData("Remind me every day at 8 am to take my pills", "2026-12-25 08:00", "every day", "2026-12-26 08:00")]
    [InlineData("Remind me every Monday at 9 to send the report", "2026-12-28 09:00", "every Monday", "2027-01-04 09:00")]
    [InlineData("Remind me every Monday and Thursday at 5 pm to back up", "2026-12-24 17:00", "every Monday, Thursday", "2026-12-28 17:00")]
    [InlineData("Remind me every weekday at 8.30 to clock in", "2026-12-25 08:30", "every Monday, Tuesday, Wednesday, Thursday, Friday", "2026-12-28 08:30")]
    [InlineData("Remind me every morning to drink water", "2026-12-25 09:00", "every day", "2026-12-26 09:00")]
    [InlineData("Remind me on the 5th of every month at 10 to pay the rent", "2027-01-05 10:00", "every month", "2027-02-05 10:00")]
    [InlineData("Remind me every 31st to close the books", "2026-12-31 09:00", "every month", "2027-01-31 09:00")]
    [InlineData("Remind me every 2 hours to stretch", "2026-12-24 16:20", "every 2 hours", "2026-12-24 18:20")]
    [InlineData("Remind me every 2 weeks on Friday at 9 to pay", "2026-12-25 09:00", "every 2 weeks", "2027-01-08 09:00")]
    [InlineData("Remind me every year on 22 November to buy flowers", "2027-11-22 09:00", "every year", "2028-11-22 09:00")]
    [InlineData("Ingatkan saya setiap hari pukul 8 pagi untuk makan ubat", "2026-12-25 08:00", "every day", "2026-12-26 08:00")]
    [InlineData("Ingatkan saya setiap Isnin pukul 9 pagi untuk hantar laporan", "2026-12-28 09:00", "every Monday", "2027-01-04 09:00")]
    [InlineData("தினமும் காலை 8 மணிக்கு மருந்து சாப்பிட நினைவூட்டு", "2026-12-25 08:00", "every day", "2026-12-26 08:00")]
    public void One_that_comes_back(string said, string first, string often, string second)
    {
        var o = ReminderOrder.Of(said, Now)!;
        Assert.Equal((first, often), (o.At!.At!.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), Reminders.Often(o.At.Every)));
        Assert.Equal(second, o.At.Every!.Next(o.At.At.Value, o.At.At.Value).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("Delete the reminder about Azlan", "Cancel", "Azlan", null)]
    [InlineData("cancel reminder 2", "Cancel", "", 2)]
    [InlineData("Cancel all my reminders", "Cancel", "", null)]
    [InlineData("Stop reminding me about the pills", "Cancel", "pills", null)]
    [InlineData("padam peringatan tentang Azlan", "Cancel", "Azlan", null)]
    [InlineData("What reminders do I have?", "List", "", null)]
    [InlineData("show my reminders", "List", "", null)]
    [InlineData("Do I have any reminders for tomorrow?", "List", "", null)]
    [InlineData("apa peringatan saya?", "List", "", null)]
    [InlineData("Move the reminder about Azlan to 5 pm", "Change", "Azlan", null)]
    [InlineData("Change reminder 1 to Friday at 10", "Change", "", 1)]
    [InlineData("Snooze 10 minutes", "Again", "", null)]
    [InlineData("remind me again in 10 minutes", "Again", "", null)]
    public void The_other_orders(string said, string kind, string about, int? number)
    {
        var o = ReminderOrder.Of(said, Now)!;
        Assert.Equal((kind, about, number), (o.Kind.ToString(), o.About, o.Number));
    }

    /// <summary>None of these may set a reminder. Most of them are work for the AI or a letter.</summary>
    [Theory]
    [InlineData("Remind me what the rent is")]
    [InlineData("Remind me how much Perdana owes us")]
    [InlineData("Remind me who signed the lease")]
    [InlineData("Write a payment reminder to Greenfield Farm")]
    [InlineData("Write a reminder letter to Greenfield and save it as reminder.docx")]
    [InlineData("Send a reminder to Azlan about the invoice")]
    [InlineData("Email Azlan a buddyly reminder")]
    [InlineData("Open reminder.docx")]
    [InlineData("When does the contract end?")]
    [InlineData("Delete the old reminder letters")]
    [InlineData("Remind Azlan to pay")]
    public void These_are_no_reminders(string said) => Assert.Null(ReminderOrder.Of(said, Now));

    [Fact]
    public void Two_in_one_sentence_and_what_cannot_be_known()
    {
        var two = ReminderOrder.All_("Remind me tomorrow at 9 to call Azlan and at 5 pm to buy milk", Now);
        Assert.Equal(["2026-12-25 09:00 call Azlan", "2026-12-25 17:00 buy milk"], two.Select(o => $"{o.At!.At:yyyy-MM-dd HH:mm} {o.About}"));
        // Two times and no way to know which one is meant: he is asked.
        Assert.NotNull(Assert.Single(ReminderOrder.All_("Remind me to move the meeting from 3 pm to 4 pm", Now)).Two);
        Assert.Null(ReminderOrder.Of("Remind me to call Azlan", Now)!.At);
        Assert.True(ReminderOrder.Of("Remind me when the exam is finished", Now)!.Event);
        Assert.True(ReminderOrder.Of("Remind me today to call Azlan", Now)!.At!.OnlyToday);
        // Over already.
        var over = ReminderOrder.Of("Remind me on 20 December to pay", Now)!.At!;
        Assert.Equal((null, new DateTime(2026, 12, 20, 9, 0, 0)), (over.At, over.Over));
        Assert.Null(ReminderOrder.Of("Remind me this morning to pay", Now)!.At!.At);
        Assert.Null(ReminderOrder.Of("Remind me on 1/2/2020 to pay", Now)!.At!.At);
        // No such day. It is not bent into another one.
        Assert.Null(ReminderOrder.Of("Remind me on 31 February to pay", Now)!.At);
    }

    // ------------------------------------------------------------------ the store

    private Reminders Store() => new(_paths, new ChainedLog(_paths.Log, _time), _time);
    private static DateTime At(string s) => DateTime.ParseExact(s, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    [Fact]
    public void They_are_kept_and_every_change_can_be_taken_back()
    {
        var store = Store();
        var (a, one) = store.Add("Call Azlan", At("2026-12-25 09:00"), null);
        var (_, two) = store.Add("Buy milk", At("2026-12-24 17:00"), null);
        Assert.Equal(["Buy milk", "Call Azlan"], store.All().Select(r => r.Text));
        // A new program reads the same.
        Assert.Equal(["Buy milk", "Call Azlan"], Store().All().Select(r => r.Text));
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 1, 0, 0, TimeSpan.Zero), one.At.ToUniversalTime());
        var gone = store.Remove([one.Id]);
        Assert.Single(store.All());
        store.Undo(gone);
        Assert.Equal(["Buy milk", "Call Azlan"], store.All().Select(r => r.Text));
        var (moved, _) = store.Move(two.Id, At("2026-12-26 08:00"), null);
        Assert.Equal("Call Azlan", store.All()[0].Text);
        store.Undo(moved);
        Assert.Equal("Buy milk", store.All()[0].Text);
        store.Undo(a);
        Assert.Equal(["Buy milk"], store.All().Select(r => r.Text));
        // Twice is nothing, and after a new start only by hand.
        Assert.Throws<RefusedException>(() => store.Undo(a));
        Assert.Contains("started anew", Assert.Throws<RefusedException>(() => Store().Undo(gone)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void What_cannot_be_is_refused()
    {
        var store = Store();
        Assert.Throws<RefusedException>(() => store.Add("x", At("2026-12-24 14:19"), null));
        Assert.Throws<RefusedException>(() => store.Add("  ", At("2026-12-25 09:00"), null));
        Assert.Throws<RefusedException>(() => store.Add(new string('a', 501), At("2026-12-25 09:00"), null));
        Assert.Throws<RefusedException>(() => store.Add("x", At("2056-12-25 09:00"), null));
        Assert.Throws<RefusedException>(() => store.Move("nothing", At("2026-12-25 09:00"), null));
        for (var i = 0; i < Reminders.Most; i++) store.Add("r" + i, At("2026-12-25 09:00"), null);
        Assert.Throws<RefusedException>(() => store.Add("one more", At("2026-12-25 09:00"), null));
        foreach (var bad in new[] { "minute:1@0", "days:7", "days:", "never:1@0", "day:0@0", "month:1@32", "week:-1@0" }) Assert.Throws<RefusedException>(() => Reminders.Parse(bad));
        foreach (var good in new[] { "days:1,3", "minute:5@0", "month:1@31", "day:1@0" }) Assert.Equal(good, Reminders.Code(Reminders.Parse(good)));
    }

    [Fact]
    public void A_broken_file_is_put_aside_and_not_written_over()
    {
        File.WriteAllText(_paths.Reminders, "{ this is no list");
        var store = Store();
        Assert.Empty(store.All());
        Assert.True(store.Broken);
        store.Add("Call Azlan", At("2026-12-25 09:00"), null);
        Assert.Equal("{ this is no list", File.ReadAllText(_paths.Reminders + ".broken"));
        Assert.Single(Store().All());
    }

    [Fact]
    public void The_31st_comes_back_as_the_last_day_of_a_short_month()
    {
        var every = new Every("month", 1, null, 31);
        var at = At("2027-01-31 09:00");
        var next = new List<string>();
        for (var i = 0; i < 4; i++) next.Add((at = every.Next(at, at)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Assert.Equal(["2027-02-28", "2027-03-31", "2027-04-30", "2027-05-31"], next);
        // 29 February each year.
        Assert.Equal(At("2029-02-28 09:00"), new Every("year", 1, null, 29).Next(At("2028-02-29 09:00"), At("2028-02-29 09:00")));
        // A week away: only the next one, not seven at once.
        Assert.Equal(At("2027-01-08 08:00"), new Every("day").Next(At("2027-01-01 08:00"), At("2027-01-07 12:00")));
        Assert.Equal(At("2027-01-07 14:00"), new Every("hour", 2).Next(At("2027-01-01 08:00"), At("2027-01-07 12:30")));
    }

    // ------------------------------------------------------------------ the alert

    private sealed class Wire : HttpMessageHandler
    {
        public readonly List<string> Sent = [];
        public readonly List<string> Topics = [];
        public Func<System.Net.HttpStatusCode> Answer = () => System.Net.HttpStatusCode.Created;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) { var code = Answer(); Sent.Add(code.ToString()); Topics.Add(request.Headers.GetValues("Topic").Single()); return Task.FromResult(new HttpResponseMessage(code)); }
    }

    private async Task<(Rig Rig, Reminders Store, ReminderClock Clock, Wire Wire, Alerts Alerts)> StartAsync(bool on = true)
    {
        var rig = await Rig.StartAsync();
        await rig.AddPhone(new SoftPhone());
        var wire = new Wire();
        var alerts = new Alerts(rig.Paths, rig.Get<PhoneStore>(), new GatewayConfig { Host = Rig.Host, OwnerLogin = Rig.Owner, Port = 1 }, _time, Microsoft.Extensions.Logging.Abstractions.NullLogger<Alerts>.Instance, wire);
        using var keys = System.Security.Cryptography.ECDiffieHellman.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var q = keys.ExportParameters(false).Q;
        if (on) alerts.TurnOn(new PushAddress("https://web.push.apple.com/QOabc", System.Buffers.Text.Base64Url.EncodeToString([4, .. q.X!, .. q.Y!]), System.Buffers.Text.Base64Url.EncodeToString(new byte[16])));
        var store = Store();
        return (rig, store, new ReminderClock(store, alerts, _time, Microsoft.Extensions.Logging.Abstractions.NullLogger<ReminderClock>.Instance), wire, alerts);
    }

    [Fact]
    public async Task One_that_breaks_does_not_hold_up_the_others_and_does_not_end_the_program()
    {
        var (rig, store, clock, wire, alerts) = await StartAsync();
        await using var _ = rig; using var __ = alerts;
        store.Add("Call Azlan", At("2026-12-24 14:30"), null); store.Add("Drink water", At("2026-12-24 14:30"), null);
        _time.Advance(TimeSpan.FromMinutes(10));
        var calls = 0; wire.Answer = () => ++calls == 1 ? throw new InvalidOperationException("nobody thought of this") : System.Net.HttpStatusCode.Created;
        await clock.LookAsync(default); Assert.Single(wire.Sent);
        // Not at once again, but after a minute. Then both are told, each one once.
        _time.Advance(ReminderClock.Look); await clock.LookAsync(default); Assert.Single(wire.Sent);
        _time.Advance(TimeSpan.FromMinutes(1)); for (var i = 0; i < 5; i++) { await clock.LookAsync(default); _time.Advance(ReminderClock.Look); }
        Assert.Equal(2, wire.Sent.Count); Assert.Equal(2, wire.Topics.Distinct().Count());
    }

    [Fact]
    public async Task The_phone_is_told_once_and_at_the_right_time()
    {
        var (rig, store, clock, wire, alerts) = await StartAsync();
        await using var _ = rig; using var __ = alerts;
        store.Add("Call Azlan", At("2026-12-24 14:30"), null);
        store.Add("Drink water", At("2026-12-24 14:30"), null);
        await clock.LookAsync(default);
        Assert.Empty(wire.Sent);
        _time.Advance(TimeSpan.FromMinutes(9.9));
        await clock.LookAsync(default);
        Assert.Empty(wire.Sent);
        _time.Advance(TimeSpan.FromMinutes(0.1));
        for (var i = 0; i < 5; i++) { await clock.LookAsync(default); _time.Advance(ReminderClock.Look); }
        // Two reminders, two alerts that stand side by side, and none twice.
        Assert.Equal(2, wire.Sent.Count); Assert.Equal(2, wire.Topics.Distinct().Count());
        Assert.All(store.All(), r => Assert.Equal("due", r.State));
        // A new program does not tell it again.
        await new ReminderClock(Store(), alerts, _time, Microsoft.Extensions.Logging.Abstractions.NullLogger<ReminderClock>.Instance).LookAsync(default);
        Assert.Equal(2, wire.Sent.Count);
        Assert.True(store.Tick(store.All()[0].Id)); Assert.Single(store.All()); Assert.False(store.Tick("nothing"));
    }

    [Fact]
    public async Task Without_internet_it_goes_on_trying_and_with_alerts_off_he_sees_it_in_the_app()
    {
        var (rig, store, clock, wire, alerts) = await StartAsync();
        await using var _ = rig; using var __ = alerts;
        wire.Answer = () => throw new HttpRequestException("no net");
        store.Add("Call Azlan", At("2026-12-24 14:30"), null);
        _time.Advance(TimeSpan.FromMinutes(10));
        for (var i = 0; i < 120; i++) { await clock.LookAsync(default); _time.Advance(ReminderClock.Look); }
        // Ten minutes without a net: still waiting, and no thousand tries.
        Assert.Equal("waiting", store.All()[0].State);
        var tries = 0; wire.Answer = () => { tries++; return System.Net.HttpStatusCode.Created; };
        _time.Advance(TimeSpan.FromMinutes(1));
        await clock.LookAsync(default); await clock.LookAsync(default);
        Assert.Equal(1, tries); Assert.Equal(("due", (string?)null), (store.All()[0].State, store.All()[0].Why));
        // The push service has trouble of its own for more than a day: then he sees it in the app, with the reason.
        store.Add("Pay the bill", At("2026-12-25 09:00"), null);
        wire.Answer = () => System.Net.HttpStatusCode.InternalServerError;
        _time.Advance(TimeSpan.FromHours(20)); await clock.LookAsync(default);
        Assert.Equal("waiting", store.All().Single(r => r.Text == "Pay the bill").State);
        _time.Advance(TimeSpan.FromHours(25)); await clock.LookAsync(default);
        Assert.Contains("500", store.All().Single(r => r.Text == "Pay the bill").Why, StringComparison.Ordinal);
        // Alerts off.
        alerts.TurnOff();
        store.Add("Sign", At("2026-12-30 09:00"), null);
        _time.Advance(TimeSpan.FromDays(6)); await clock.LookAsync(default);
        Assert.Equal(Alerts.Off, store.All().Single(r => r.Text == "Sign").Why);
    }

    [Fact]
    public async Task One_that_comes_back_goes_on_and_a_PC_that_was_off_tells_it_only_once()
    {
        var (rig, store, clock, wire, alerts) = await StartAsync();
        await using var _ = rig; using var __ = alerts;
        store.Add("Take the pills", At("2026-12-24 20:00"), new Every("day"));
        for (var day = 0; day < 3; day++) { _time.Advance(TimeSpan.FromHours(day == 0 ? 6 : 24)); await clock.LookAsync(default); await clock.LookAsync(default); }
        Assert.Equal(3, wire.Sent.Count);
        // Four days switched off.
        _time.Advance(TimeSpan.FromDays(4)); await clock.LookAsync(default); await clock.LookAsync(default);
        Assert.Equal(4, wire.Sent.Count);
        var one = Assert.Single(store.All());
        Assert.Equal(("due", At("2026-12-31 20:00")), (one.State, one.Clock));
        Assert.True(store.Tick(one.Id)); Assert.Equal("waiting", Assert.Single(store.All()).State);
    }

    [Fact]
    public async Task Deleted_while_its_alert_is_on_the_way_it_does_not_come_back()
    {
        var (rig, store, clock, wire, alerts) = await StartAsync();
        await using var _ = rig; using var __ = alerts;
        var (_, one) = store.Add("Call Azlan", At("2026-12-24 14:30"), new Every("day"));
        wire.Answer = () => { store.Remove([one.Id]); return System.Net.HttpStatusCode.Created; };
        _time.Advance(TimeSpan.FromMinutes(10)); await clock.LookAsync(default);
        Assert.Empty(store.All());
    }

    // ------------------------------------------------------------------ whole conversations, without any AI

    private sealed class NoBrain : ILanes
    {
        public Task<IBrain> PickAsync(bool wantMain, Action<string> tell, CancellationToken stop) => throw new ModelException("No AI is needed for this.");
        public Task<System.Text.Json.Nodes.JsonNode?> StateAsync(CancellationToken stop) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null);
        public Task<System.Text.Json.Nodes.JsonNode?> LeaveCardAsync(CancellationToken stop) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null);
    }

    private sealed class Talk : IDisposable
    {
        private readonly List<ChatLine> _lines = [];
        private readonly Agent _agent;
        private readonly ChatStore _chats;
        private readonly FakeTimeProvider _time;
        private readonly Approvals _asking;
        public readonly Trust Trust;
        public int Asked;
        public bool Yes = true;
        public Talk(AppPaths paths, FakeTimeProvider time, Reminders store)
        {
            var log = new ChainedLog(paths.Log, time);
            (_time, _chats, Trust, _asking) = (time, new ChatStore(paths, time, Microsoft.Extensions.Logging.Abstractions.NullLogger<ChatStore>.Instance), new Trust(paths), new Approvals(log, time));
            var tools = new Toolbox(paths, null!, new OwnHands(store));
            var none = new NoBrain();
            _agent = new Agent(none, new Talker(none, time), new Doer(tools, _asking, Trust, new Undoer(_chats, tools, Trust, log), log), time, log, store);
        }
        public async Task<string> SayAsync(string text)
        {
            var steps = new List<ChatLine>();
            var turn = new TurnContext("c", (kind, t, data) => { if (kind == "ask") { Asked++; var id = data!["id"]!.GetValue<string>(); _ = Task.Run(async () => { while (!_asking.Answer(id, Yes)) await Task.Delay(5); }); } },
                (t, data) => { steps.Add(new ChatLine(0, "did", t, default, null, data.ToJsonString())); return steps.Count; });
            _lines.Add(new ChatLine(0, "you", text, _time.GetUtcNow(), null));
            await _agent.WorkAsync(turn, [.. _lines], default).WaitAsync(TimeSpan.FromSeconds(20));
            _lines.AddRange(steps); _lines.Add(new ChatLine(0, "ai", turn.Answer.ToString(), _time.GetUtcNow(), null));
            return turn.Answer.ToString();
        }
        public void Dispose() => _chats.Dispose();
    }

    [Fact]
    public async Task He_sets_asks_moves_and_deletes_and_no_AI_is_needed()
    {
        var store = Store();
        using var talk = new Talk(_paths, _time, store);
        Assert.Equal("You have no reminders.", await talk.SayAsync("What reminders do I have?"));
        Assert.Equal("I will remind you on Friday, 25 December 2026, 09:00: Call Azlan.", await talk.SayAsync("Remind me tomorrow at 9 to call Azlan"));
        Assert.Equal(0, talk.Asked);
        // Without a time he is asked, and his next word is the answer.
        Assert.Equal("When shall I remind you? (buy milk)", await talk.SayAsync("Remind me to buy milk"));
        Assert.Equal("I will remind you on Thursday, 24 December 2026, 17:00: Buy milk.", await talk.SayAsync("5"));
        Assert.Contains("You named no exact time, so I took 09:00.", await talk.SayAsync("Remind me on Monday to pay the rent"), StringComparison.Ordinal);
        Assert.Equal("1. Thursday, 24 December 2026, 17:00: Buy milk\n2. Friday, 25 December 2026, 09:00: Call Azlan\n3. Monday, 28 December 2026, 09:00: Pay the rent", await talk.SayAsync("show my reminders"));
        Assert.Equal("Moved. I will remind you on Friday, 25 December 2026, 11:00: Call Azlan.", await talk.SayAsync("Move the reminder about Azlan to 11"));
        Assert.Equal("Moved. I will remind you on Tuesday, 29 December 2026, 09:00: Pay the rent.", await talk.SayAsync("Move reminder 3 to Tuesday"));
        // "The reminder" is the one that was spoken of last.
        Assert.Equal("Moved. I will remind you on Tuesday, 29 December 2026, 18:00: Pay the rent.", await talk.SayAsync("move the reminder to 6 pm"));
        Assert.Contains("I found no such reminder", await talk.SayAsync("Delete the reminder about the dentist"), StringComparison.Ordinal);
        Assert.StartsWith("Deleted: Buy milk", await talk.SayAsync("Delete reminder 1"), StringComparison.Ordinal);
        Assert.Equal("All 2 reminders are deleted.", await talk.SayAsync("Cancel all my reminders"));
        Assert.Empty(store.All());
    }

    [Fact]
    public async Task When_two_fit_he_is_asked_which_one()
    {
        var store = Store();
        using var talk = new Talk(_paths, _time, store);
        await talk.SayAsync("Remind me tomorrow at 9 to call Azlan"); await talk.SayAsync("Remind me tomorrow at 10 to call Ben");
        var asked = await talk.SayAsync("Delete the reminder to call");
        Assert.StartsWith("Which one?", asked, StringComparison.Ordinal); Assert.Contains("1. ", asked, StringComparison.Ordinal); Assert.Contains("2. ", asked, StringComparison.Ordinal);
        Assert.Equal(2, store.All().Count);
        Assert.StartsWith("Deleted: Call Ben", await talk.SayAsync("delete reminder 2"), StringComparison.Ordinal);
        Assert.StartsWith("I found no such reminder", await talk.SayAsync("delete reminder 5"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Several_at_once_several_languages_and_what_he_forbids()
    {
        var store = Store();
        using var talk = new Talk(_paths, _time, store);
        Assert.Equal("I will remind you on Friday, 25 December 2026, 09:00: Call Azlan.\n\nI will remind you on Friday, 25 December 2026, 17:00: Buy milk.", await talk.SayAsync("Remind me tomorrow at 9 to call Azlan and at 5 pm to buy milk"));
        Assert.Equal("Saya akan ingatkan anda pada Isnin, 28 Disember 2026, 10:00: Mesyuarat dengan Encik Razak.", await talk.SayAsync("Ingatkan saya hari Isnin pukul 10 pagi untuk mesyuarat dengan Encik Razak"));
        Assert.Equal("நினைவூட்டும் நேரம் வெள்ளி, 25 டிசம்பர் 2026, 08:00: பால் வாங்க.", await talk.SayAsync("நாளை காலை 8 மணிக்கு பால் வாங்க நினைவூட்டு"));
        Assert.StartsWith("I can remind you at a time, but not when something happens.", await talk.SayAsync("Remind me when the worker is finished"), StringComparison.Ordinal);
        Assert.StartsWith("Sunday, 20 December 2026, 09:00 is over already.", await talk.SayAsync("Remind me on 20 December to pay"), StringComparison.Ordinal);
        Assert.StartsWith("I see more than one time", await talk.SayAsync("Remind me to move the meeting from 3 pm to 4 pm"), StringComparison.Ordinal);
        Assert.Equal(4, store.All().Count);
        // He wants to be asked before every change, and says no.
        talk.Trust.Strict = true; talk.Yes = false;
        Assert.StartsWith("That was not done", await talk.SayAsync("Remind me tomorrow at 7 to run"), StringComparison.Ordinal);
        Assert.Equal((1, 4), (talk.Asked, store.All().Count));
    }

    /// <summary>What he wants to be reminded of is no order. "Delete the files" inside a reminder deletes nothing.</summary>
    [Fact]
    public async Task What_stands_in_a_reminder_is_not_done()
    {
        var store = Store();
        using var talk = new Talk(_paths, _time, store);
        Assert.Equal("I will remind you on Friday, 25 December 2026, 09:00: Delete the old files and send the invoice to Perdana.", await talk.SayAsync("Remind me tomorrow at 9 to delete the old files and send the invoice to Perdana."));
        Assert.Equal("I will remind you on Friday, 25 December 2026, 09:00: Copy a.txt to the desktop, then delete b.txt.", await talk.SayAsync("Remind me tomorrow at 9 to copy a.txt to the desktop, then delete b.txt"));
        Assert.Equal(2, store.All().Count);
    }
    [Theory]
    [InlineData("pay the electricity bill one day before it is due", true, "pay the electricity bill", -1, 0, "the electricity bill is due")]
    [InlineData("renew the domain two weeks before it expires", false, "renew the domain", -14, 0, "the domain expires")]
    [InlineData("two days before the domain has to be renewed", false, "The domain has to be renewed", -2, 0, "the domain has to be renewed")]
    [InlineData("1 day before the business licence ends", false, "The business licence ends", -1, 0, "the business licence ends")]
    [InlineData("two weeks before the tenancy ends to call Madam Goh", false, "call Madam Goh", -14, 0, "the tenancy ends")]
    [InlineData("call Madam Goh 2 weeks before the tenancy ends", false, "call Madam Goh", -14, 0, "the tenancy ends")]
    [InlineData("a month before the road tax of the van ends", false, "The road tax of the van ends", 0, -1, "the road tax of the van ends")]
    [InlineData("the day before the meeting with Azlan", false, "The meeting with Azlan", -1, 0, "the meeting with Azlan")]
    [InlineData("on the day the invoice 0147 is due to call Perdana", false, "call Perdana", 0, 0, "the invoice 0147 is due")]
    [InlineData("when the contract with Perdana ends", false, "The contract with Perdana ends", 0, 0, "the contract with Perdana ends")]
    [InlineData("before the licence expires", false, "The licence expires", -1, 0, "the licence expires")]
    [InlineData("3 days after the boat comes to pay the captain", false, "pay the captain", 3, 0, "the boat comes")]
    [InlineData("sehari sebelum lesen perniagaan tamat", false, "Lesen perniagaan tamat", -1, 0, "lesen perniagaan tamat")]
    [InlineData("2 days before I have to go to Penang", false, "I have to go to Penang", -2, 0, "I have to go to Penang")]
    [InlineData("one day before the licence ends", true, "The licence ends", -1, 0, "the licence ends")]
    public void A_day_that_stands_in_a_file(string about, bool timed, string deed, int days, int months, string what) => Assert.Equal(new ReminderOrder.Hanging(deed, days, months, what), ReminderOrder.HangsOn(about, timed));

    [Theory]
    [InlineData("when the exam is finished", false)]
    [InlineData("eat before the pill", true)]
    [InlineData("call Azlan about the invoice", false)]
    [InlineData("buy milk", false)]
    [InlineData("when it is done", false)]
    public void Nothing_hangs_on_a_day(string about, bool timed) => Assert.Null(ReminderOrder.HangsOn(about, timed));

    [Theory]
    [InlineData("the drawings are coming on the twenty third of december", "the drawings are coming on 23 December")]
    [InlineData("on the first of march at nine", "on 1 March at nine")]
    [InlineData("on december the twenty-fifth", "on 25 December")]
    [InlineData("twenty three december", "23 December")]
    [InlineData("on 7 january", "on 7 January")]
    [InlineData("the third time in may we may come", "the third time in may we may come")]
    [InlineData("On 5 March 2027", "On 5 March 2027")]
    public void Days_in_words(string said, string plain) => Assert.Equal(plain, When.DayWords(said));
}
