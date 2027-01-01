// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using Nordo.Core.Replies;

namespace Nordo.Core.Setup;

/// <summary>What the pilot plays. Each has its own voice app, callsigns, reply buttons and overlay position.</summary>
public enum Game { Bms, Dcs, Other }

public static class Games
{
    public static Game Of(VoiceClient client) => client switch
    {
        VoiceClient.Ivc or VoiceClient.OpenFreq => Game.Bms,
        VoiceClient.Srs => Game.Dcs,
        _ => Game.Other,
    };

    public static string NameOf(Game game) => game switch { Game.Bms => "Falcon BMS", Game.Dcs => "DCS World", _ => "Other games" };

    /// <summary>Whether this is the game's own program. NordoBMS can't know that for other games.</summary>
    public static bool IsProgram(Game game, string process) => game switch
    {
        Game.Bms => process.StartsWith("Falcon BMS", StringComparison.OrdinalIgnoreCase),
        Game.Dcs => process.Equals("DCS", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };
}

/// <summary>One game's settings, kept here while another game is being played.</summary>
public sealed record GameSettings
{
    /// <summary>False once the pilot says they don't play it. The rest is kept in case they do again.</summary>
    public bool Plays { get; init; } = true;
    public VoiceClient VoiceClient { get; init; }
    public string OwnCallsign { get; init; } = "";
    public IReadOnlyList<string> Callsigns { get; init; } = [];
    public IReadOnlyList<Bind> Binds { get; init; } = [];
    public int? OverlayX { get; init; }
    public int? OverlayY { get; init; }
}

/// <param name="Running">The game itself.</param>
/// <param name="VoiceRunning">Its voice app, or sound device.</param>
public readonly record struct GameSighting(bool Running, bool VoiceRunning, bool InFront)
{
    /// <summary>A voice app is often left open after a flight, so the game counts for more.</summary>
    internal int Strength => (Running ? 2 : 0) + (VoiceRunning ? 1 : 0);
}

/// <summary>Works out which game is being played. Something must be seen twice running, so a program that's starting or closing doesn't cause a switch back and forth.</summary>
public sealed class GameFollower
{
    private Game? _seen;

    /// <returns>The game to change to, or null to stay.</returns>
    public Game? Next(Game current, IReadOnlyDictionary<Game, GameSighting> seen)
    {
        var best = Best(current, seen);
        var again = best == _seen;
        _seen = best;
        return again && best != current ? best : null;
    }

    private static Game Best(Game current, IReadOnlyDictionary<Game, GameSighting> seen)
    {
        var strongest = seen.Values.Max(s => s.Strength);
        if (strongest == 0) return current;
        var equal = seen.Where(s => s.Value.Strength == strongest).ToList();
        // When nothing else decides it, the window in front does, then whatever was already chosen.
        return equal.OrderByDescending(s => s.Value is { Running: true, InFront: true }).ThenByDescending(s => s.Key == current).First().Key;
    }

    /// <summary>Looks at which of the pilot's games and voice apps are running.</summary>
    public static IReadOnlyDictionary<Game, GameSighting> Look(Settings settings, IReadOnlyCollection<string> processes, Func<Game, bool> inFront, Func<string, bool> deviceConnected) =>
        settings.Games.ToDictionary(game => game, game =>
        {
            var its = settings.For(game);
            return new GameSighting(processes.Any(p => Games.IsProgram(game, p)),
                its.VoiceClient == VoiceClient.Device ? deviceConnected(its.ListenDevice) : processes.Contains(its.ProcessName, StringComparer.OrdinalIgnoreCase),
                inFront(game));
        });

    public static IReadOnlyCollection<string> RunningProcesses()
    {
        var names = new List<string>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try { names.Add(process.ProcessName); }
                catch (InvalidOperationException) { } // It has just closed.
            }
        }
        return names;
    }
}
