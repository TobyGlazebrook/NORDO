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

    public static string HoldLine(KeyPress key, TimeSpan atMost) =>
        string.Create(CultureInfo.InvariantCulture, $"hold {key.Code} {(int)key.Modifiers} {(int)atMost.TotalMilliseconds}");

    public const string ReleaseLine = "release";

    /// <summary>Runs until NordoBMS closes its end of the pipe, which Windows also does when it crashes.</summary>
    public static void Run(TextReader commands, Action<KeyPress> release)
    {
        var gate = new object();
        KeyPress? held = null;
        void LetGo()
        {
            lock (gate)
            {
                if (held is { } key) release(key);
                held = null;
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
            else
            {
                lock (gate) held = null;
            }
        }
        LetGo();
    }
}

/// <summary>Presses keys, telling the guard before each one goes down.</summary>
/// <param name="program">This program, or null for the one that's running.</param>
internal sealed class GuardedKeys(Action<KeyPress, bool> set, string? program = null) : IKeys, IDisposable
{
    private readonly Lock _gate = new();
    private Process? _guard;

    public void Hold(KeyPress key, TimeSpan atMost)
    {
        lock (_gate)
        {
            if (_guard is null or { HasExited: true }) Start();
            _guard!.StandardInput.WriteLine(KeyGuard.HoldLine(key, atMost));
            _guard.StandardInput.Flush();
            set(key, true);
        }
    }

    public void Release(KeyPress key)
    {
        lock (_gate)
        {
            if (_guard is null) return; // Nothing was pressed.
            set(key, false);
            try
            {
                _guard.StandardInput.WriteLine(KeyGuard.ReleaseLine);
                _guard.StandardInput.Flush();
            }
            catch (IOException) { } // The guard has gone, and the key is already up.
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

    private void Start()
    {
        _guard?.Dispose();
        _guard = Process.Start(new ProcessStartInfo(program ?? Environment.ProcessPath!, KeyGuard.Argument) { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true })
            ?? throw new InvalidOperationException("The part of NordoBMS that releases the transmit key couldn't start.");
    }
}
