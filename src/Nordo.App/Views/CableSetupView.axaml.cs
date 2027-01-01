// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Avalonia.Controls;
using Avalonia.Interactivity;
using Nordo.Core.Audio;

namespace Nordo.App.Views;

public partial class CableSetupView : UserControl
{
    public CableSetupView() => InitializeComponent();

    private void OnDownload(object? sender, RoutedEventArgs e) =>
        _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(VirtualCable.DownloadPage));
}
