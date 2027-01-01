// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Nordo.App;
using Nordo.App.Platform;
using Nordo.Core.Audio;
using Nordo.Core.Bms;
using Nordo.Core.Captions;
using Nordo.Core.Radio;
using Nordo.Core.Replies;
using Nordo.Core.Setup;
using Nordo.Core.Speech;
using Vortice.DirectInput;
using Xunit;

namespace Nordo.Tests;

/// <summary>Real sound and key presses can't wait for a busy machine, so nothing else runs beside them.</summary>
[CollectionDefinition(nameof(RealTime), DisableParallelization = true)]
public sealed class RealTime;

/// <summary>Uses the real Windows voices and keyboard, so these run only there.</summary>
[Collection(nameof(RealTime))]
public class WindowsTests(ITestOutputHelper output)
{
    [Fact]
    public void Trims_silence_and_evens_out_volume()
    {
        var sound = new short[48000];
        for (var i = 20000; i < 30000; i++) sound[i] = (short)(i % 2 == 0 ? 5000 : -5000);
        var trimmed = WindowsVoice.Trim(new Speech(sound, [new(TimeSpan.Zero, 1), new(TimeSpan.FromMilliseconds(20000 / 48.0), 2)]));
        Assert.InRange(trimmed.Audio.Length, 10000, 15000);
        Assert.Equal(23000, trimmed.Audio.Max());
        Assert.Equal([0, 50], trimmed.Words.Select(w => Math.Round(w.Start.TotalMilliseconds)));
        Assert.Throws<InvalidOperationException>(() => WindowsVoice.Trim(new Speech(new short[100], [])));
    }

