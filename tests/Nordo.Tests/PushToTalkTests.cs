// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.App;
using Nordo.App.Platform;
using Nordo.Core.Audio;
using Nordo.Core.Bms;
using Nordo.Core.Radio;
using Nordo.Core.Replies;
using Xunit;

namespace Nordo.Tests;

public sealed class PushToTalkTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;
    private readonly FakeBms _bms;
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public PushToTalkTests()
    {
        var keys = Path.Combine(_folder, "BMS - Mine.key");
        File.WriteAllText(keys, FakeBms.Keys);
        _bms = new FakeBms(keys);
    }

    private PushToTalkSender Sender(bool inFront = true) => new(new BmsTransmitter(_bms.Memory, () => inFront, _ => false), () => _bms, _bms);

    private async Task<string> RefusalAsync(PushToTalkSender? sender = null, RadioName radio = RadioName.Uhf)
    {
        var refusal = await Assert.ThrowsAsync<ReplyRefusedException>(() => (sender ?? Sender()).SendAsync(radio, new short[4800], Stop));
        Assert.Null(_bms.Held);
        return refusal.Message;
    }

    [Fact]
    public async Task Holds_the_right_key_while_it_talks()
    {
        Assert.True(await Sender().SendAsync(RadioName.Uhf, new short[4800], Stop));
        Assert.True(await Sender().SendAsync(RadioName.Vhf, new short[4800], Stop));
        Assert.Equal([new KeyPress(0xC7), new KeyPress(0x58, KeyModifiers.Shift | KeyModifiers.Ctrl)], _bms.Pressed);
        Assert.Equal(9600, _bms.Played);
        Assert.Null(_bms.Held);
    }

    [Fact]
    public async Task Presses_nothing_when_it_could_not_work()
    {
        Assert.Contains("isn't the window in front", await RefusalAsync(Sender(inFront: false)));
        Assert.Contains("no virtual audio cable", await RefusalAsync(new PushToTalkSender(new BmsTransmitter(_bms.Memory, () => true, _ => false), () => null, _bms)));
        Assert.Contains("UHF or VHF", await RefusalAsync(radio: RadioName.Guard));
        _bms.Transmit(RadioName.Vhf, true);
        Assert.True(Sender().IsBusy(RadioName.Uhf));
        Assert.Contains("already transmitting", await RefusalAsync());
        _bms.Transmit(RadioName.Vhf, false);
        Assert.False(Sender().IsBusy(RadioName.Uhf));
        _bms.Set(RadioName.Uhf, 9999, on: false);
        Assert.Contains("UHF radio is switched off", await RefusalAsync());
        _bms.InCockpit = false;
        Assert.Contains("only work in the cockpit", await RefusalAsync());
        _bms.Running = false;
        Assert.Contains("only work in the cockpit", await RefusalAsync());
        Assert.Empty(_bms.Pressed);
    }

    [Fact]
    public async Task Lets_go_when_BMS_does_not_answer_or_stops()
    {
        _bms.IgnoresKeys = true;
        Assert.Contains("didn't start transmitting", await RefusalAsync());
        Assert.Equal(0, _bms.Played);
        _bms.IgnoresKeys = false;
        _bms.WhilePlaying = () => _bms.Transmit(RadioName.Uhf, false);
        Assert.Contains("partway through", await RefusalAsync());
    }

    [Fact]
    public async Task Cancelling_lets_go_at_once()
    {
        using var stop = new CancellationTokenSource();
        _bms.WhilePlaying = stop.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sender().SendAsync(RadioName.Uhf, new short[480_000], stop.Token));
        Assert.Null(_bms.Held);
    }

    [Theory]
    [InlineData("SimTransmitCom1 -1 0 0XFFFFFFFF 0 0 0 1 \"Not set\"")]
    [InlineData("SimTransmitCom1 2 -1 -2 0 0x0 -1 \"A joystick button\"")]
    [InlineData("SimTransmitCom1 -1 0 0X21 0 0X2E 4 1 \"Needs another key first\"")]
    [InlineData("#SimTransmitCom1 -1 0 0X21 0 0 0 1 \"Commented out\"")]
    [InlineData("SimTransmitCom2 -1 0 0X21 0 0 0 1 \"The other radio\"")]
    [InlineData("SimTransmitCom1 nonsense")]
    [InlineData("")]
    public void Ignores_lines_it_cannot_press(string line) => Assert.Null(KeyFile.TransmitKey([line], RadioName.Uhf));

    [Fact]
    public void The_guard_lets_go_if_NordoBMS_stops()
    {
        var released = new List<KeyPress>();
        var refusals = 0;
        bool Release(KeyPress key)
        {
            if (refusals-- > 0) return false;
            released.Add(key);
            return true;
        }
        var hold = KeyGuard.HoldLine(new KeyPress(0xC7, KeyModifiers.Alt), TimeSpan.FromSeconds(5));
        KeyGuard.Run(new StringReader(hold), Release);
        Assert.Equal([new KeyPress(0xC7, KeyModifiers.Alt)], released);

        released.Clear();
        KeyGuard.Run(new StringReader($"{hold}\n{KeyGuard.ReleasedLine}\n"), Release);
        Assert.Empty(released);

        // Windows can refuse, such as on the lock screen, so it must keep trying.
        refusals = 3;
        KeyGuard.Run(new StringReader($"{hold}\n{KeyGuard.StuckLine}\n{KeyGuard.ReleasedLine}\n"), Release);
        Assert.Single(released);
    }

    [Fact]
    public async Task Stops_when_another_window_comes_in_front()
    {
        var inFront = true;
        _bms.WhilePlaying = () => inFront = false;
        var sender = new PushToTalkSender(new BmsTransmitter(_bms.Memory, () => inFront, _ => false), () => _bms, _bms);
        var refusal = await Assert.ThrowsAsync<ReplyRefusedException>(() => sender.SendAsync(RadioName.Uhf, new short[480_000], Stop));
        Assert.Contains("came in front", refusal.Message);
        Assert.Null(_bms.Held);
    }

    [Fact]
    public async Task Says_when_BMS_keeps_transmitting()
    {
        _bms.MissesRelease = true;
        Assert.Contains("still transmitting on UHF", await RefusalAsync());
    }

    [Fact]
    public void Undoes_the_microphone_in_the_right_copy_of_BMS()
    {
        var (a, b) = (Path.Combine(_folder, "a.ini"), Path.Combine(_folder, "b.ini"));
        File.WriteAllText(a, "capture = Headset A\n");
        File.WriteAllText(b, "capture = Headset B\n");
        var change = IvcSettings.SetMicrophone(a, "Cable");
        change = IvcSettings.SetMicrophone(a, "Cable", change);
        Assert.Equal("capture = Headset A", change.Original);
        change = IvcSettings.SetMicrophone(b, "Cable", change);
        Assert.Equal("capture = Headset A\n", File.ReadAllText(a));

        // The pilot chose another by hand, so that's the one to go back to.
        File.WriteAllText(b, "capture = New headset\n");
        change = IvcSettings.SetMicrophone(b, "Cable", change);
        IvcSettings.UndoMicrophone(change);
        Assert.Equal("capture = New headset\n", File.ReadAllText(b));
    }

    [Fact]
    public async Task The_guard_lets_go_if_NordoBMS_hangs()
    {
        using var pipe = new System.IO.Pipes.AnonymousPipeServerStream();
        using var end = new System.IO.Pipes.AnonymousPipeClientStream(pipe.GetClientHandleAsString());
        var released = new TaskCompletionSource<KeyPress>();
        var running = Task.Run(() => KeyGuard.Run(new StreamReader(end), released.TrySetResult), Stop);
        var writer = new StreamWriter(pipe) { AutoFlush = true };
        await writer.WriteLineAsync(KeyGuard.HoldLine(new KeyPress(30), TimeSpan.Zero));
        Assert.Equal(new KeyPress(30), await released.Task.WaitAsync(TimeSpan.FromSeconds(5), Stop));
        pipe.Dispose();
        await running;
    }

    [Fact]
    public void Warns_about_radios_that_are_off_or_turned_down()
    {
        string? Problem() => CockpitRadio.Problem(_bms.Memory.Cockpit()!.Radios);
        Assert.Null(Problem());
        // BMS adds the intercom knob to each radio's volume, so take it off again.
        _bms.Intercom = 2000;
        _bms.Set(RadioName.Vhf, 126_000, on: true, knob: 2100);
        Assert.Null(Problem());
        _bms.Intercom = 100;
        Assert.Contains("VHF radio is turned down", Problem());
        _bms.Set(RadioName.Uhf, 9999, on: false);
        Assert.Contains("UHF radio is switched off in the cockpit and VHF is turned down", Problem());
        _bms.Set(RadioName.Vhf, 9999, on: false);
        Assert.Contains("Both radios are switched off", Problem());
    }

    [Fact]
    public void Fills_in_live_values_only_in_the_cockpit()
    {
        var filled = PhraseText.Fill("Fuel {fuel}, angels {angels}, heading {heading}, bullseye {bullseye}", name => _bms.Memory.Flight()?.Value(name));
        Assert.Equal("Fuel 5.2, angels 21, heading 005, bullseye 090 for 30", filled.Shown);
        Assert.Equal("Fuel five point two, angels 21, heading zero zero five, bullseye zero niner zero for 30", filled.Spoken);
        _bms.InCockpit = false;
        Assert.Equal(Flight.Names.Order(), PhraseText.Fill("{fuel} {angels} {heading} {bullseye}", name => _bms.Memory.Flight()?.Value(name)).Missing.Order());
    }

    [Fact]
    public void Survives_memory_that_makes_no_sense()
    {
        var random = new Random(1);
        for (var i = 0; i < 2000; i++)
        {
            var bytes = new byte[random.Next(400)];
            random.NextBytes(bytes);
            var memory = new BmsMemory(_ => bytes);
            memory.KeyFile();
            memory.Cockpit();
            memory.Flight();
        }
    }

    [Fact]
    public async Task Finds_and_tests_the_cable()
    {
        var sounds = new FakeSounds { Names = { [AudioDirection.Playback] = ["Speakers"], [AudioDirection.Recording] = ["Microphone"] } };
        using var service = new CableService(() => new ReplySettings(), sounds, _bms.Memory, _bms, () => true);
        Assert.Null(service.Find());
        Assert.Contains("no virtual audio cable", (await service.TestAsync()).Message);

        sounds.Names[AudioDirection.Playback] = ["Speakers", "CABLE Input (VB-Audio Virtual Cable)"];
        Assert.Contains("microphone end is missing", (await service.TestAsync()).Message);
        sounds.Names[AudioDirection.Recording] = ["CABLE Output (VB-Audio Virtual Cable)", "Microphone"];
        Assert.Equal(("CABLE Input (VB-Audio Virtual Cable)", "CABLE Output (VB-Audio Virtual Cable)"), service.Find());
        Assert.Contains("nothing came out", (await service.TestAsync()).Message);
        sounds.Loudness = 9000;
        Assert.True((await service.TestAsync()).Works);
        Assert.Equal((new KeyPress(0xC7), new KeyPress(0x58, KeyModifiers.Shift | KeyModifiers.Ctrl)), service.TransmitKeys());
    }

    [Fact]
    public void Sets_the_IVC_microphone_and_puts_it_back()
    {
        const string shipped = "#duplex = 0\r\n#capture = sound_device\r\n#offset = 0\r\n";
        var path = Path.Combine(_folder, IvcSettings.FileName);
        foreach (var before in new[] { shipped, "capture = Headset (2- USB (x))\r\n", "tone = 0", "" })
        {
            File.WriteAllText(path, before);
            var change = IvcSettings.SetMicrophone(path, "CABLE Output (VB-Audio Virtual Cable)");
            Assert.Equal("CABLE Output (VB-Audio Virtual Cable)", IvcSettings.ReadMicrophone(path));
            // The other change NordoBMS makes must not get in the way.
            var offset = IvcSettings.Apply(path);
            IvcSettings.UndoMicrophone(change);
            IvcSettings.Undo(path, offset);
            Assert.Equal(before.TrimEnd(), File.ReadAllText(path).TrimEnd());
        }
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}

/// <param name="output">Where sound goes, or null to throw it away.</param>
internal sealed class FakeSounds(IAudioOutput? output = null) : ISoundDevices
{
    public Dictionary<AudioDirection, IReadOnlyList<string>> Names { get; } = [];
    public short Loudness { get; set; }

    IReadOnlyList<string> ISoundDevices.Names(AudioDirection direction) => Names[direction];
    public IAudioOutput? Playback(string name) => output ?? new Silent();

    public async Task<short[]> RecordAsync(string name, Func<Task> during)
    {
        await during();
        return [0, Loudness, 0];
    }

    private sealed class Silent : IAudioOutput
    {
        public Task PlayAsync(short[] audio, CancellationToken ct) => Task.CompletedTask;
    }
}
