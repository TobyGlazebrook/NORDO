// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using System.Diagnostics;

namespace Nordo.Core.Bms;

/// <summary>Old means it was probably printed for an earlier mission.</summary>
public enum BriefingState { NotUsed, NotPrinted, Unreadable, Old, Ready }

/// <summary>Whether the pilot has printed a briefing, and what was in it.</summary>
/// <param name="PrintedAt">Local time.</param>
public sealed record BriefingStatus(BriefingState State, Briefing? Briefing = null, DateTime? PrintedAt = null, string? Problem = null)
{
    // For when BMS isn't running, so there's no start time to compare with.
    private static readonly TimeSpan OldAfter = TimeSpan.FromHours(12);

    /// <param name="folder">The BMS folder, or null if it isn't known.</param>
    /// <param name="bmsStarted">Local time, or null if BMS isn't running.</param>
    public static BriefingStatus Check(string? folder, bool useBriefing, DateTime? bmsStarted, DateTime now)
    {
        if (!useBriefing || folder is null) return new BriefingStatus(BriefingState.NotUsed);
        try
        {
            var path = new BmsInstall(folder).BriefingFile;
            if (!File.Exists(path)) return new BriefingStatus(BriefingState.NotPrinted);

            var printed = File.GetLastWriteTime(path);
            try
            {
                var old = printed < bmsStarted || now - printed > OldAfter;
                return new BriefingStatus(old ? BriefingState.Old : BriefingState.Ready, Briefing.Load(path), printed);
            }
            catch (InvalidDataException e)
            {
                return new BriefingStatus(BriefingState.Unreadable, PrintedAt: printed, Problem: e.Message);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new BriefingStatus(BriefingState.Unreadable, Problem: e.Message);
        }
    }

    /// <returns>Local time, or null if BMS isn't running or Windows won't say.</returns>
    public static DateTime? FindBmsStart()
    {
        DateTime? started = null;
        foreach (var process in Process.GetProcessesByName("Falcon BMS"))
        {
            using (process)
            {
                try { started = process.StartTime; }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            }
        }
        return started;
    }
}