    [Fact]
    public void Speaks_with_a_Windows_voice()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        output.WriteLine($"Voices: {string.Join(", ", WindowsVoice.Installed())}");
        var clock = Stopwatch.StartNew();
        var normal = new WindowsVoice(() => new ReplySettings()).Render("Viper one two, copy");
        output.WriteLine($"{normal.Length.TotalSeconds:F2} seconds of speech, made in {clock.ElapsedMilliseconds} ms");
        Assert.InRange(normal.Length.TotalSeconds, 0.5, 5);
        foreach (var fuel in new[] { "four point niner", "three point two", "two point seven" })
        {
            clock.Restart();
            new WindowsVoice(() => new ReplySettings()).Render($"Viper one two, fuel {fuel}");
            output.WriteLine($"A phrase with a live value takes {clock.ElapsedMilliseconds} ms once the voice is loaded");
        }
        var fast = new WindowsVoice(() => new ReplySettings { Speed = 8 }).Render("Viper one two, copy");
        Assert.True(fast.Length < normal.Length);
    }

    [Theory]
    [InlineData(3.0, 16_000)]
    [InlineData(2.1769, 22_050)]
    [InlineData(1.0, 48_000)]
    [InlineData(2.6, 0)]
    public void Works_out_the_rate_of_the_voice(double stretch, int rate)
    {
        var lengths = new[] { 50, 80, 110, 64, 90 };
        var shapes = lengths.Select((length, i) => (TimeSpan.FromMilliseconds(lengths.Take(i).Sum() * stretch), TimeSpan.FromMilliseconds(length))).ToList();
        Assert.Equal(rate, WindowsVoice.OwnRate(shapes));
        Assert.Equal(0, WindowsVoice.OwnRate(shapes[..1]));
    }

    [Fact]
    public void Knows_when_each_word_is_said()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        if (!OperatingSystem.IsWindows()) return; // For the compiler.
        const string text = "Viper one two, copy";
        var timed = 0;
        foreach (var voice in WindowsVoice.Installed())
        foreach (var speed in new[] { 0, 5 })
        {
            var speech = new WindowsVoice(() => new ReplySettings { Voice = voice, Speed = speed }).Render(text);
            // The longest quiet part is the pause after the comma.
            var (gapEnd, longest, quiet) = (0, 0, 0);
            for (var i = 0; i < speech.Audio.Length; i++)
            {
                if (Math.Abs((int)speech.Audio[i]) < 600) quiet++;
                else
                {
                    if (quiet > longest) (gapEnd, longest) = (i, quiet);
                    quiet = 0;
                }
            }
            var copy = TimeSpan.FromSeconds(gapEnd / 48_000.0);
            output.WriteLine($"{voice} at speed {speed}: {speech.Length.TotalMilliseconds:F0} ms long, \"copy\" heard at {copy.TotalMilliseconds:F0} ms. {string.Join(", ", speech.Words.Select(w => $"{text[..w.End]} at {w.Start.TotalMilliseconds:F0} ms"))}");
            if (speech.Words.Count == 0) continue;
            timed++;
            Assert.True(speech.Words[^1].Start < speech.Length);
            Assert.Equal(["Viper", "Viper one", "Viper one two", "Viper one two, copy"], speech.Words.Select(w => text[..w.End].TrimEnd(',', ' ')));
            Assert.InRange((copy - speech.Words[^1].Start).TotalMilliseconds, -100, 200);
        }
        output.WriteLine($"Mouth shapes at speed 0: {MouthShapes(text)}"); // For when the rate can't be worked out.
        Assert.Equal(WindowsVoice.Installed().Count * 2, timed);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string MouthShapes(string text)
    {
        using var synthesizer = new System.Speech.Synthesis.SpeechSynthesizer();
        synthesizer.SetOutputToAudioStream(new MemoryStream(), new System.Speech.AudioFormat.SpeechAudioFormatInfo(48_000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen, System.Speech.AudioFormat.AudioChannel.Mono));
        var shapes = new System.Collections.Concurrent.ConcurrentQueue<string>();
        synthesizer.VisemeReached += (_, shape) => shapes.Enqueue($"{shape.AudioPosition.TotalMilliseconds:F0}+{shape.Duration.TotalMilliseconds:F0}");
        synthesizer.Speak(text);
        return string.Join(" ", shapes);
    }

    [Fact]
    public void Sees_keys_pressed_in_other_programs()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        const int f13 = 0x7C;
        var log = new List<string>();
        using var buttons = new WindowsButtons(GetDesktopWindow(), log.Add);
        buttons.FindControllers(); // There are none on the build machine, but this loads and calls DirectInput.
        Assert.Contains("Controllers found", Assert.Single(log));
        keybd_event(f13, 0, 0, 0);
        try
        {
            Assert.Contains(new Button("key:124", "F13"), buttons.Held(null));
            Assert.Single(buttons.Held(new HashSet<string> { "key:124" }));
            Assert.Empty(buttons.Held(new HashSet<string> { "key:125" }));
        }
        finally { keybd_event(f13, 0, 2, 0); }
        Assert.DoesNotContain(buttons.Held(null), b => b.Id == "key:124");
    }

    /// <summary>
    /// Everything but BMS and the voice client: real shared memory, real key presses read the way BMS reads them,
    /// and the real guard process.
    /// </summary>
    [Fact]
    public async Task Holds_a_key_that_DirectInput_sees_and_transmits()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        if (!OperatingSystem.IsWindows()) return; // For the compiler.
        var folder = Directory.CreateTempSubdirectory().FullName;
        var keyFile = Path.Combine(folder, "BMS - Test.key");
        // Ctrl + F14, which does nothing in Windows.
        await File.WriteAllTextAsync(keyFile, "SimTransmitCom1 -1 0 0X65 2 0 0 1 \"UHF\"\r\n", Stop);
        var bms = new FakeBms(keyFile);
        using var radios = Share(BmsMemory.RadioArea, bms.RadioBytes);
        using var strings = Share(BmsMemory.StringArea, bms.StringBytes);
        using var view = radios.CreateViewAccessor();

        using var input = DInput.DirectInput8Create();
        using var keyboard = input.CreateDevice(PredefinedDevice.SysKeyboard);
        keyboard.SetDataFormat<RawKeyboardState>();
        keyboard.SetCooperativeLevel(GetDesktopWindow(), CooperativeLevel.Background | CooperativeLevel.NonExclusive);
        keyboard.Acquire();
        var held = false;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        var game = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var state = keyboard.GetCurrentKeyboardState();
                var down = state.IsPressed(Key.F14) && state.IsPressed(Key.LeftControl);
                if (down != held) view.Write(196 + 8, held = down);
                await Task.Delay(5, CancellationToken.None);
            }
        }, CancellationToken.None);

        using var keys = new GuardedKeys(WindowsKeys.Set, Program);
        var player = new FakeOutput(() => held);
        var sender = new PushToTalkSender(new BmsTransmitter(BmsMemory.Windows, () => true, _ => false), () => player, keys);
        Assert.Equal(keyFile, BmsMemory.Windows.KeyFile());
        Assert.True(await sender.SendAsync(RadioName.Uhf, new short[48_000], Stop));
        Assert.True(player.HeldThroughout);
        await Task.Delay(100, Stop);
        Assert.False(held);
        output.WriteLine($"Ctrl + F14 is called {WindowsKeys.Name(new KeyPress(0x65, KeyModifiers.Ctrl))}, and Home {WindowsKeys.Name(new KeyPress(0xC7))}");

        // Closing the pipe is what happens when NordoBMS crashes.
        keys.Hold(new KeyPress(0x65, KeyModifiers.Ctrl), TimeSpan.FromMinutes(1));
        await Until(() => held);
        keys.Dispose();
        await Until(() => !held);
        await stop.CancelAsync();
        await game;
    }

    /// <summary>SimpleRadio reads the keyboard through DirectInput too, from behind DCS.</summary>
    [Fact]
    public async Task Holds_the_key_that_SimpleRadio_would_see()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        if (!OperatingSystem.IsWindows()) return; // For the compiler.
        // As Windows numbers them, and as DirectInput does.
        foreach (var (windows, expected) in new[]
        {
            (0x7C, Key.F13), (0x41, Key.A), (0x24, Key.Home), (0x21, Key.PageUp), (0x22, Key.PageDown), (0x23, Key.End), (0x2D, Key.Insert), (0x2E, Key.Delete),
            (0x25, Key.Left), (0x26, Key.Up), (0x27, Key.Right), (0x28, Key.Down), (0xA0, Key.LeftShift), (0xA1, Key.RightShift), (0xA2, Key.LeftControl),
            (0xA3, Key.RightControl), (0xA4, Key.LeftAlt), (0xA5, Key.RightAlt), (0x61, Key.NumberPad1), (0x6A, Key.Multiply), (0x6F, Key.Divide), (0x20, Key.Space),
        })
            Assert.Equal((expected, (int)expected), (expected, WindowsKeys.For(new Button($"key:{windows}", ""))?.Code));
        Assert.Null(WindowsKeys.For(new Button("key:44", "Print Screen")));
        Assert.Null(WindowsKeys.For(new Button("pad:1:1", "")));

        using var input = DInput.DirectInput8Create();
        using var keyboard = input.CreateDevice(PredefinedDevice.SysKeyboard);
        keyboard.SetDataFormat<RawKeyboardState>();
        keyboard.SetCooperativeLevel(GetDesktopWindow(), CooperativeLevel.Background | CooperativeLevel.NonExclusive);
        keyboard.Acquire();
        var heard = new SrsTransmissions();
        using var feed = SrsFeed.TryOpen(heard);
        Assert.NotNull(feed);
        using var srs = new FakeSrs(SrsFeed.Port);
        using var reports = FakeSrs.Repeat(() =>
        {
            srs.Transmitting = keyboard.GetCurrentKeyboardState().IsPressed(Key.F13);
            srs.Send();
        });
        await Until(() => heard.Now() is not null);
        using var keys = new GuardedKeys(WindowsKeys.Set, Program);
        var player = new FakeOutput(() => srs.Transmitting);
        var sender = new PushToTalkSender(new SrsTransmitter(heard, () => CableService.SpareKey, () => true), () => player, keys);
        Assert.True(await sender.SendAsync(RadioName.Unknown, new short[48_000], Stop));
        Assert.True(player.HeldThroughout);
        Assert.False(heard.Now()!.Selected!.Transmitting);
    }

    [Fact]
    public async Task The_key_comes_up_when_the_program_holding_it_is_killed()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        const int f15 = 0x7E;
        var key = new KeyPress(0x66);
        var script = $$"""
            $info = [Diagnostics.ProcessStartInfo]::new('{{Program}}', '{{KeyGuard.Argument}}')
            $info.RedirectStandardInput = $true; $info.UseShellExecute = $false
            $guard = [Diagnostics.Process]::Start($info)
            $guard.StandardInput.WriteLine('{{KeyGuard.HoldLine(key, TimeSpan.FromMinutes(1))}}'); $guard.StandardInput.Flush()
            Write-Output 'holding'; Start-Sleep 60
            """;
        using var parent = Process.Start(new ProcessStartInfo("pwsh", ["-NoProfile", "-Command", script]) { RedirectStandardOutput = true })!;
        Assert.Equal("holding", await parent.StandardOutput.ReadLineAsync(Stop));
        WindowsKeys.Set(key, down: true);
        await Until(() => GetAsyncKeyState(f15) < 0);
        await Task.Delay(500, Stop);
        Assert.True(GetAsyncKeyState(f15) < 0); // The guard waits for as long as it's needed.
        var clock = Stopwatch.StartNew();
        parent.Kill();
        await Until(() => GetAsyncKeyState(f15) >= 0);
        output.WriteLine($"The key came up {clock.ElapsedMilliseconds} ms after the program was killed");
    }

    /// <summary>Needs VB-CABLE, which the build machine installs.</summary>
    [Fact]
    public async Task Speech_goes_through_a_real_cable()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        if (!OperatingSystem.IsWindows()) return; // For the compiler.
        using var service = CableService.ForWindows(() => new ReplySettings());
        output.WriteLine($"Playback: {string.Join(", ", service.PlaybackDevices)}. Recording: {string.Join(", ", AudioDevice.Names(AudioDirection.Recording))}");
        Assert.SkipWhen(service.Find() is null, "Needs a virtual audio cable.");
        // From the same kind of thread as the app's windows, which Windows' sound devices are fussy about.
        var result = new TaskCompletionSource<(bool Works, string Message)>();
        var window = new Thread(() =>
        {
            try { result.SetResult(service.TestAsync().GetAwaiter().GetResult()); }
            catch (Exception e) { result.SetException(e); }
        });
        window.SetApartmentState(ApartmentState.STA);
        window.Start();
        var (works, message) = await result.Task;
        Assert.True(works, message);

        // A second device plays at real speed, so a 2 second reply takes about that long.
        var clock = Stopwatch.StartNew();
        await AudioDevice.Find(AudioDirection.Playback, service.Find()!.Value.Playback)!.PlayAsync(new short[96_000], Stop);
        Assert.InRange(clock.ElapsedMilliseconds, 1800, 3000);
    }

    /// <summary>The sound test at the end of setup, with the real capture path and speech model.</summary>
    [Fact]
    public async Task The_sound_test_in_setup_passes()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        if (!OperatingSystem.IsWindows()) return; // For the compiler.
        var folder = Environment.GetEnvironmentVariable("NORDO_MODELS");
        Assert.SkipWhen(folder is null || AudioDevice.Names(AudioDirection.Playback).Count == 0, "Needs a sound device and NORDO_MODELS.");
        var models = new ModelStore(folder, new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
        if (!models.Ready) await models.EnsureAsync(new Progress<DownloadProgress>(), Stop);
        // The timings show what went wrong if a call goes missing.
        var clock = Stopwatch.StartNew();
        var steps = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var result = await CaptureTest.RunAsync(models, 2, c => steps.Enqueue($"{clock.Elapsed.TotalSeconds:0.0}s {c.Id} {c.Radio} {c.State} {c.Text}"),
            id => steps.Enqueue($"{clock.Elapsed.TotalSeconds:0.0}s {id} removed"), Stop);
        foreach (var step in steps) output.WriteLine(step);
        output.WriteLine($"UHF: {result.Uhf}. VHF: {result.Vhf}. Guard: {result.Guard}. {result.Error}");
        Assert.True(result.Passed);
    }

    /// <summary>A whole captions session with IVC, apart from IVC and BMS themselves.</summary>
    [Fact]
    public async Task IVC_pilots_are_told_when_a_radio_is_off()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        Assert.SkipWhen(EndToEndTests.Folder is null, "NORDO_MODELS is not set.");
        var models = new ModelStore(EndToEndTests.Folder, new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
        if (!models.Ready) await models.EnsureAsync(new Progress<DownloadProgress>(), Stop);
        var folder = Directory.CreateTempSubdirectory().FullName;
        var bms = new FakeBms("a.key");
        using var ivc = FakeIvc.Start(folder);
        SessionStatus? status = null;
        var session = new CaptionSession(new Settings { VoiceClient = VoiceClient.Ivc }, models, new Log(Path.Combine(folder, "nordo.log")), memory: bms.Memory);
        session.StatusChanged += s => status = s;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        var running = session.RunAsync(stop.Token);
        await Until(() => status is { State: SessionState.Listening });
        Assert.Null(status!.Warning);
        bms.Set(RadioName.Uhf, 9999, on: false);
        await Until(() => status.Warning?.Contains("UHF radio is switched off") == true);
        bms.Set(RadioName.Uhf, 251_000, on: true);
        await Until(() => status.Warning is null);
        await stop.CancelAsync();
        await running;
    }

    /// <summary>Like Discord, this is two processes with one name, and the sound comes from the second.</summary>
    [Fact]
    public Task Captions_another_voice_app() => CaptionsPretendApp("FakeDiscord", new Settings { VoiceClient = VoiceClient.Other, OtherProcess = "FakeDiscord" },
        captions => Assert.All(captions, c => Assert.Equal((RadioName.Unknown, null), (c.Radio, c.RadioLabel))));

    /// <summary>The whole path for SimpleRadio, apart from SimpleRadio itself.</summary>
    [Fact]
    public async Task Captions_SimpleRadio_with_the_radio_and_speaker()
    {
        using var srs = new FakeSrs(SrsFeed.Port);
        // On guard, so this can't be mistaken for the sample calls' own radios.
        using var reports = FakeSrs.Repeat(() => srs.Send((2, true, Guid.Empty.ToString(), "Magic 1")));
        await CaptionsPretendApp("SR-ClientRadio", new Settings { VoiceClient = VoiceClient.Srs },
            captions => Assert.All(captions, c => Assert.Equal((RadioName.Guard, "R2 GUARD", "Magic 1"), (c.Radio, c.RadioLabel, c.Speaker?.Name))));
    }

    private async Task CaptionsPretendApp(string name, Settings settings, Action<IReadOnlyCollection<Caption>> check)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        if (!OperatingSystem.IsWindows()) return; // For the compiler.
        var models = EndToEndTests.Folder;
        Assert.SkipWhen(models is null || AudioDevice.Names(AudioDirection.Playback).Count == 0, "Needs a sound device and NORDO_MODELS.");
        var store = new ModelStore(models, new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
        if (!store.Ready) await store.EnsureAsync(new Progress<DownloadProgress>(), Stop);
        var folder = Directory.CreateTempSubdirectory().FullName;
        var program = Path.Combine(folder, name + ".exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"), program);
        var go = Path.Combine(folder, "go");
        var sound = Path.Combine(AppContext.BaseDirectory, "calls.wav");
        var child = Path.Combine(folder, "child.ps1");
        var loaded = Path.Combine(folder, "loaded");
        File.WriteAllText(child, $"$player = New-Object Media.SoundPlayer '{sound}'; $player.Load(); Set-Content '{loaded}' ''; while (!(Test-Path '{go}')) {{ Start-Sleep -Milliseconds 100 }}; $player.PlaySync()");
        var clock = Stopwatch.StartNew();
        using var parent = Process.Start(new ProcessStartInfo(program, $"-NoProfile -ExecutionPolicy Bypass -Command \"& '{program}' -NoProfile -ExecutionPolicy Bypass -File '{child}'\"") { CreateNoWindow = true })!;
        try
        {
            SessionStatus? status = null;
            var captions = new System.Collections.Concurrent.ConcurrentQueue<Caption>();
            var session = new CaptionSession(settings, store, new Log(Path.Combine(folder, "nordo.log")));
            session.StatusChanged += s => status = s;
            session.CaptionChanged += captions.Enqueue;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            var running = session.RunAsync(stop.Token);
            await Until(() => status is { State: SessionState.Listening });
            Assert.Null(status!.Warning);
            Assert.Equal(parent.Id, CaptionSession.FindProcess(name));
            // Windows can take many seconds to start a new program, which isn't what this tests.
            await Until(() => File.Exists(loaded), seconds: 60);
            output.WriteLine($"Player ready after {clock.ElapsedMilliseconds} ms");
            clock.Restart();
            File.WriteAllText(go, "");
            try { await Until(() => captions.Count(c => c.State == CaptionState.Final) >= 2); }
            finally { foreach (var caption in captions) output.WriteLine($"{caption.Id} {caption.Radio} {caption.State} {caption.Text}"); }
            output.WriteLine($"Two calls captioned {clock.ElapsedMilliseconds} ms after the sound was started");
            check(captions);

            // It closes, and captions wait for it to come back.
            parent.Kill(entireProcessTree: true);
            await Until(() => status is { State: SessionState.WaitingForClient });
            await stop.CancelAsync();
            await running;
        }
        finally { if (!parent.HasExited) parent.Kill(entireProcessTree: true); }
    }

    /// <summary>Needs a sound device, which the build machine gets from VB-CABLE.</summary>
    [Fact]
    public async Task Captions_a_sound_device()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        if (!OperatingSystem.IsWindows()) return; // For the compiler.
        var models = EndToEndTests.Folder;
        var device = AudioDevice.Names(AudioDirection.Playback).FirstOrDefault();
        Assert.SkipWhen(models is null || device is null, "Needs a sound device and NORDO_MODELS.");
        var store = new ModelStore(models, new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
        if (!store.Ready) await store.EnsureAsync(new Progress<DownloadProgress>(), Stop);
        var log = Path.Combine(Directory.CreateTempSubdirectory().FullName, "nordo.log");
        SessionStatus? status = null;
        var captions = new System.Collections.Concurrent.ConcurrentQueue<Caption>();
        var session = new CaptionSession(new Settings { VoiceClient = VoiceClient.Device, ListenDevice = device }, store, new Log(log));
        session.StatusChanged += s => status = s;
        session.CaptionChanged += captions.Enqueue;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        var running = session.RunAsync(stop.Token);
        await Until(() => status is { State: SessionState.Listening });
        using var player = Process.Start(new ProcessStartInfo("powershell.exe",
            $"-NoProfile -Command \"(New-Object Media.SoundPlayer '{Path.Combine(AppContext.BaseDirectory, "calls.wav")}').PlaySync()\"") { CreateNoWindow = true })!;
        try { await Until(() => captions.Count(c => c.State == CaptionState.Final) >= 2); }
        finally
        {
            player.Kill();
            foreach (var caption in captions) output.WriteLine($"{caption.Id} {caption.Radio} {caption.State} {caption.Text}");
        }
        Assert.All(captions, c => Assert.Equal(RadioName.Unknown, c.Radio));
        await stop.CancelAsync();
        await running;
        Assert.DoesNotContain(device, await File.ReadAllTextAsync(log, Stop));
    }

    [Fact]
    public async Task Waits_for_a_sound_device_to_be_connected()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows.");
        var folder = Directory.CreateTempSubdirectory().FullName;
        SessionStatus? status = null;
        var session = new CaptionSession(new Settings { VoiceClient = VoiceClient.Device, ListenDevice = "Not a real device" },
            new ModelStore(folder, new HttpClient()), new Log(Path.Combine(folder, "nordo.log")));
        session.StatusChanged += s => status = s;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        var running = session.RunAsync(stop.Token);
        await Task.Delay(1500, Stop);
        Assert.Equal((SessionState.WaitingForClient, "Waiting for Not a real device to be connected."), (status!.State, status.Message));
        await stop.CancelAsync();
        await running;
    }

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    private static string Program => Path.Combine(AppContext.BaseDirectory, "NordoBMS.exe");

    private static async Task Until(Func<bool> ready, int seconds = 20)
    {
        for (var i = 0; i < seconds * 40 && !ready(); i++) await Task.Delay(25);
        Assert.True(ready());
    }

    [SupportedOSPlatform("windows")]
    private static MemoryMappedFile Share(string name, byte[] bytes)
    {
        var file = MemoryMappedFile.CreateNew(name, bytes.Length);
        using var view = file.CreateViewStream();
        view.Write(bytes);
        return file;
    }

    private sealed class FakeOutput(Func<bool> held) : IAudioOutput
    {
        public bool HeldThroughout { get; private set; } = true;

        public async Task PlayAsync(short[] audio, CancellationToken ct)
        {
            for (var played = 0; played < audio.Length; played += 480)
            {
                HeldThroughout &= held();
                await Task.Delay(10, ct);
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();
}
