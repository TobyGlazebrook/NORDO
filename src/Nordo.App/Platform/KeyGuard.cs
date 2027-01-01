// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Globalization;
using Nordo.Core.Bms;
using Nordo.Core.Replies;

namespace Nordo.App.Platform;

/// <summary>
/// A second copy of NordoBMS that only lets go of a key. If NordoBMS crashes or hangs while it's holding BMS's
/// transmit key, the radio would otherwise stay open and block everyone else on it.
/// </summary>
internal static class KeyGuard
{
    public const string Argument = "--key-guard";
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(1);
    // Windows refuses key presses on its lock screen and when it asks for permission, so keep trying.
    private static readonly TimeSpan TryEvery = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan TryFor = TimeSpan.FromMinutes(5);

    public static string HoldLine(KeyPress key, TimeSpan atMost) =>
        string.Create(CultureInfo.InvariantCulture, $"hold {key.Code} {(int)key.Modifiers} {(int)atMost.TotalMilliseconds}");

    /// <summary>The key is up, so there's nothing to guard.</summary>
    public const string ReleasedLine = "released";
    /// <summary>The key wouldn't come up, so take over.</summary>
    public const string StuckLine = "stuck";

    /// <summary>Runs until NordoBMS closes its end of the pipe, which Windows also does when it crashes.</summary>
    /// <param name="release">Says whether the key is now up.</param>
    public static void Run(TextReader commands, Func<KeyPress, bool> release)
    {
        var gate = new object();
        KeyPress? held = null;
        void LetGo()
        {
            lock (gate)
            {
                if (held is not { } key) return;
                held = null;
                for (var tried = TimeSpan.Zero; !release(key) && tried < TryFor; tried += TryEvery) Thread.Sleep(TryEvery);
            }
        }

        using var tooLong = new Timer(_ => LetGo());
        while (commands.ReadLine() is { } line)
        {
            var parts = line.Split(' ');
            if (parts is ["hold", var code, var modifiers, var milliseconds])
            {
                lock (gate) held = new KeyPress(int.Parse(code, CultureInfo.InvariantCulture), (KeyModifiers)int.Parse(modifiers, CultureInfo.InvariantCulture));
                tooLong.Change(TimeSpan.FromMilliseconds(int.Parse(milliseconds, CultureInfo.InvariantCulture)) + Grace, Timeout.InfiniteTimeSpan);
            }
            else if (line == StuckLine) LetGo();
            else
            {
                lock (gate) held = null;
            }
        }
        LetGo();
    }
}

/// <summary>Presses keys, telling the guard before each one goes down.</summary>
/// <param name="set">Moves a key down or up, and says whether it worked.</param>
/// <param name="program">This program, or null for the one that's running.</param>
internal sealed class GuardedKeys(Func<KeyPress, bool, bool> set, string? program = null) : IKeys, IDisposable
{
    private readonly Lock _gate = new();
    private Process? _guard;

    public void Prepare()
    {
        lock (_gate) StartIfNeeded();
    }

    public void Hold(KeyPress key, TimeSpan atMost)
    {
        lock (_gate)
        {
            StartIfNeeded();
            _guard!.StandardInput.WriteLine(KeyGuard.HoldLine(key, atMost));
            _guard.StandardInput.Flush();
            if (!set(key, true)) throw new InvalidOperationException("Windows refused the key press.");
        }
    }

    public void Release(KeyPress key)
    {
        lock (_gate)
        {
            var up = set(key, false);
            if (_guard is null) return;
            try
            {
                _guard.StandardInput.WriteLine(up ? KeyGuard.ReleasedLine : KeyGuard.StuckLine);
                _guard.StandardInput.Flush();
            }
            catch (IOException) { } // The guard has gone.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_guard is null) return;
            try { _guard.StandardInput.Close(); } // Which ends it.
            catch (IOException) { }
            _guard.Dispose();
            _guard = null;
        }
    }

    private void StartIfNeeded()
    {
        if (_guard is { HasExited: false }) return;
        _guard?.Dispose();
        _guard = null;
        _guard = Process.Start(new ProcessStartInfo(program ?? Environment.ProcessPath!, KeyGuard.Argument) { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true })
            ?? throw new InvalidOperationException("The part of NordoBMS that releases the transmit key couldn't start.");
    }
}
