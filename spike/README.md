# NordoBMS spike

A console app that captions Falcon BMS radio voice. It exists to answer three questions before anything else is built:

1. Can we capture the voice client's audio on its own?
2. Does IVC's `offset = 2` separate UHF and VHF?
3. Do callsigns and numbers survive transcription?

Speech recognition runs on your PC. The app goes online only to download models.

## Set up

You need Windows 11 (Windows 10 may work) and the .NET 10 SDK:

```powershell
winget install Microsoft.DotNet.SDK.10
```

Run every command below from this `spike` folder. Check it without BMS first, using the sample. The first run downloads a 480 MB model.

```powershell
dotnet run -c Release -- file samples/calls.wav --expect samples/calls.txt
```

You should see nine calls marked UHF, VHF or CENTRE, and a score of about 90%. The sample is synthetic speech, so treat that score as a check that things work, not as a measure of accuracy.

To check live capture without IVC, open `samples/calls.wav` in VLC and pause it. Run this, wait for "Listening", then press play:

```powershell
dotnet run -c Release -- live --process vlc
```

You should see the same nine calls. Play music in another app too: it should not be captioned.

## Prepare IVC

Close IVC, back up `IVC Client.ini` in the `Bin\x64\IVC` folder of your BMS install, then set:

```ini
offset = 2
nofx = 1
hum-level = -40
hiss-level = -40
log = 1
```

Restart the IVC client afterwards. If the file doesn't exist, create it. Remove any `#` in front of these lines, as it disables them.

## Test live

You need at least one other person talking. Start IVC and connect, then run:

```powershell
dotnet run -c Release -- live
```

To test alone, talk from an IVC client on a second PC and read `samples/ivc-script.txt`: lines 1 to 4 on UHF, 5 to 8 on VHF, 9 and 10 on Guard, 11 on UHF and 12 on VHF. Record it, then score it with `--expect samples/ivc-script.txt`.

1. **Capture:** play music in another app as well. Captions should cover only the radio.
2. **Separation:** ask someone to call on UHF, then VHF, then Guard. The labels should read UHF, VHF and CENTRE. Note the "ears differ by" figures.
3. **Volume:** turn a cockpit radio down and see whether captions get worse.
4. **Speaker names:** open `radio-log.txt` in the IVC folder and look for the callsigns of people who spoke. IVC overwrites this file each time it starts.

IVC's `offset` only separates the radios partly, by about 5.3 dB, so calls on both radios at once get mixed up. `--leak` removes what's left. Run a recording without it, read "ears typically differ by" for UHF and VHF, then run it again with that figure, such as `--leak 5.3`. If it works, single UHF and VHF calls will differ by 20 dB or more. Recordings are always saved as captured, before any leak is removed.

"CENTRE" means both ears carried the same call. If every call says CENTRE, the offset setting isn't being applied. "Ears differ by" is misleading when two people talk at once.

## Measure accuracy

Get everyone's agreement, then record a real session:

```powershell
dotnet run -c Release -- live --record
```

Listen back and write down what was really said, in the order people started speaking, in a text file. Add your squadron's callsigns to `callsigns.txt`, then compare all the engines:

```powershell
dotnet run -c Release -- file recordings/NAME.wav --engine all --expect said.txt
```

`parakeet-biased` is Parakeet nudged towards the names in `callsigns.txt`. Compare its callsign score with plain `parakeet`, and check "not said", which counts listed callsigns that appeared but weren't spoken. List only callsigns that are really in use, as every extra name is another chance to be wrong. `--bias` changes the strength from its default of 1.5. On the sample, 3 turned "tally" into "Talon" when Talon was listed, and 5 filled calls with invented names.

To use the callsigns from your mission instead, press **Print** on the BMS briefing screen before you fly, then add `--briefing` with the path to `User\Briefings\briefing.txt` in your BMS folder:

```powershell
dotnet run -c Release -- file recordings/NAME.wav --engine all --expect said.txt --briefing "C:\path\to\briefing.txt"
```

It takes the package, tanker and AWACS callsigns, and shows the flight and print time so you can spot an old file. Keep a copy with each recording, as BMS overwrites it. The briefing replaces `callsigns.txt`; add `--callsigns FILE` as well for people outside the package. HTML briefings must be off in BMS.

"Call not understood" means someone spoke but the engine returned nothing, even after retries. The summary counts these, so note them as well as the score.

The spec's target is 90% of callsigns and digits. The score is strict: "for" doesn't count as "four".

For a true delay figure, run `live` with one engine and BMS running. The delay includes about 0.4 seconds of waiting to be sure the person has finished.

## Limits

- Captions appear after each call ends. `zipformer` could caption mid-call, but the spike doesn't do that yet.
- Two people talking at once on the *same* radio will be garbled.
- There is no overlay, speaker matching or spoken reply.

## Code

| File | Job |
| --- | --- |
| `ProcessLoopback.cs` | Captures one process's audio through Windows |
| `RadioSplitter.cs` | Finds calls and decides which radio they came from |
| `LeakRemover.cs` | Undoes partial separation between the ears |
| `Engines.cs` | Wraps the speech models behind one interface |
| `Captioner.cs` | Runs recognition in the background and prints captions |
| `Score.cs` | Scores callsigns and digits against what was really said |
| `Briefing.cs` | Reads callsigns from a printed BMS briefing |
| `Models.cs` | Downloads and unpacks models |
