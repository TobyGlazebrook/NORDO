// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.InteropServices;
using Nordo.App.Platform;
using Nordo.Core.Audio;
using Nordo.Core.Bms;
using Nordo.Core.Radio;
using Nordo.Core.Replies;

namespace Nordo.App;

/// <summary>The sound devices on this PC, so tests can pretend.</summary>
public interface ISoundDevices
{
    IReadOnlyList<string> Names(AudioDirection direction);
    IAudioOutput? Playback(string name);
    /// <summary>Records while <paramref name="during"/> runs.</summary>
    Task<short[]> RecordAsync(string name, Func<Task> during);
}

/// <summary>Sends replies through a virtual audio cable and a transmit key: BMS's for IVC and ordinary OpenFreq, or SimpleRadio's.</summary>
/// <param name="dcsInFront">Whether DCS or SimpleRadio has the keyboard.</param>
/// <param name="keyFor">The key a button is, or null if it isn't one that can be pressed.</param>
public sealed class CableService(Func<ReplySettings> settings, ISoundDevices sounds, BmsMemory memory, IKeys keys, Func<bool> bmsInFront,
    Func<bool>? dcsInFront = null, Func<Button, KeyPress?>? keyFor = null) : IDisposable
{
    private const int Rate = 48_000;
    private const int Heard = 1000;

    /// <summary>Few keyboards have an F13, so nothing else is likely to use it.</summary>
    public static readonly KeyPress SpareKey = new(0x64);

    /// <returns>The ends of the cable. The microphone is null if Windows doesn't have it turned on.</returns>
    public (string Playback, string? Microphone)? Find() =>
        VirtualCable.Playback(sounds.Names(AudioDirection.Playback), settings().Cable) is { } playback
            ? (playback, VirtualCable.Microphone(playback, sounds.Names(AudioDirection.Recording)))
            : null;

    public IReadOnlyList<string> PlaybackDevices => sounds.Names(AudioDirection.Playback);

    public IReplySender CreateSender(Func<RadioName, bool> busy) =>
        Sender(new BmsTransmitter(memory, bmsInFront, busy));

    internal IReplySender CreateSrsSender(SrsTransmissions srs) =>
        Sender(new SrsTransmitter(srs, () => settings().SrsKey is { } code ? new KeyPress(code) : null, dcsInFront ?? WindowsKeys.DcsInFront));

    private PushToTalkSender Sender(ITransmitter transmitter) =>
        new(transmitter, () => Find() is { } cable ? sounds.Playback(cable.Playback) : null, keys);

    public KeyPress? KeyFor(Button button) => (keyFor ?? WindowsKeys.For)(button);

    /// <summary>Presses <see cref="SpareKey"/> for long enough that SimpleRadio notices, while it waits for its new key.</summary>
    public async Task PressSpareKeyAsync()
    {
        var hold = TimeSpan.FromMilliseconds(500);
        await Task.Run(keys.Prepare);
        try
        {
            keys.Hold(SpareKey, hold);
            await Task.Delay(hold);
        }
        finally { keys.Release(SpareKey); }
    }

    /// <returns>Null for a radio with no key, or null altogether if BMS isn't running.</returns>
    public (KeyPress? Uhf, KeyPress? Vhf)? TransmitKeys()
    {
        if (memory.KeyFile() is not { } file) return null;
        try
        {
            var lines = File.ReadAllLines(file);
            return (KeyFile.TransmitKey(lines, RadioName.Uhf), KeyFile.TransmitKey(lines, RadioName.Vhf));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Plays a tone into one end and listens at the other, so nobody has to hear it.</summary>
    /// <returns>Whether it worked, and what to tell the user.</returns>
    public async Task<(bool Works, string Message)> TestAsync()
    {
        if (Find() is not { } cable) return (false, "There's no virtual audio cable on this PC.");
        if (cable.Microphone is null || sounds.Playback(cable.Playback) is not { } output)
            return (false, "The cable's microphone end is missing. Turn it on in Windows Settings, under System, Sound.");
        var tone = Enumerable.Range(0, Rate / 2).Select(i => (short)(12_000 * Math.Sin(2 * Math.PI * 440 * i / Rate))).ToArray();
        try
        {
            var heard = await sounds.RecordAsync(cable.Microphone, async () =>
            {
                await output.PlayAsync(tone, CancellationToken.None);
                await Task.Delay(300);
            });
            return heard.Any(s => Math.Abs((int)s) > Heard)
                ? (true, "The cable works.")
                : (false, "Sound went into the cable, but nothing came out. Check in Windows Settings, under System, Sound, that neither end is muted.");
        }
        catch (Exception e) when (e is InvalidOperationException or COMException)
        {
            return (false, e.InnerException is UnauthorizedAccessException
                ? "Windows stopped NordoBMS listening to the cable. In Windows Settings, under Privacy & security, Microphone, let desktop apps use the microphone."
                : e.Message);
        }
    }

    public void Dispose() => (keys as IDisposable)?.Dispose();

    public static CableService ForWindows(Func<ReplySettings> settings) =>
        new(settings, new WindowsSounds(), BmsMemory.Windows, new GuardedKeys(WindowsKeys.Set), WindowsKeys.BmsInFront);

    private sealed class WindowsSounds : ISoundDevices
    {
        public IReadOnlyList<string> Names(AudioDirection direction)
        {
            // Without working sound there's no cable, which the setup screen then says. Captions must still start.
            try { return OperatingSystem.IsWindows() ? AudioDevice.Names(direction) : []; }
            catch (Exception e) when (e is InvalidOperationException or COMException) { return []; }
        }

        public IAudioOutput? Playback(string name) =>
            OperatingSystem.IsWindows() && Names(AudioDirection.Playback).Contains(name) ? AudioDevice.Find(AudioDirection.Playback, name) : null;

        public async Task<short[]> RecordAsync(string name, Func<Task> during)
        {
            if (!OperatingSystem.IsWindows()) return [];
            var device = AudioDevice.Find(AudioDirection.Recording, name) ?? throw new InvalidOperationException("The cable was disconnected.");
            using var stop = new CancellationTokenSource();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var recording = device.RecordAsync(started.SetResult, stop.Token);
            try
            {
                if (await Task.WhenAny(started.Task, recording) == started.Task) await during();
            }
            finally { await stop.CancelAsync(); }
            return await recording;
        }
    }
}
