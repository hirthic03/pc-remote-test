using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace PcRemote.Gateway.Tests;

/// <summary>The ears around the speech engine: what they pass on, and what they do when the engine falls over, hangs or talks nonsense. The engine itself is measured with real speech, see tests/voice.</summary>
public sealed class EarsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pcr-ears-").FullName;
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UnixEpoch);
    private Ears _ears = null!;
    public void Dispose() { _ears?.Dispose(); Rig.Sweep(_root); }

    private const string Engine = """
        const fs = require('fs'), [, , mood, model] = process.argv; let room = Buffer.alloc(0), n = 0;
        fs.appendFileSync(model + '.starts', 'x');
        const starts = fs.readFileSync(model + '.starts', 'utf8').length;
        if (mood === 'dead') process.exit(1);
        if (mood === 'bad model') { console.log(JSON.stringify({ ready: false, why: 'Not a model.' })); process.exit(1); }
        console.log(JSON.stringify({ ready: true }));
        process.stdin.on('data', (d) => { room = Buffer.concat([room, d]); for (;;) {
          const at = room.indexOf(10); if (at < 0) return; const ask = JSON.parse(room.subarray(0, at)); if (room.length < at + 1 + ask.bytes) return;
          room = room.subarray(at + 1 + ask.bytes); n++;
          if (mood === 'crash always' || (mood === 'crash once' && starts === 1)) process.exit(9);
          if (mood === 'hang once' && starts === 1) return;
          if (mood === 'nonsense') { console.log('%%%'); continue; }
          if (mood === 'cannot') { console.log(JSON.stringify({ why: 'The speech engine could not work on this: x' })); continue; }
          console.log(JSON.stringify({ text: `piece ${n} of ${ask.bytes} in ${ask.language}, ${ask.names}`, language: 'en', sure: 0.9 }));
        } });
        """;

    private Ears Make(string mood)
    {
        var (script, model) = (Path.Combine(_root, "engine.js"), Path.Combine(_root, "model.bin"));
        File.WriteAllText(script, Engine); File.WriteAllText(model, "");
        return _ears = new Ears(new EarsSettings { Model = model, Threads = 2, Exe = "node", Args = [script, mood] }, _time, NullLogger.Instance);
    }
    private int Starts => File.ReadAllText(Path.Combine(_root, "model.bin.starts")).Length;

    [Fact]
    public async Task One_piece_after_the_other_and_one_engine_for_all()
    {
        var ears = Make("");
        await ears.WakeAsync(default);
        var said = await Task.WhenAll(Enumerable.Range(1, 5).Select(i => ears.HearAsync(new byte[32000 * i], "ms", "Azlan.", default)));
        Assert.Equal(Enumerable.Range(1, 5).Select(i => $"of {32000 * i} in ms, Azlan."), said.Select(s => s["text"]!.GetValue<string>()[8..]).Order(Comparer<string>.Create((a, b) => a.Length != b.Length ? a.Length - b.Length : string.CompareOrdinal(a, b))));
        Assert.Equal(1, Starts); Assert.True(ears.Awake);
        // Not needed for ten minutes: its memory goes back to the PC. The next word starts it again.
        _time.Advance(TimeSpan.FromMinutes(9)); ears.Tick(); Assert.True(ears.Awake);
        _time.Advance(TimeSpan.FromMinutes(2)); ears.Tick(); Assert.False(ears.Awake);
        await ears.HearAsync(new byte[3200], "en", "", default); Assert.Equal(2, Starts);
    }

    [Theory]
    [InlineData("crash once", null, 2)]
    [InlineData("crash always", "Please type this one", 2)]
    [InlineData("nonsense", "Please type this one", 2)]
    [InlineData("cannot", "could not work on this", 1)]
    [InlineData("dead", "could not open its model", 1)]
    [InlineData("bad model", "Not a model.", 1)]
    public async Task What_goes_wrong(string mood, string? why, int starts)
    {
        var ears = Make(mood);
        if (why is null) Assert.StartsWith("piece 1", (await ears.HearAsync(new byte[3200], "auto", "", default))["text"]!.GetValue<string>(), StringComparison.Ordinal);
        else Assert.Contains(why, (await Assert.ThrowsAsync<PipeException>(() => ears.HearAsync(new byte[3200], "auto", "", default))).Message, StringComparison.Ordinal);
        Assert.Equal(starts, Starts);
    }

    [Fact]
    public async Task He_gives_up_while_it_hangs_and_the_next_word_is_heard()
    {
        var ears = Make("hang once");
        using var stop = new CancellationTokenSource(700);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ears.HearAsync(new byte[3200], "en", "", stop.Token));
        Assert.False(ears.Awake);
        Assert.StartsWith("piece 1", (await ears.HearAsync(new byte[3200], "en", "", default))["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_cannot_be_speech_is_refused()
    {
        var ears = Make("");
        await Assert.ThrowsAsync<PipeException>(() => ears.HearAsync(new byte[3], "en", "", default));
        await Assert.ThrowsAsync<PipeException>(() => ears.HearAsync(new byte[Ears.Rate * 2 * 61], "en", "", default));
        await Assert.ThrowsAsync<PipeException>(() => ears.HearAsync(new byte[320], "de", "", default));
        using var none = new Ears(new EarsSettings { Model = Path.Combine(_root, "not there") }, _time, NullLogger.Instance);
        Assert.False(none.There);
        Assert.Contains("not on this PC", (await Assert.ThrowsAsync<PipeException>(() => none.WakeAsync(default))).Message, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ what is a voice

    private static float[] Tone(double seconds, double loud, double noise, double from = 0, double to = double.MaxValue)
    {
        var (all, dice) = (new float[(int)(seconds * 16000)], new Random(1));
        // Loud and quiet in turn, as syllables are.
        for (var i = 0; i < all.Length; i++) { var t = i / 16000.0; all[i] = (float)((t >= from && t < to ? loud * Math.Sin(2 * Math.PI * 180 * t) * (0.55 + 0.45 * Math.Sin(2 * Math.PI * 4 * t)) : 0) + noise * (dice.NextDouble() * 2 - 1)); }
        return all;
    }

    [Theory]
    [InlineData(0.3, 0.001, true)] [InlineData(0.02, 0.0002, true)] [InlineData(0.004, 0.00005, true)] [InlineData(0.3, 0.02, true)]
    [InlineData(0, 0.0001, false)] [InlineData(0, 0.01, false)] [InlineData(0, 0.2, false)] [InlineData(0, 0, false)]
    public void A_voice_is_found_loud_or_quiet_and_noise_is_none(double loud, double noise, bool voice)
    {
        var (seconds, _) = Sound.Voice(Tone(5, loud, noise, 1, 4));
        if (voice) Assert.InRange(seconds, 1.4, 3.6); else Assert.InRange(seconds, 0, 0.24);
    }

    [Fact]
    public void A_click_is_no_voice_and_a_quiet_one_is_raised()
    {
        var click = Tone(3, 0, 0.0005); for (var i = 0; i < 300; i++) click[20000 + i] = 0.8f;
        Assert.InRange(Sound.Voice(click).Seconds, 0, 0.24);
        var quiet = Tone(3, 0.004, 0.00003); Sound.Raise(quiet, Sound.Voice(quiet).Loudest);
        Assert.InRange(quiet.Max(), 0.08f, 0.96f);
        var loud = Tone(3, 0.9, 0.001); Sound.Raise(loud, Sound.Voice(loud).Loudest); Assert.InRange(loud.Max(), 0.8f, 0.96f);
    }

    [Theory]
    [InlineData(" Copy notes dot txt to my desktop.", "Copy notes.txt to my desktop.")]
    [InlineData("Open budget dot XLSX", "Open budget.xlsx")]
    [InlineData("Send an email to azlan at perdana dot com dot my", "Send an email to azlan@perdana.com.my")]
    [InlineData("Email Azlan dot Omar at Perdana.my that we come at three", "Email azlan.omar@perdana.my that we come at three")]
    [InlineData("Meet me at 3 at the office", "Meet me at 3 at the office")]
    [InlineData("[BLANK_AUDIO]", "")] [InlineData("Thank you for watching!", "")] [InlineData("Terima kasih kerana menonton", "")] [InlineData(" (soft music) ", "")]
    [InlineData("Delete the file. Delete the file. Delete the file. Delete the file. Delete the file.", "Delete the file")]
    [InlineData("Dilarang merosakkan tapak dengan menanda. Dilarang merosakkan tapak dengan menanda.", "Dilarang merosakkan tapak dengan menanda.")]
    [InlineData("move the reports to the archive folder move the reports to the archive folder", "move the reports to the archive folder")]
    [InlineData("These theories look at people. They want RM 2.50 for it. These theories look at people. They want RM 2.50 for it. These theories look", "These theories look at people. They want RM 2.50 for it.")]
    [InlineData("untuk membentuk kristal, kata pengkaji di universiti itu berkata pengkaji di universiti itu", "untuk membentuk kristal, kata pengkaji di universiti itu")]
    [InlineData("Send it to the office in Ipoh and copy it to the office in Penang", "Send it to the office in Ipoh and copy it to the office in Penang")]
    [InlineData("Copy one two three and one two three", "Copy one two three and one two three")]
    [InlineData("Delete it. Delete it now. Yes. Yes.", "Delete it. Delete it now. Yes. Yes.")]
    [InlineData("Azlan, Nurul Izzah, Perdana Holdings", "")]
    [InlineData("Remind me tomorrow at 9 to call Azlan", "Remind me tomorrow at 9 to call Azlan")]
    [InlineData("நாளை காலை 9 மணிக்கு நினைவூட்டு", "நாளை காலை 9 மணிக்கு நினைவூட்டு")]
    public void What_was_heard_is_put_as_he_would_have_typed_it(string heard, string right) => Assert.Equal(right, Heard.Right(heard, "Azlan, Nurul Izzah, Perdana Holdings.", 3));

    [Theory]
    [InlineData("id", "ms")] [InlineData("ms", "ms")] [InlineData("ta", "ta")] [InlineData("ml", "ta")] [InlineData("en", "en")] [InlineData("de", "en")] [InlineData(null, "en")]
    public void He_speaks_three_languages(string? heard, string meant) => Assert.Equal(meant, Ears.Nearest(heard));

    [Fact]
    public void Where_nobody_speaks_it_is_quiet()
    {
        var s = new float[16000 * 6];
        for (var i = 0; i < 16000 * 3; i++) s[i] = (float)(0.2 * Math.Sin(i / 9.0));
        Assert.True(Sound.Loudest(s, 1, 2) > 0.1); Assert.True(Sound.Loudest(s, 4, 6) < 0.001); Assert.True(Sound.Loudest(s, 2.8, 5) > 0.1); Assert.Equal(0, Sound.Loudest(s, 8, 9));
    }
}
