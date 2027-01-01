# Third-party notices

Nordo is licensed under MPL-2.0. The parts below keep their own licences. None of them is stored in this repo except the sample recordings and the lines of OpenFreq quoted in the patch.

| Part | How it's used | Licence |
| --- | --- | --- |
| [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) | NuGet package for speech recognition | Apache-2.0 |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime) | Included in the sherpa-onnx package | MIT |
| [Silero VAD](https://github.com/snakers4/silero-vad) | Finds speech; downloaded on first run | MIT |
| [Parakeet TDT 0.6B v2](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v2) by NVIDIA | Default speech model, in sherpa-onnx's ONNX conversion; downloaded on first run | CC BY 4.0 |
| [Whisper small.en](https://github.com/openai/whisper) by OpenAI | Optional speech model; downloaded when chosen | MIT |
| [Streaming Zipformer](https://huggingface.co/Zengwei/icefall-asr-librispeech-streaming-zipformer-2023-05-17) | Optional speech model; downloaded when chosen | Apache-2.0 |
| [LibriTTS-R](http://www.openslr.org/141/) voices, through [Piper](https://github.com/rhasspy/piper) | Generated the speech in `spike/samples/calls.wav` and `src/Nordo.App/Assets/test-calls.wav`, which was then filtered and mixed with noise | CC BY 4.0 (dataset) |
| [xUnit](https://github.com/xunit/xunit) and its Visual Studio runner | NuGet packages for unit tests | Apache-2.0 |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) | NuGet packages for the app's windows and overlay | MIT |
| [SkiaSharp](https://github.com/mono/SkiaSharp) and [HarfBuzzSharp](https://github.com/mono/SkiaSharp) | Included by Avalonia, for drawing and text | MIT |
| [.NET Community Toolkit](https://github.com/CommunityToolkit/dotnet) (MVVM) | NuGet package for the app's screens | MIT |
| [VB-CABLE](https://vb-audio.com/Cable/) by VB-Audio | Optional virtual audio cable for replies; the user downloads it from VB-Audio | Donationware |
| [bms-sm](https://crates.io/crates/bms-sm) | Reference for where BMS shares fuel, heading and the bullseye; none of its code is used | MIT |
| [Velopack](https://github.com/velopack/velopack) | NuGet package and build tool for the installer and updates | MIT |
| [System.Speech](https://github.com/dotnet/runtime) | NuGet package for speaking replies with Windows voices | MIT |
| [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) (DirectInput) and [SharpGenTools](https://github.com/SharpGenTools/SharpGenTools) | NuGet packages for reading HOTAS buttons | MIT |
| [.NET runtime](https://github.com/dotnet/runtime) | Included in the installer | MIT |
| [OpenFreq](https://github.com/UOAF/OpenFreq) | `integrations/openfreq/companion-link.patch` changes its client; it is downloaded and built by whoever wants it | MPL-2.0 |
| [Microsoft.NET.Test.Sdk](https://github.com/microsoft/vstest) | NuGet package for unit tests | MIT |

`ProcessLoopback.cs`, in the spike and the app, follows the approach of Microsoft's [ApplicationLoopback sample](https://github.com/microsoft/Windows-classic-samples/tree/main/Samples/ApplicationLoopback) (MIT).
