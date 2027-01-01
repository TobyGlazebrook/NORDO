# NordoBMS: project spec

31 December 2026. Exported from https://claude.ai/artifact/SrWKgrPfuJYUiHHRCU2dUT

## Summary

NordoBMS is a Windows companion app that lets a deaf or hard-of-hearing pilot take part in Falcon BMS voice comms. It captions human radio calls on an overlay, and speaks the pilot’s replies on UHF or VHF from a button press. The name comes from NORDO, aviation shorthand for an aircraft with no radio.

It supports both voice clients in use: stock IVC, and OpenFreq, the open-source replacement. BMS already subtitles AI and ATC calls, so this app covers human voice only.

**Goals**

- Caption incoming human calls, labelled by radio and, where possible, by speaker.
- Send spoken replies on the chosen radio without the pilot needing to talk.
- Install and configure without technical knowledge, and without needing to hear anything.
- Run entirely on the player’s PC, with no account or cloud service.

**Out of scope**

- Replacing BMS’s own subtitles for AI and ATC.
- Languages other than English in the first releases.
- Controlling BMS by voice.
- Changing BMS or the IVC client itself.

## Requirements

A wrong bearing or a wrong name is worse than a gap, so the app shows doubt rather than hiding it. Timing and accuracy figures are proposed targets, to be confirmed by the spike.

### Captions

| ID | Requirement |
| --- | --- |
| C1 | Show a “receiving” indicator within 200 ms of a call starting, before any text is ready. |
| C2 | Show partial text while the person is speaking, and final text within 1 second of them finishing. |
| C3 | Label each line with its radio: UHF, VHF or Guard. |
| C4 | Highlight the pilot’s own callsign and urgent words such as “break” and “missile”. |
| C5 | Mark low-confidence words, especially numbers. Never silently correct a number. |
| C6 | Bias recognition towards callsigns, brevity terms and an editable word list. |
| C7 | Let the user set overlay position, text size, opacity and how long lines stay. The overlay never takes focus or mouse clicks from BMS. |
| C8 | Warn when a radio is off or turned down so far that captions will suffer. |

### Speaker identification

| ID | Requirement |
| --- | --- |
| S1 | Give each distinct speaker a stable colour and a short text tag. Never rely on colour alone, and use a colour-blind-safe palette. |
| S2 | Use the best source available, in order: voice client metadata, then voice matching, then unknown. |
| S3 | Leave text neutral when unsure, and show uncertain names with a question mark, such as `Viper 2?`. |
| S4 | Show text at once and colour it when the voice is matched. |
| S5 | Let the user assign a callsign to a colour. Suggest names from what is said, but never apply them automatically. |

Voice matching needs a second or two of speech. Short calls such as “copy” and overlapping calls will often stay neutral.

### Spoken replies

| ID | Requirement |
| --- | --- |
| T1 | Bind a HOTAS button or key to a phrase and a radio. The same phrase can have separate UHF and VHF binds. |
| T2 | Fill in placeholders such as `{callsign}`. |
| T3 | Render phrases in advance, so audio starts within 150 ms of the press on a clear channel. |
| T4 | Queue replies per radio and wait briefly for a clear channel. Urgent phrases skip the wait. |
| T5 | Provide a cancel bind that stops speech and releases push-to-talk. |
| T6 | Confirm on the overlay what was sent and on which radio, or that it failed. |
| T7 | Offer a type-to-speak box for longer messages. |
| T8 | Always release push-to-talk, including after a crash or a stuck phrase. |
| T9 | Pass the real microphone through for users who also speak. |

## Architecture

The app is a C#/.NET 10 tray application. Only the adapters know which voice client is running, and everything below them is shared.

```mermaid
flowchart TD
  IVC[IVC client] <--> G["Generic adapter<br/>in: process loopback<br/>out: virtual cable + PTT key"]
  OF[OpenFreq client] <--> G
  OF <--> N["OpenFreq adapter<br/>per-speaker audio in, replies out, by named pipe"]
  BMS[Falcon BMS] --> S["BMS state reader<br/>shared memory: frequency, power, volume, PTT"]
  G <--> I[Radio adapter interface and capability flags]
  N <--> I
  S --> I
  I --> C["Caption pipeline<br/>voice detection, speech to text, vocabulary, speaker matching"]
  C --> O[Overlay]
  B[HOTAS and keyboard binds] --> R["Reply pipeline<br/>phrases, pre-rendered speech, a queue for each radio"]
  R --> I
```

