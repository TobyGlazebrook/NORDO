// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nordo.Core.Setup;

namespace Nordo.App.ViewModels;

/// <summary>For choosing whose settings to show.</summary>
public sealed record GameTab(Game Game)
{
    public string Name => Games.NameOf(Game);
}

/// <param name="Game">Null to follow the game being played.</param>
public sealed record GameChoice(Game? Game, string Name);
