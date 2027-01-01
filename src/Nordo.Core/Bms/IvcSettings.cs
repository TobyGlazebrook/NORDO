// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text;
using System.Text.RegularExpressions;
using Nordo.Core.Radio;

namespace Nordo.Core.Bms;

/// <summary>The microphone line that Nordo wrote.</summary>
/// <param name="Original">The line it replaced. Empty if there wasn't one.</param>
/// <param name="File">The settings file it's in.</param>
public sealed record IvcChange(string Value, string Original, string File);

/// <summary>
/// Reads and changes two lines of "IVC Client.ini": offset, which moves UHF and VHF to different ears, and capture,
/// which chooses the microphone. Everything else in the file is the pilot's own and is left alone.
/// </summary>
public static class IvcSettings
{
    public const string FileName = "IVC Client.ini";
    private const string Offset = "offset";
    private const string Capture = "capture";
    private const string Separated = "2";

    public static StereoLayout ReadLayout(string path) =>
        !File.Exists(path) ? StereoLayout.Mixed : Layout(File.ReadAllText(path, Encoding.Latin1));

    internal static StereoLayout Layout(string text) => Value(text, Offset) switch
    {
        "1" => new StereoLayout(true, Swapped: true, StereoLayout.IvcLeak),
        "2" => new StereoLayout(true, Swapped: false, StereoLayout.IvcLeak),
        _ => StereoLayout.Mixed,
    };

    /// <summary>Separates the radios, after making a backup beside the file.</summary>
    /// <returns>The line that was replaced, to give to <see cref="Undo"/>. Empty if there wasn't one.</returns>
    public static string Apply(string path) => Change(path, Separate);

    public static string? ReadMicrophone(string path) =>
        File.Exists(path) && Value(File.ReadAllText(path, Encoding.Latin1), Capture) is { Length: > 0 } name ? name : null;

    /// <summary>Chooses the sound device that IVC listens to, after making a backup beside the file.</summary>
    /// <param name="before">Nordo's last change, if it hasn't been undone.</param>
    public static IvcChange SetMicrophone(string path, string device, IvcChange? before = null)
    {
        // Another copy of BMS, so put that one back first.
        if (before is not null && before.File != path) UndoMicrophone(before);
        var replaced = Change(path, text => Set(text, Capture, device));
        // Keep the pilot's own line, not one that Nordo wrote.
        var ours = before is not null && before.File == path && replaced == $"{Capture} = {before.Value}";
        return new IvcChange(device, ours ? before!.Original : replaced, path);
    }

    public static void UndoMicrophone(IvcChange change)
    {
        if (File.Exists(change.File)) File.WriteAllText(change.File, Restore(File.ReadAllText(change.File, Encoding.Latin1), Capture, change.Value, change.Original), Encoding.Latin1);
    }

    private static string Change(string path, Func<string, (string Text, string Original)> change)
    {
        var text = File.Exists(path) ? File.ReadAllText(path, Encoding.Latin1) : "";
        var backup = path + ".before-nordo";
        if (File.Exists(path) && !File.Exists(backup)) File.Copy(path, backup);

        var (changed, original) = change(text);
        File.WriteAllText(path, changed, Encoding.Latin1);
        return original;
    }

    /// <summary>Puts the original line back, keeping any other changes made since.</summary>
    public static void Undo(string path, string original)
    {
        if (File.Exists(path)) File.WriteAllText(path, Restore(File.ReadAllText(path, Encoding.Latin1), original), Encoding.Latin1);
    }

    internal static (string Text, string Original) Separate(string text) => Set(text, Offset, Separated);

    internal static string Restore(string text, string original) => Restore(text, Offset, Separated, original);

    private static (string Text, string Original) Set(string text, string key, string value)
    {
        var wanted = $"{key} = {value}";
        // Prefer a line in use. Otherwise reuse the commented-out example that BMS ships with.
        var line = Active(text, key) is { Success: true } active ? active : Commented(text, key);
        if (line.Success) return (text.Remove(line.Index, line.Length).Insert(line.Index, wanted), line.Value);

        var newLine = text.Contains("\r\n") || text.Length == 0 ? "\r\n" : "\n";
        var gap = text.Length == 0 || text.EndsWith('\n') ? "" : newLine;
        return (text + gap + wanted + newLine, "");
    }

    private static string Restore(string text, string key, string value, string original)
    {
        // If the pilot has changed it since, it's theirs again.
        var line = Regex.Match(text, $@"^{key} = {Regex.Escape(value)}(?=\r?$)", RegexOptions.Multiline);
        if (!line.Success) return text;
        return original.Length > 0
            ? text.Remove(line.Index, line.Length).Insert(line.Index, original)
            : text.Remove(line.Index, line.Length + LineEnd(text, line.Index + line.Length));
    }

    private static int LineEnd(string text, int at) =>
        at < text.Length && text[at] == '\r' && at + 1 < text.Length && text[at + 1] == '\n' ? 2 : at < text.Length ? 1 : 0;

    private static string Value(string text, string key) => Active(text, key).Groups["value"].Value;

    private static Match Active(string text, string key) =>
        Regex.Match(text, $@"^[ \t]*{key}[ \t]*=[ \t]*(?<value>[^\r\n]*?)[ \t]*(?=\r?$)", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    private static Match Commented(string text, string key) =>
        Regex.Match(text, $@"^[ \t]*#[ \t]*{key}[ \t]*=[^\r\n]*", RegexOptions.Multiline | RegexOptions.IgnoreCase);
}
