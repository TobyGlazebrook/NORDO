// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using System.Diagnostics;

namespace Nordo.Core.Setup;

/// <summary>A program that plays people's voices.</summary>
/// <param name="Process">Its program name, without .exe.</param>
public sealed record VoiceApp(string Process, string Name)
{
    public const string Srs = "SR-ClientRadio";

    private static readonly VoiceApp[] Known =
    [
        new("Discord", "Discord"), new("DiscordPTB", "Discord PTB"), new("DiscordCanary", "Discord Canary"),
        new("ts3client_win64", "TeamSpeak 3"), new("TeamSpeak", "TeamSpeak"), new("mumble", "Mumble"),
        new(Srs, "SimpleRadio"),
    ];

    // Parts of Windows that have a window, and voice clients with a choice of their own.
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
        { "explorer", "ApplicationFrameHost", "TextInputHost", "SystemSettings", "ShellExperienceHost", "IVC Client", "OpenFreq.Client", Srs, "NordoBMS" };

    public static VoiceApp For(string process) =>
        Known.FirstOrDefault(k => k.Process.Equals(process, StringComparison.OrdinalIgnoreCase)) ?? new VoiceApp(process, process);

    /// <summary>Voice apps that are running, then anything else with a window.</summary>
    public static IReadOnlyList<VoiceApp> Running()
    {
        var names = new List<string>();
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    // A voice app may be in the tray with no window.
                    if (IsKnown(process.ProcessName) || process.MainWindowHandle != IntPtr.Zero) names.Add(process.ProcessName);
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException) { } // It has just closed, or Windows won't say.
            }
        }
        return names.Where(n => !Hidden.Contains(n)).Distinct(StringComparer.OrdinalIgnoreCase).Select(For)
            .OrderByDescending(a => IsKnown(a.Process)).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool IsKnown(string process) => Known.Any(k => k.Process.Equals(process, StringComparison.OrdinalIgnoreCase));
}
