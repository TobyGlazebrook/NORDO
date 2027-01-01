# Nordo

Captions game radio voice for deaf and hard-of-hearing players, and speaks their replies from a button press. The first target is Falcon BMS (NordoBMS).

- Read `docs/spec.md` before planning or changing features. It holds the requirements, architecture and release order.
- `spike/` is a throwaway console app that tests the riskiest parts. `spike/README.md` says how to run it and what it must prove. Don't build the real app on top of it.
- New source files need the MPL-2.0 notice at the top. Record new dependencies in `THIRD-PARTY-NOTICES.md`.

## Commands

Run these from `spike/`:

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