The generic adapter works with either client, so both are supported from the first release. The OpenFreq adapter adds what that client can offer on top.

### Adapter capabilities

| Capability | Generic adapter: IVC or OpenFreq | OpenFreq adapter |
| --- | --- | --- |
| Captions | Yes, from mixed audio | Yes, from separate streams |
| Radio label | From left/right stereo position | From stream metadata |
| Speaker name | Voice match only | From stream metadata |
| Overlapping calls | Likely garbled | Captioned separately |
| Spoken replies | Needs a virtual audio cable | No cable |
| Depends on | Nothing outside this project | A change accepted by OpenFreq, or a fork |

The interface reports its capabilities, and the wizard and settings hide what the current adapter can’t do. Unknown values stay empty rather than being guessed.

```csharp
interface IRadioAdapter {
  RadioCapabilities Capabilities { get; }
  IAsyncEnumerable<RadioAudio> Receive(CancellationToken ct);
  Task Transmit(Radio radio, Pcm audio, CancellationToken ct);
}

record RadioAudio(Pcm Audio, Radio? Radio,
                  SpeakerGuess? Speaker, int? Frequency);
record SpeakerGuess(string Id, string? Name, float Confidence);
```

### How each client behaves

**IVC** ([BMS Technical Manual, section 6.4](https://cdn.falcon-bms.com/docs/4.38/BMS-Technical-Manual.pdf))

- `offset = 2` places UHF on the left and VHF on the right. Guard stays in the centre.
- `offset` only accepts 0, 1 or 2. At 2, each call is only 5.3 dB quieter in the other ear, so the app has to remove the leak itself. Subtracting it raised separation to about 50 dB on a real recording.
- By default (`outsiders = seat`), a pilot in the 3D world can't hear anyone who isn't seated in a flight in the same game. `outsiders = all` lets them through.
- `-i NAME` starts IVC with a different settings file, which could avoid changing the user's own. BMS ignores it if it relaunches IVC itself, and uses `IVC Client.ini`.
- `nofx` and lower hiss and hum levels give speech recognition cleaner audio.
- In the 3D world IVC is half duplex: incoming audio is muted while the pilot transmits. A call that arrives during a spoken reply can’t be captioned, so replies should be short.
- The `log` option writes a debugging file, `radio-log.txt`. The manual doesn’t say whether it names who is transmitting.

**OpenFreq** ([source code](https://github.com/UOAF/OpenFreq))

- Each talker arrives as a separate stream, tagged with display name and frequency.
- BMS allows one radio client at a time, so this app can’t connect as a second one. The adapter needs a small local interface inside OpenFreq that streams audio out and accepts replies.
- Separate Radio 1 and Radio 2 pan settings let the generic adapter split its radios too.

### Technology choices

| Part | Choice | Reason |
| --- | --- | --- |
| Speech to text | Benchmark [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) streaming models against Whisper | Streaming gives partial text; Whisper may be more accurate |
| Text to speech | sherpa-onnx voices, with Windows voices as fallback | One library also covers voice detection and speaker matching |
| Processing | CPU by default, GPU optional | BMS needs the GPU |
| User interface | Avalonia | OpenFreq uses it, which makes sharing code easier |
| Overlay | Transparent, click-through, always on top | Works with BMS in borderless mode |
| Settings | One versioned JSON file | Easy to back up and share |

## Install and setup

Captions need no driver, so a captions-only setup is one installer and a short wizard. The virtual cable is needed only for spoken replies through the generic adapter.

**Installer**

- One signed, per-user installer with .NET included. Only the optional virtual cable needs administrator rights.
- Automatic updates, with a way back to the previous version.
- Speech models download on first run, with progress and a file integrity check.
- Uninstalling restores any voice client settings the app changed.

**Setup wizard**

1. **Find BMS.** Detect the install, theatre and version, and ask only if detection fails.
2. **Choose the voice client.** Detect IVC or OpenFreq, show what each supports, and let the user switch later.
3. **Prepare the client.** For IVC, back up `IVC Client.ini`, show the proposed changes, then apply them on approval.
4. **Choose a speech model.** Run a short benchmark and recommend the best model the PC can run alongside BMS.
5. **Set up the overlay.** Position and size it using sample captions.
6. **Set up replies (optional).** Guide the cable install, pick a voice, and bind buttons from a starter set of brevity phrases.
7. **Test everything.** Caption a sample clip played through the real capture path, then key UHF and VHF in turn.

Every test shows a visual pass or fail with the next step to try. The wizard never asks “can you hear this?”. Any step can be rerun later from settings.

**Checks that prevent common faults**

- If BMS runs as administrator and the app doesn’t, Windows blocks simulated key presses. Detect this and explain the fix.
- Read the pilot’s BMS key file to find the UHF and VHF transmit keys, instead of assuming defaults.
- After a reply is keyed, check BMS shared memory to confirm that the right radio transmitted.
- Offer a diagnostics export that contains settings and logs but no audio or captions.

## Privacy and licensing

All audio is processed on the player’s PC and discarded after captioning.

**Privacy**

- Saving audio is off, and is available only as a visible recording mode for testing.
- Saving a caption transcript is off by default.
- Voice fingerprints stay in memory and are deleted when the session ends. Saved voiceprints are biometric data, which brings consent and legal duties.
- No usage data is sent. The app goes online only for updates and model downloads.

**Licences to settle before v0.1**

| Component | Position |
| --- | --- |
| [OpenFreq](https://github.com/UOAF/OpenFreq) | MPL-2.0. Changes to its files must be published under the same licence. |
| [VB-CABLE](https://vb-audio.com/Services/licensing.htm) | Can be bundled unmodified if users can see that it is VB-Audio donationware and can donate. Paid licences may apply in professional settings. |
| BASS audio library, used by OpenFreq | Check the terms before reusing any OpenFreq audio code. |
| Speech models and voices | Licences vary by model, so approve each one before shipping it. |

## Releases

The spike decides whether the project goes ahead: if IVC audio can’t be captioned usefully, nothing after it is worth building yet.

| Release | Contents | Done when |
| --- | --- | --- |
| Spike | Console app: IVC loopback to text, stereo split, and test recordings made with everyone’s consent | At least 90% of callsigns and numbers are correct on real squadron audio, and UHF and VHF separate reliably |
| v0.1 Captions | Overlay, generic adapter for both clients, installer and basic wizard | A new user gets from download to first caption in 10 minutes without help |
| v0.2 Replies | Binds, pre-rendered speech, cable setup, push-to-talk | 100 test replies in a row reach the right radio with no stuck transmission |
| v0.3 Speakers | OpenFreq adapter, speaker names, and voice-matched colours for IVC | Displayed names are right at least 95% of the time; the rest stay neutral |
| Later | VR overlay, and wingman alerts that trigger a flash or bass shaker without speech recognition | To be set |

Deaf and hard-of-hearing pilots should test every release from the spike onwards. They judge whether captions are useful in flight, which accuracy scores alone can’t show.

## Risks and open questions

Accuracy on real radio audio is the largest risk, which is why it is tested first.

| Risk | Response |
| --- | --- |
| Numbers and callsigns are misheard | Vocabulary biasing, visible doubt, and a go/no-go decision after the spike |
| Captions arrive too late for “break left” | State this limit plainly, and add wingman alerts later |
| Captions distract the pilot in combat | Short display times, adjustable size and position, and testing with deaf pilots |
| OpenFreq’s maintainers decline the change | Keep the generic adapter, or maintain a small fork |
| A BMS or IVC update breaks the integration | Keep client-specific code in adapters, and check versions at startup |
| Speech recognition costs frame rate | CPU limits and smaller models chosen by the wizard’s benchmark |

**Open questions**

- [ ] Does IVC’s `radio-log.txt` name who is transmitting? If so, it replaces voice matching on IVC.
- [x] Does `offset = 2` separate the radios fully, or only partly? Only partly: 5.3 dB between the ears in the first IVC test. Labels were right, but overlapping calls need the leak removed.
- [ ] Does turning a cockpit radio down reduce the captured audio, and by how much?
- [ ] Can Windows 10 be supported? Microsoft lists [build 20348](https://learn.microsoft.com/en-us/windows/win32/api/audioclientactivationparams/ns-audioclientactivationparams-audioclient_process_loopback_params) as the minimum for per-process capture, which is newer than consumer Windows 10. Plan for Windows 11 and test Windows 10.
- [ ] Would OpenFreq’s maintainers accept a local audio interface?
- [ ] What licence will this project use?
