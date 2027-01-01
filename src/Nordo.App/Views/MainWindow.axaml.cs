// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Nordo.App.Views;

public sealed partial class MainWindow : Window
{
    private readonly AppController _app;

    public MainWindow(AppController app)
    {
        _app = app;
        InitializeComponent();
    }

    private async void OnOpenRecording(object? sender, RoutedEventArgs e)
    {
        if (_app.Recorder.Folder is { } folder && Directory.Exists(folder)) await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
    }

    private async void OnSaveDiagnostics(object? sender, RoutedEventArgs e)
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save the diagnostics file",
                SuggestedFileName = $"nordo-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip",
                DefaultExtension = "zip",
            });
            if (file is null) return;
            await using (var stream = await file.OpenWriteAsync()) await _app.ExportDiagnosticsAsync(stream);
            DiagnosticsResult.Text = "Saved.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            DiagnosticsResult.Text = $"The file couldn't be saved. {error.Message}";
        }
    }

    private async void OnOpenReports(object? sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri("https://github.com/TobyGlazebrook/NORDO/issues"));
}
