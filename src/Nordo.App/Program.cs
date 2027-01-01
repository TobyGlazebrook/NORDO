// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using Avalonia;
using Nordo.App.Platform;
using Nordo.Core.Bms;
using Nordo.Core.Setup;
using Velopack;

namespace Nordo.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is [KeyGuard.Argument])
        {
            KeyGuard.Run(Console.In, key => WindowsKeys.Set(key, down: false));
            return 0;
        }

        // Must come before anything else: the installer runs the app briefly to finish installing and uninstalling.
        var installer = VelopackApp.Build();
        if (OperatingSystem.IsWindows()) installer.OnBeforeUninstallFastCallback(_ => CleanUp());
        installer.Run();

        using var single = new Mutex(true, "NordoBMS.SingleInstance", out var first);
        if (!first) return 0;

        var log = new Log(AppPaths.Log);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Write($"Crashed: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => log.Write($"Background fault: {e.Exception.GetBaseException().Message}");

        // BMS should always get the processor first.
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (System.ComponentModel.Win32Exception) { }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();

    /// <summary>Puts IVC's settings back and removes the large speech model. Windows allows this only a few seconds.</summary>
    private static void CleanUp()
    {
        try
        {
            var settings = new SettingsStore(AppPaths.Settings).Load();
            if (settings is { BmsFolder: { } folder, IvcOriginalOffset: { } original })
                IvcSettings.Undo(new BmsInstall(folder).IvcSettingsFile, original);
            if (settings is { BmsFolder: { } bms, IvcMicrophone: { } microphone })
                IvcSettings.UndoMicrophone(new BmsInstall(bms).IvcSettingsFile, microphone);
            if (Directory.Exists(AppPaths.Models)) Directory.Delete(AppPaths.Models, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Nothing useful can be shown here.
    }
}
