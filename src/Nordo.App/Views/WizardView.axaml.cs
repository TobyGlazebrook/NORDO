// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Nordo.App.ViewModels;
using Nordo.Core.Bms;

namespace Nordo.App.Views;

public sealed partial class WizardView : UserControl
{
    public WizardView() => InitializeComponent();

    private void OnLinkHelp(object? sender, RoutedEventArgs e) => _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(OpenFreqSettings.LinkPage));

    private async void OnChooseFolder(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not WizardViewModel wizard || TopLevel.GetTopLevel(this) is not { } top) return;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose your Falcon BMS folder" });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) wizard.UseFolder(path);
    }
}
