# Nordo

Captions game radio voice for deaf and hard-of-hearing players, and speaks their replies from a button press. The first target is Falcon BMS (NordoBMS).

- Read `docs/spec.md` before planning or changing features. It holds the requirements, architecture and release order.
- The spike's source code has not been added to this repo yet.

## What the spike has shown so far

- Windows audio capture has only been compiled, never run. Treat it as unproven until a live test passes.
- Recognition and radio splitting were tested on synthetic audio only. Parakeet and Whisper small both scored 85% on callsigns and digits; Parakeet was about five times faster.
- sherpa-onnx 2.0.4 needs a separate step to turn text into phonemes for Piper voices. Consider Windows voices first for spoken replies.
