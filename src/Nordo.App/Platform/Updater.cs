// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Setup;
using Velopack;
using Velopack.Sources;

namespace Nordo.App.Platform;

/// <summary>Finds and fetches new versions. Installing waits for the user, so captions never stop mid-mission.</summary>
internal sealed class Updater(Log log)
{
    private readonly UpdateManager _manager = new(new GithubSource("https://github.com/TobyGlazebrook/NORDO", null, prerelease: true));
    private UpdateInfo? _ready;

    /// <returns>The new version, downloaded and ready to install, or null.</returns>
    public async Task<string?> FetchAsync()
    {
        try
        {
            if (!_manager.IsInstalled) return null;
            if (await _manager.CheckForUpdatesAsync() is not { } update) return null;
            await _manager.DownloadUpdatesAsync(update);
            _ready = update;
            return update.TargetFullRelease.Version.ToString();
        }
        catch (Exception e)
        {
            // Being offline, or having no release yet, mustn't get in the way.
            log.Write($"Update check failed: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    public void InstallAndRestart()
    {
        if (_ready is not null) _manager.ApplyUpdatesAndRestart(_ready.TargetFullRelease);
    }
}
