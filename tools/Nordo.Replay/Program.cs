// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Net;
using Nordo.Core.Captions;
using Nordo.Core.Setup;
using Nordo.Core.Speech;
using Nordo.Replay;

if (args.Length is < 1 or > 2 || !Directory.Exists(args[0]))
{
    Console.WriteLine("""
        Measures a test flight recorded by NordoBMS, then captions it again with the code as it is now.

          dotnet run -c Release --project tools/Nordo.Replay -- RECORDING_FOLDER [MODELS_FOLDER]

        Correct words.txt in the recording first. MODELS_FOLDER defaults to the one NordoBMS uses.
        """);
    return 1;
}

var recording = new Recording(args[0]);
var models = new ModelStore(args.Length > 1 ? args[1]
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NordoBMS-Data", "models"), new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
if (!models.Ready) await models.EnsureAsync(new Progress<DownloadProgress>(), CancellationToken.None);

var shown = recording.Shown();
var again = recording.Replay(models.Vad, session => new ParakeetRecognizer(models.Parakeet, session.Callsigns, 2));
var said = recording.Said();

Console.WriteLine($"Calls captioned: {shown.Count} while flying, {again.Count} now.");
foreach (var line in Report.Delays(recording.Events)) Console.WriteLine(line);
foreach (var line in recording.Events.Where(e => e.Kind == "lost")) Console.WriteLine($"Some of the recording is missing: {line.Text}.");
if (recording.Checked)
{
    if (shown.Count > 0) Console.WriteLine($"While flying: {Report.Accuracy(said, shown, recording.Callsigns)}");
    Console.WriteLine($"Now:          {Report.Accuracy(said, again, recording.Callsigns)}");
    Console.WriteLine($"Now, fixing near misses: {Report.Accuracy(said, recording.Fix(again), recording.Callsigns)}");
}
else Console.WriteLine("To see how accurate these are, correct words.txt in the recording's folder, then run this again.");
Console.WriteLine();
foreach (var line in again) Console.WriteLine($"{TimeSpan.FromSeconds(line.At):h\\:mm\\:ss}  {line.Radio,-7}  {line.Text}");
return 0;
