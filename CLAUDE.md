# Nordo

Captions game radio voice for deaf and hard-of-hearing players, and speaks their replies from a button press. The first target is Falcon BMS (NordoBMS).

- Read `docs/spec.md` before planning or changing features. It holds the requirements, architecture and release order.
- `spike/` is a throwaway console app that tests the riskiest parts. `spike/README.md` says how to run it and what it must prove. Don't build the real app on top of it.
- `src/Nordo.Core` holds audio capture, radio separation, recognition and settings. `src/Nordo.App` is the Avalonia app: overlay, wizard, settings, replies and tray. `tests/Nordo.Tests` covers both.
- Logs and the diagnostics export must never contain captions or callsigns.
- New source files need the MPL-2.0 notice at the top. Record new dependencies in `THIRD-PARTY-NOTICES.md`.

- Spoken replies: `src/Nordo.Core/Replies` holds the phrases, menu (a state machine), queue and button watcher; `src/Nordo.App/ReplyService.cs` joins them up; `Platform/WindowsVoice.cs` and `WindowsButtons.cs` are the Windows parts. By default `HeldReplies` waits for the pilot to transmit and talks while they do, through an `IHeldSender`; `ReplyQueue` is for when NordoBMS holds the key (`ReplySettings.PressesKey`). `Speech` carries when each word is said, for marking it on the overlay. Replies go through `OpenFreqAdapter`, or through `PushToTalkSender`, which holds a transmit key and plays into a virtual audio cable. `ITransmitter` is the part that differs: `BmsTransmitter` or `SrsTransmitter`. `CableService` joins that up, and `Platform/KeyGuard.cs` is the second process that releases the key after a crash, or when Windows refuses to let NordoBMS release it. `CaptionPage.cs` serves the overlay as a local web page for VR.
- `src/Nordo.Core/Recording/TestRecorder.cs` saves a test flight when the pilot asks: sound, captions and timings. `tools/Nordo.Replay` scores a recording and captions it again with the current code. Recordings hold real voices, so never commit one.
- `VoiceClient.Other` listens to any app the user picks (`src/Nordo.Core/Setup/VoiceApp.cs`), and `VoiceClient.Device` to everything played to one sound device (`Audio/DeviceLoopback.cs`). Both give captions only. Use `Settings.UsesBms`, `BriefingInUse` and `RepliesInUse` rather than checking the client.
- `VoiceClient.Srs` is DCS's SimpleRadio. `SrsAdapter` takes the words from its sound, and the radio and speaker from `SrsFeed`, which reads what SRS sends to cockpit panels on UDP port 7082. SRS is GPL, so never copy its code. Replaying its recordings (`tools/Nordo.Replay`) doesn't label the radios. `tests/Nordo.Tests/FakeSrs.cs` pretends to be SRS.
- Pilots can play several games (`src/Nordo.Core/Setup/Games.cs`). `Settings` always describes the game being played, and the others wait in `Settings.OtherGames` until `Settings.For(game)` brings them back. To change one game's settings, use `AppController.Update(game, …)`. `GameFollower` decides when to change, and `AppController.PlayAsync` does it. Anything new that holds names must be left out of `Settings.ForDiagnostics`.
- `src/Nordo.Core/Bms/BmsMemory.cs` reads BMS's shared memory and never writes to it. `tests/Nordo.Tests/FakeBms.cs` pretends to be BMS.
- OpenFreq with our link is the recommended client for BMS, and the default for new pilots. IVC comes second.
- `integrations/openfreq` holds a patch for OpenFreq's client (named pipe, per-speaker audio, replies), a build script, and how the link works. `OpenFreqAdapter` is this side of it. Never contact OpenFreq's maintainers or open a pull request there unless asked.

## Commands

The app, from the repo root:

- Tests: `dotnet test tests/Nordo.Tests`. Set `NORDO_MODELS` to a folder to include the real speech model (it downloads 480 MB there the first time), and `NORDO_SCREENSHOTS` to save a picture of each screen.
- Run it, on Windows: `dotnet run --project src/Nordo.App`. Set `NORDO_DATA` to a folder to keep test settings apart from real ones.
- Score a recorded flight, after correcting its `words.txt`: `dotnet run -c Release --project tools/Nordo.Replay -- RECORDING_FOLDER [MODELS_FOLDER]`
- `.github/workflows/app.yml` tests on Windows, builds the installer, then installs an older version, updates it, uses it and uninstalls it. Each build is numbered, such as `0.1.1-test.45`, from the version in `Directory.Build.props`. A tag such as `v0.1.1` also leaves a draft release. Raise the version in `Directory.Build.props` after each release, or test builds will look older than it.

- `.github/workflows/openfreq.yml` applies the patch to OpenFreq on Windows, builds it and runs its tests.

The spike, from `spike/`:

- Check without BMS: `dotnet run -c Release -- file samples/calls.wav --expect samples/calls.txt`
- Unit tests, from the repo root: `dotnet test spike-tests`
- Live without IVC, on Windows: open `samples/calls.wav` in VLC, run `dotnet run -c Release -- live --process vlc`, then press play
- Live, on Windows with IVC running: `dotnet run -c Release -- live`

## What the spike has shown so far

- Windows audio capture (`spike/src/ProcessLoopback.cs`) works: it captioned all nine sample calls played in VLC, with the right radio labels and captions about 0.5 seconds after each call ended. Music playing in another app was not captured. It has not been tested with BMS running.
- IVC capture works too. One person read the 12 lines of `spike/samples/ivc-script.txt`, and biased Parakeet got 42 of 45 callsigns and digits (11 of 13 callsigns), before the lead-in fix below. One voice, no BMS, so not proof of the 90% target.
- IVC's `offset = 2` separates the radios only partly: UHF, VHF and Guard calls were all labelled correctly, but the ears differed by just 5.3 dB. In a simulation of that leak on two overlapping calls, one call was lost and the other was also captioned under the wrong radio. IVC has no stronger setting. `--leak 5.3` subtracts the leak: on a real IVC recording it raised separation to about 50 dB with Guard still centred, and in simulation it fixed both overlapping calls. Overlapping calls on real IVC are untested.
- Speech is often detected late, which cut callsigns off the start of calls. The splitter now keeps 0.5 seconds from before each call. That took the 12-line IVC recording from 42 to 45 of 45, and lifted all four synthetic clips to 90-93% with no dropped calls. The 0.5 was chosen on that same recording, one voice, so confirm it on others.
- IVC audio is quiet (speech mostly -30 to -50 dB). Boosting it by 12 dB gave mixed results, so the spike doesn't.
- Recognition and radio splitting were tested on synthetic audio only. Parakeet and Whisper small both scored 89%: 37 of 38 digits, but only 5 of 9 callsigns; Parakeet was about five times faster.
- Biasing Parakeet towards the callsign list raised callsigns from 5 to 7 of 9 on the same clip. Strength 1.5 invented none; 3 invented one when the list held unused callsigns, and 5 invented many.
- `--briefing` takes callsigns from a printed BMS briefing. On synthetic calls using that mission's names, biasing raised callsigns from 24-33% to 63-67% with radio-style filtering, and invented none.
- Parakeet returns nothing for some clear calls that start and stop abruptly. The spike retries those with silence added at each end, which cut dropped calls from 16 to 2 of 157 across four synthetic clips. Padding every call instead costs callsigns when biasing is on.
- Whisper small, run on one of those clips, dropped none and got 99% of digits, but only 25% of callsigns. Biased Parakeet with retries leads so far (86-90% overall), and Whisper could be a last resort for calls that still fail.
- sherpa-onnx 2.0.4 needs a separate step to turn text into phonemes for Piper voices. Consider Windows voices first for spoken replies.
- Captions while someone is still talking: re-transcribing the call so far gives first words about 0.95 seconds after speech starts. Every 0.5 seconds kept two threads busy 68% of the time in a container. Every second changed fewer words already on screen (55 rather than 91 on one clip), so the app does that and shows unfinished words differently.
- Parakeet's confidence scores don't pick out its mistakes: below 0.5 they caught 28 of 93 wrong words but also marked 83 of 433 right ones. So the app doesn't mark uncertain words.
- Callsigns are the weakest part: 54-90% right on clean or moderately weak synthetic calls, with digits nearly perfect. `CallsignCorrector` fixes a near miss when the word sounds like a briefed callsign and its flight number matches. On unseen synthetic voices and callsigns it took callsigns from 72% to 78% (10 more of 192), but also changed 3 calls from unbriefed flights chosen to rhyme and share the number, such as "Digger 7" to "Tiger? 7". So it's off by default and marks what it changes. `tools/Nordo.Replay` scores a flight with and without it.
- OpenFreq's radio effects cost little on strong signals and a lot on weak ones: 94% of callsigns and digits without them, then 91%, 87%, 51% and 0% at 50, 30, 20 and 10 dB. Synthetic voices, through its real receiver code. `docs/spec.md` has the table.
- Matching speakers by voice isn't reliable on radio audio: on synthetic voices with radio-style filtering, the best of four models gave the right colour 82-96% of the time and coloured only 22-41% of calls. So IVC captions don't show who is talking.
- Peak memory was about 890 MB, measured on Linux.
- Parakeet writes "180, 25" as "18025", losing the gap between bearing and range. `NumberSpacing` puts a comma after the third digit when that's where the speaker paused longest. It separated all four examples found, but only on synthetic speech, and left "09542" joined in a test with overlapping calls.
