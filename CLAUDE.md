# Nordo

Captions game radio voice for deaf and hard-of-hearing players, and speaks their replies from a button press. The first target is Falcon BMS (NordoBMS).

- Read `docs/spec.md` before planning or changing features. It holds the requirements, architecture and release order.
- `spike/` is a throwaway console app that tests the riskiest parts. `spike/README.md` says how to run it and what it must prove. Don't build the real app on top of it.
- New source files need the MPL-2.0 notice at the top. Record new dependencies in `THIRD-PARTY-NOTICES.md`.

## Commands

Run these from `spike/`:

- Check without BMS: `dotnet run -c Release -- file samples/calls.wav --expect samples/calls.txt`
- Unit tests, from the repo root: `dotnet test spike-tests`
- Live, on Windows with IVC running: `dotnet run -c Release -- live`

## What the spike has shown so far

- Windows audio capture (`spike/src/ProcessLoopback.cs`) has only been compiled, never run. Treat it as unproven until a live test passes.
- Recognition and radio splitting were tested on synthetic audio only. Parakeet and Whisper small both scored 89%: 37 of 38 digits, but only 5 of 9 callsigns; Parakeet was about five times faster.
- Biasing Parakeet towards the callsign list raised callsigns from 5 to 7 of 9 on the same clip. Strength 1.5 invented none; 3 invented one when the list held unused callsigns, and 5 invented many.
- `--briefing` takes callsigns from a printed BMS briefing. On synthetic calls using that mission's names, biasing raised callsigns from 24-33% to 63-67% with radio-style filtering, and invented none.
- Parakeet returned nothing at all for some clear calls on those same clips (up to 6 of 38), with or without biasing. Whisper small, run on one of the clips, dropped none and got 99% of digits, but only 25% of callsigns. The choice of model is still open.
- sherpa-onnx 2.0.4 needs a separate step to turn text into phonemes for Piper voices. Consider Windows voices first for spoken replies.
