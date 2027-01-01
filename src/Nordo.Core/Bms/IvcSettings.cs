// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using System.Text.RegularExpressions;
using Nordo.Core.Radio;

namespace Nordo.Core.Bms;

/// <summary>
/// Reads and changes one line of "IVC Client.ini": offset, which moves UHF and VHF to different ears.
/// Everything else in the file is the pilot's own and is left alone.
/// </summary>
public static partial class IvcSettings
{
    public const string FileName = "IVC Client.ini";
    private const string Wanted = "offset = 2";

    public static StereoLayout ReadLayout(string path) =>
        !File.Exists(path) ? StereoLayout.Mixed : Layout(File.ReadAllText(path, Encoding.Latin1));

    internal static StereoLayout Layout(string text) => ActiveOffset().Match(text).Groups["value"].Value switch
    {
        "1" => new StereoLayout(true, Swapped: true, StereoLayout.IvcLeak),
        "2" => new StereoLayout(true, Swapped: false, StereoLayout.IvcLeak),
        _ => StereoLayout.Mixed,
    };

    /// <summary>Separates the radios, after making a backup beside the file.</summary>
    /// <returns>The line that was replaced, to give to <see cref="Undo"/>. Empty if there wasn't one.</returns>
    public static string Apply(string path)
    {
        var text = File.Exists(path) ? File.ReadAllText(path, Encoding.Latin1) : "";
        var backup = path + ".before-nordo";
        if (File.Exists(path) && !File.Exists(backup)) File.Copy(path, backup);

        var (changed, original) = Separate(text);
        File.WriteAllText(path, changed, Encoding.Latin1);
        return original;
    }

    /// <summary>Puts the original line back, keeping any other changes made since.</summary>
    public static void Undo(string path, string original)
    {
        if (File.Exists(path)) File.WriteAllText(path, Restore(File.ReadAllText(path, Encoding.Latin1), original), Encoding.Latin1);
    }

    internal static (string Text, string Original) Separate(string text)
    {
        // Prefer a line in use. Otherwise reuse the commented-out example that BMS ships with.
        var line = ActiveOffset().Match(text) is { Success: true } active ? active : CommentedOffset().Match(text);
        if (line.Success) return (text.Remove(line.Index, line.Length).Insert(line.Index, Wanted), line.Value);

        var newLine = text.Contains("\r\n") || text.Length == 0 ? "\r\n" : "\n";
        var gap = text.Length == 0 || text.EndsWith('\n') ? "" : newLine;
        return (text + gap + Wanted + newLine, "");
    }

    internal static string Restore(string text, string original)
    {
        // If the pilot has changed it since, it's theirs again.
        var line = OurOffset().Match(text);
        if (!line.Success) return text;
        return original.Length > 0
            ? text.Remove(line.Index, line.Length).Insert(line.Index, original)
            : text.Remove(line.Index, line.Length + LineEnd(text, line.Index + line.Length));
    }

    private static int LineEnd(string text, int at) =>
        at < text.Length && text[at] == '\r' && at + 1 < text.Length && text[at + 1] == '\n' ? 2 : at < text.Length ? 1 : 0;

    [GeneratedRegex(@"^[ \t]*offset[ \t]*=[ \t]*(?<value>[^\r\n]*?)[ \t]*(?=\r?$)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex ActiveOffset();

    [GeneratedRegex(@"^[ \t]*#[ \t]*offset[ \t]*=[^\r\n]*", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex CommentedOffset();

    [GeneratedRegex(@"^offset = 2(?=\r?$)", RegexOptions.Multiline)]
    private static partial Regex OurOffset();
}
