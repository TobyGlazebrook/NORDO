// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Runtime.Versioning;

namespace Nordo.Core.Audio;

/// <summary>Captures everything played to one sound device. Stops by itself if the device goes away or its settings change.</summary>
[SupportedOSPlatform("windows")]
public sealed class DeviceLoopback(string device) : IAudioSource
{
    private readonly LoopbackStream _stream = new(AudioDevice.Activate(AudioDirection.Playback, device), AudioDevice.HalfSecond);

    public void Run(Action<short[]> onAudio, CancellationToken ct) => _stream.Run(onAudio, ct);

    public void Dispose() => _stream.Dispose();
}
