// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Nordo.App.ViewModels;

namespace Nordo.App.Views;

public sealed partial class RepliesView : UserControl
{
    private static readonly FilePickerFileType PhraseFile = new("NordoBMS phrases") { Patterns = ["*.json"] };

    public RepliesView() => InitializeComponent();

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } window || DataContext is not RepliesViewModel replies) return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open a phrase file", FileTypeFilter = [PhraseFile] });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) replies.Import(path);
    }

    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } window || DataContext is not RepliesViewModel replies) return;
        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save a phrase file",
            SuggestedFileName = "nordo-phrases.json",
            DefaultExtension = "json",
            FileTypeChoices = [PhraseFile],
        });
        if (file?.TryGetLocalPath() is { } path) replies.Export(path);
    }
}
