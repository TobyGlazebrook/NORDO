// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.Core.Setup;

/// <summary>
/// A short log for finding faults. It must never contain captions, callsigns or anything else people said,
/// because users are asked to share it.
/// </summary>
public sealed class Log(string path)
{
    private const long MaxBytes = 500_000;
    private readonly object _gate = new();

    public string Path => path;

    public void Write(string message)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes) File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
            catch (IOException) { } // A log that can't be written mustn't stop captions.
            catch (UnauthorizedAccessException) { }
        }
    }
}
