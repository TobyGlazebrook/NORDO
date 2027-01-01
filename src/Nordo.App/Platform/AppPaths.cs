// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nordo.App.Platform;

internal static class AppPaths
{
    // Not the folder the app is installed in, because updating and uninstalling replace that one.
    private static readonly string Data = Environment.GetEnvironmentVariable("NORDO_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NordoBMS-Data");

    public static string Settings => Path.Combine(Data, "settings.json");
    public static string Log => Path.Combine(Data, "nordo.log");
    public static string Models => Path.Combine(Data, "models");
    /// <summary>Uninstalling leaves these alone. Not in Documents, which Windows often copies to OneDrive.</summary>
    public static string Recordings => Environment.GetEnvironmentVariable("NORDO_DATA") is { } data ? Path.Combine(data, "recordings")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "NordoBMS recordings");
    public static string TestCalls => Path.Combine(AppContext.BaseDirectory, "Assets", "test-calls.wav");
}
