// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Nordo.Core.Bms;
using Nordo.Core.Radio;
using Nordo.Core.Replies;

namespace Nordo.Tests;

/// <summary>Shares the same memory as BMS, and transmits while its key is held.</summary>
internal sealed class FakeBms : IKeys, IAudioOutput
{
    public const string Keys = """
        # A comment
        SimTransmitCom1 2 -1 -2 0 0x0 -1 "COMMS Switch Up - UHF"
        SimTransmitCom1 -1 0 0XC7 0 0 0 1 "COMM: UHF Transmit"
        SimTransmitCom2 -1 0 0X58 3 0XFFFFFFFF 0 1 "COMM: VHF Transmit"
        """;

    private readonly byte[] _radios = new byte[1000];
    private readonly byte[] _flight = new byte[1000];
    private readonly byte[] _strings;

    public FakeBms(string keyFile)
    {
        _strings = Strings((0, @"C:\Falcon BMS 4.38\Bin\x64\Falcon BMS.exe"), (1, keyFile), (29, "F-16CM-52"),
            (33, "NP:1,WP,1.0,2.0,0.0,0.0;"), (33, "NP:20,CB,1000000.0,2000000.0,0.0,0.0;"));
        // 30 miles east of the bullseye.
        foreach (var (at, value) in new[] { (0, 1_000_000f), (4, 2_182_284f), (8, -21_400f), (72, 4_870f), (76, 360f), (188, 4.6f) })
            BitConverter.TryWriteBytes(_flight.AsSpan(at), value);
        InCockpit = true;
        Set(RadioName.Uhf, 251_000, on: true);
        Set(RadioName.Vhf, 126_000, on: true);
        Set(RadioName.Guard, 243_000, on: true);
        Memory = new BmsMemory(name => !Running ? null : name == BmsMemory.RadioArea ? (byte[])_radios.Clone() : name == BmsMemory.FlightArea ? _flight : name == BmsMemory.StringArea ? _strings : null);
    }

    public byte[] RadioBytes => _radios;
    public byte[] StringBytes => _strings;
    public BmsMemory Memory { get; }
    public bool Running { get; set; } = true;
    public bool IgnoresKeys { get; set; }
    public bool MissesRelease { get; set; }
    public Action? WhilePlaying { get; set; }
    public KeyPress? Held { get; private set; }
    public List<KeyPress> Pressed { get; } = [];
    public int Played { get; private set; }

    public bool InCockpit { set => _radios[235] = (byte)(value ? 1 : 0); }
    public int Intercom { set => BinaryPrimitives.WriteInt32LittleEndian(_radios.AsSpan(240), value); }

    public void Set(RadioName radio, int khz, bool on, int knob = 0)
    {
        var bytes = _radios.AsSpan(At(radio));
        BinaryPrimitives.WriteInt32LittleEndian(bytes, khz);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[4..], knob);
        bytes[9] = (byte)(on ? 1 : 0);
    }

    public void Transmit(RadioName radio, bool on) => _radios[At(radio) + 8] = (byte)(on ? 1 : 0);

    public void Prepare() { }

    public void Hold(KeyPress key, TimeSpan atMost)
    {
        Assert(Held is null);
        Held = key;
        Pressed.Add(key);
        if (!IgnoresKeys) Transmit(key.Code == 0xC7 ? RadioName.Uhf : RadioName.Vhf, true);
    }

    public void Release(KeyPress key)
    {
        Held = null;
        if (MissesRelease) return;
        Transmit(RadioName.Uhf, false);
        Transmit(RadioName.Vhf, false);
    }

    public async Task PlayAsync(short[] audio, CancellationToken ct)
    {
        Assert(Held is not null); // Otherwise nobody would hear it.
        WhilePlaying?.Invoke();
        await Task.Delay(audio.Length / 48, ct);
        Played += audio.Length;
    }

    private static int At(RadioName radio) => 196 + 12 * ((int)radio - 1);

    private static void Assert(bool condition) => Xunit.Assert.True(condition);

    private static byte[] Strings(params (int Id, string Text)[] strings)
    {
        var area = new MemoryStream();
        foreach (var number in new[] { 5, strings.Length, 0 }) area.Write(BitConverter.GetBytes(number));
        foreach (var (id, text) in strings)
        {
            area.Write(BitConverter.GetBytes(id));
            area.Write(BitConverter.GetBytes(text.Length));
            area.Write(Encoding.Latin1.GetBytes(text + "\0"));
        }
        return area.ToArray();
    }
}

/// <summary>A program called IVC Client that does nothing for a minute.</summary>
internal sealed class FakeIvc : IDisposable
{
    private readonly Process _process;

    private FakeIvc(Process process) => _process = process;

    /// <param name="called">Another name makes it some other voice app. Starting the same one twice is allowed.</param>
    public static FakeIvc Start(string folder, string called = "IVC Client")
    {
        var (source, name, arguments) = OperatingSystem.IsWindows()
            ? (Path.Combine(Environment.SystemDirectory, "ping.exe"), called + ".exe", "-n 60 127.0.0.1")
            : ("/bin/sleep", called, "60");
        var copy = Path.Combine(folder, name);
        if (!File.Exists(copy)) File.Copy(source, copy);
        return new FakeIvc(Process.Start(new ProcessStartInfo(copy, arguments) { CreateNoWindow = true })!);
    }

    public int Id => _process.Id;

    public void Dispose()
    {
        _process.Kill();
        _process.WaitForExit();
        _process.Dispose();
    }
}
