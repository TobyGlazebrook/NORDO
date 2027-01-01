// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Nordo.Core.Bms;

/// <summary>A Falcon BMS folder and the files in it that Nordo uses.</summary>
public sealed partial record BmsInstall(string Folder)
{
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(Folder));
    public string IvcSettingsFile => Path.Combine(Folder, "Bin", "x64", "IVC", IvcSettings.FileName);
    public bool HasIvc => Directory.Exists(Path.GetDirectoryName(IvcSettingsFile));
    public string BriefingFile => Path.Combine(BriefingsFolder(), "briefing.txt");

    public static bool IsValid(string? folder) =>
        folder is not null && Directory.Exists(Path.Combine(folder, "Bin")) && Directory.Exists(Path.Combine(folder, "User"));

    /// <summary>Installs that BMS has registered with Windows, newest version first.</summary>
    public static IReadOnlyList<BmsInstall> Find()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var found = new List<(string Key, BmsInstall Install)>();
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var root = machine.OpenSubKey(@"SOFTWARE\Benchmark Sims");
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            using var key = root!.OpenSubKey(name);
            if (key?.GetValue("baseDir") is string folder && IsValid(folder)) found.Add((name, new BmsInstall(folder)));
        }
        return found.OrderByDescending(f => f.Key, StringComparer.OrdinalIgnoreCase).Select(f => f.Install).DistinctBy(i => i.Folder).ToList();
    }

    /// <summary>The user's config file is read last by BMS, so it wins.</summary>
    private string BriefingsFolder()
    {
        foreach (var file in new[] { "Falcon BMS User.cfg", "Falcon BMS.cfg" })
        {
            var path = Path.Combine(Folder, "User", "Config", file);
            if (!File.Exists(path)) continue;
            var match = BriefingsDirectory().Match(File.ReadAllText(path));
            if (match.Success && match.Groups[1].Value.Trim() is { Length: > 0 } folder) return Path.Combine(Folder, folder);
        }
        return Path.Combine(Folder, "User", "Briefings");
    }

    [GeneratedRegex("""^\s*set\s+g_sBriefingsDirectory\s+"?([^"\r\n/]*)""", RegexOptions.Multiline)]
    private static partial Regex BriefingsDirectory();
}
