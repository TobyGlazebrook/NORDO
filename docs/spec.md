# NordoBMS: project spec

31 December 2026. Exported from https://claude.ai/artifact/SrWKgrPfuJYUiHHRCU2dUT

## Summary

NordoBMS is a Windows companion app that lets a deaf or hard-of-hearing pilot take part in Falcon BMS voice comms. It captions human radio calls on an overlay, and speaks the pilot’s replies on UHF or VHF from a button press. Each half works alone: a mute player who can hear needs only the replies, and a deaf player who speaks needs only the captions. The name comes from NORDO, aviation shorthand for an aircraft with no radio.

It supports both voice clients in use: OpenFreq, the open-source replacement, and stock IVC. OpenFreq with the companion link is the recommended one, because it gives speaker names, separate sound for each speaker, and replies without a cable or key. BMS already subtitles AI and ATC calls, so this app covers human voice only.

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

## Where this came from

The idea started with a question from a BMS player, who asked how deaf pilots could join multiplayer. What the conversation asked for:

| Need | Where it's covered |
| --- | --- |
| Voice from IVC or OpenFreq shown as text over BMS | C1 to C9 |
| Replies without speaking, because some deaf pilots may not speak clearly | T1 to T6 |
| Replies without much typing, because a keyboard is awkward while flying | T10; typing (T7) is for quiet moments |
| The pilot's own commands, grouped in layers | T10 and T11 |
| Recognition that works in Greek (they suggested Whisper) | L1 |
| Text messages to one flight member or element | M1 |

## Requirements

A wrong bearing or a wrong name is worse than a gap, so the app shows doubt rather than hiding it. Timing and accuracy figures are proposed targets, to be confirmed by the spike.

### Captions

| ID | Requirement |
| --- | --- |
| C1 | Show a “receiving” indicator within 200 ms of a call starting, before any text is ready. |
| C2 | Show partial text while the person is speaking, and final text within 1 second of them finishing. |
| C3 | Label each line with its radio: UHF, VHF or Guard. |
| C4 | Highlight the pilot’s own callsign and urgent words such as “break” and “missile”. |
| C5 | Mark low-confidence words, especially numbers. Never silently correct a number. Not in v0.1: see below. |
| C6 | Bias recognition towards callsigns, brevity terms and an editable word list. Optionally fix a callsign that was nearly heard, and mark it as changed. |
| C7 | Let the user set overlay position, text size, opacity and how long lines stay. Position, width and text size can be set with the mouse. The overlay never takes focus or mouse clicks from BMS. |
| C8 | Warn when a radio is off or turned down so far that captions will suffer. |
| C9 | Show whether this mission's briefing has been printed, which flight it is for and when. Confirm each new one on the overlay, and warn when it looks like an earlier mission's. |

C5 is on hold because Parakeet's own confidence scores don't pick out its mistakes. On two synthetic clips, marking every word scored below 0.5 caught 28 of 93 wrong words but also marked 83 of 433 correct ones. Marks that unreliable would teach pilots to ignore them, so v0.1 says plainly that it can't show doubt.

C8 is built: the app reads the radios from BMS, or from the modified OpenFreq. It warns at 24 dB down, which is a guess until someone measures how much a turned-down radio hurts captions.

### Speaker identification

| ID | Requirement |
| --- | --- |
| S1 | Give each distinct speaker a stable colour and a short text tag. Never rely on colour alone, and use a colour-blind-safe palette. |
| S2 | Use the best source available, in order: voice client metadata, then voice matching, then unknown. |
| S3 | Leave text neutral when unsure, and show uncertain names with a question mark, such as `Viper 2?`. |
| S4 | Show text at once and colour it when the voice is matched. |
| S5 | Let the user assign a callsign to a colour. Suggest names from what is said, but never apply them automatically. |

Voice matching needs a second or two of speech. Short calls such as “copy” and overlapping calls will often stay neutral.

**Voice matching on IVC isn't built, because it wasn't accurate enough.** Four speaker-recognition models were tried on 24 synthetic voices in simulated missions with six pilots. On clean speech the best gave the right colour 96% of the time. With radio-style filtering and noise it fell to between 82% and 96% on voices it hadn't been tuned on, and coloured only 22-41% of calls. The release target is 95%. Real voices may do better or worse, so try again once there are real recordings. First check whether IVC's `radio-log.txt` names who is talking, which would be exact.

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
| T10 | Offer a layered comms menu, so a few HOTAS buttons reach many phrases. The overlay shows the current layer and what each button will say. It closes by itself if left alone. |
| T11 | Let the user create, rename and reorder layers and phrases, and share them as a file. |
| T12 | Fill in live values at the moment of the press, such as `{callsign}, bingo, {fuel}`. Show the finished sentence on the overlay. If a value can't be read, don't send the phrase, and say why. |
| T13 | For values the app can't read, such as a bandit's position, let the pilot pick the numbers from the menu. |
| T14 | Replies work with captions turned off, without the speech model download. |
| T15 | By default, keep the chosen phrase until the pilot holds their own transmit key, and say it while they hold on. Letting go stops it. |
| T16 | Mark each word on the overlay as it is said. |

Live values can't be fully rendered in advance, so T12 joins ready-made clips of numbers to the rendered phrase to stay within T3's time.

BMS publishes live cockpit data through shared memory, including position, heading, altitude, fuel and bullseye. Radar contacts are not there.

**Built so far**

- By default the pilot transmits and NordoBMS only talks (`HeldReplies`). They choose a phrase, then hold their own key or HOTAS button for whichever radio they want. Speech starts 0.2 seconds after BMS, SimpleRadio or the OpenFreq link says they're transmitting, and stops if they let go. A press that ends before the first word keeps the phrase ready. Live values are refreshed every half second until then. An unused phrase is dropped after 30 seconds.
- NordoBMS presses nothing that way, so it can't leave a radio transmitting, needs no transmit key set up and doesn't care which window is in front.
- The overlay marks each word when the voice starts it, using the timings that the Windows voice gives. If the pilot lets go early, it shows only the words that had finished. Others may have heard slightly more or less, because of the voice client's own delay.
- The pilot can instead have NordoBMS transmit as soon as a phrase is chosen. The next three points are about that way, which is also used when the OpenFreq link is too old to say when the pilot transmits.
- That has two ways to send. The modified OpenFreq takes replies directly. For IVC and ordinary OpenFreq, NordoBMS holds BMS's own transmit key and plays the reply into a virtual audio cable that the voice client uses as its microphone.
- The transmit keys come from the key file that BMS says it's using. A key that needs another pressed first isn't supported. BMS must be the window in front, or the reply is refused, because the key would go to another program.
- A reply starts only once BMS's shared memory shows the right radio transmitting, and stops if that ends early. If BMS never answers, the message suggests running NordoBMS as administrator too.
- T1 to T6, T8, T10, T11, T13 and T14 are built, and T7 is a box on the Replies tab rather than on the overlay. For T9, setup explains how to have Windows feed a microphone into the cable.
- T8: a second NordoBMS process releases the key if the first one crashes or hangs. On a Windows build machine the key came up 40 ms after the program was killed. OpenFreq lets go of the radio itself.
- T12 fills in `{callsign}`, `{fuel}` (thousands of pounds), `{angels}`, `{heading}` and `{bullseye}`. Any other placeholder stops the phrase from being sent and says why. These are made when the button is pressed rather than joined from ready-made clips. The bullseye bearing is from true north, and still needs comparing with the cockpit.
- The menu uses four directions, to suit a hat switch. When there are more than four choices, left turns the page.
- Speech comes from the voices in Windows.
- Against a real OpenFreq server, 100 replies in a row were sent and released, and killing NordoBMS mid-reply silenced the radio in about half a second.
- On a Windows build machine, with a pretend BMS, a real key press was seen through DirectInput, which is how BMS reads keys, and sound went through a real VB-CABLE. None of this has been tried with BMS, IVC, a HOTAS or a real pilot.

**Starter phrases**

These cover most of what a wingman says. They're a first guess: ask deaf and mute pilots which calls matter most to them.

| Layer | Phrases |
| --- | --- |
| Answers | `{callsign}, copy`, wilco, unable, say again, stand by |
| Sighting | tally, no joy, visual, blind |
| Fight | engaged defensive, knock it off |
| Flight | two (check-in), bingo, RTB |
| About me | "I'm using text to speech and can hear you", or for deaf pilots "I'm reading captions, so please keep calls short" |

### Languages and text messages

Neither is planned for a release yet.

| ID | Requirement |
| --- | --- |
| L1 | Caption languages other than English, starting with Greek. The current Parakeet model only does English, so this needs Whisper or another multilingual model, tested for speed and accuracy. |
| M1 | Send a text message to one flight member or element. Work out first whether BMS or OpenFreq can carry it, or whether both pilots would need this app. |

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

### More than one game

Some pilots fly both BMS and DCS, so setup asks for every game they play. NordoBMS follows whichever is running:

- A running game counts for more than a running voice app, because SimpleRadio is often left open after a flight.
- If two games are equally likely, the one in front wins. Otherwise NordoBMS stays where it is.
- It must see the same answer twice, about two seconds apart, before it changes. It never changes during setup or while the overlay is being moved.
- The pilot can pick a game by hand. That lasts until NordoBMS restarts, so it can't be forgotten.

The overlay says when captions are ready and for which game. It also says when a game has been running for about 30 seconds without its voice app, because a deaf pilot can't hear that calls are being missed.

Each game has its own voice app, callsigns, reply buttons and overlay position. Text size, highlighted words, phrases and the reply voice are shared. Phrases that DCS can't send, because they need values from the jet, leave a gap in the menu so that every other phrase keeps its direction.

### Other voice apps

The generic adapter also captions any other voice app the user picks, such as Discord, for other games. That gives captions only: there are no radio labels, speakers, briefing or spoken replies, and setup skips those steps. Apps that run as several processes with one name are captured from the one that started first, which includes the rest. Voice chat built into a game can be chosen too, but the game's own sound comes with it. If the game can play voice chat to a device of its own, listening to that device (`VoiceClient.Device`) keeps the rest of the game out. It works like any other voice app otherwise, and waits if the device is unplugged. Device names stay out of the log and diagnostics, because they can hold their owner's name.

SimpleRadio (SRS), for DCS World, has an adapter of its own (`SrsAdapter`). The words come from the client's sound, as with the generic adapter. The radio, frequency and speaker come from the JSON that SRS sends to UDP port 7082 on the same PC about five times a second, for cockpit panels. Versions up to 2.5.0 and from 2.5.100 use different shapes, and both are read. SRS plays everyone together, so overlapping calls are garbled, and a call that two people shared much of is left without a name or radio.

Joining the SRS server as a second client was considered instead. It would give each speaker's clean sound, as with OpenFreq. But NordoBMS would appear on other people's servers, have to claim a side, and hear calls the pilot's radio couldn't reach, so it isn't done.

Spoken replies to SRS use its push-to-talk key and a virtual audio cable, as with IVC. They share the code that holds and releases the key (`PushToTalkSender`), and `SrsTransmitter` is the part for SRS. The same JSON says which radio is selected and whether it's transmitting, which confirms that the key worked. Three things differ from BMS:

- SRS saves keys in settings profiles and doesn't say which is in use, so the pilot tells NordoBMS the key. NordoBMS can also press F13 while SRS waits for a new key. SRS then shows "F11": it saves the key's place in a list (87) and names it as if that were the key's code. It listens for the right key.
- SRS has one push-to-talk button, which talks on the selected radio. So there is one menu button, and the menu names the radio. Choosing a radio from NordoBMS would need SRS's radio keys and its "Radio Switch works as Push To Talk" setting.
- DCS or SRS must be in front, so the key can't land in another program. SRS itself reads keys from behind other windows.

The generic adapter works with either client, so both are supported from the first release. The OpenFreq adapter adds what that client can offer on top.

### Adapter capabilities

| Capability | Generic adapter: IVC or OpenFreq | OpenFreq adapter |
| --- | --- | --- |
| Captions | Yes, from mixed audio | Yes, from separate streams |
| Radio label | From left/right stereo position | From stream metadata |
| Speaker name | Voice match only | From stream metadata |
| Overlapping calls | Likely garbled | Captioned separately, and marked “stepped on” |
| Spoken replies | Needs a virtual audio cable | No cable |
| Depends on | Nothing outside this project | A patched OpenFreq, until they accept the change |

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
- In GCI mode there are no cockpit radios, so captions show the frequency instead, such as "339.750". Panning makes no difference to the companion link, which takes the sound before that. With the link, replies go out on whatever the pilot is transmitting on, so they work in GCI mode too if NordoBMS isn't holding the key.
- BMS allows one radio client at a time, so this app can’t connect as a second one. The adapter uses a small local link inside OpenFreq that streams audio out and accepts replies. It's written, as [a patch and a build script](../integrations/openfreq/README.md), and hasn't been offered to OpenFreq yet.
- In a test with OpenFreq's real server and network code, two callers talking over each other on one radio were captioned separately with the right names, and the other pilot heard a reply. It hasn't been tested in BMS.
- The server refuses a client whose first two version numbers differ from its own, so a patched client must be built for the version the group's server runs.
- OpenFreq adds cockpit noise, static and filtering when it plays a call. The companion link takes the sound before that. To see how much it matters, 48 synthetic calls went through OpenFreq's real microphone levelling and receiver code, and were scored on callsigns and digits:

  | Signal above noise | Companion link | Ordinary OpenFreq | Ordinary, ambient noise at 0% |
  | --- | --- | --- | --- |
  | 50 dB, such as 20 nm with a clear path | 94% | 91% | 93% |
  | 30 dB, a little weaker than 150 nm with a clear path | 94% | 87% | 87% |
  | 20 dB, such as partly behind terrain | 94% | 51% | 59% |
  | 10 dB | 94% | 0% | not measured |

  So ordinary OpenFreq is nearly as good until signals get weak. The link's figure is one measurement, because signal strength doesn't change what it sends. Network compression, lost packets and real voices weren't included.
- Separate Radio 1 and Radio 2 pan settings let the generic adapter split its radios too. Panned fully left and right they separate completely, with none of IVC's leak. Guard plays through Radio 1's pan, so a centred call is labelled unknown, not Guard.

### Technology choices

| Part | Choice | Reason |
| --- | --- | --- |
| Speech to text | Benchmark [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) streaming models against Whisper | Streaming gives partial text; Whisper may be more accurate |
| Text to speech | Windows voices, with sherpa-onnx voices as a later option | No download, and sherpa-onnx needs a separate step to turn text into sounds |
| Processing | CPU by default, GPU optional | BMS needs the GPU |
| User interface | Avalonia | OpenFreq uses it, which makes sharing code easier |
| Overlay | Transparent, click-through, always on top | Works with BMS in borderless mode |
| Settings | One versioned JSON file | Easy to back up and share |

### Captions in VR

Planned for after the desktop trial. The desktop overlay doesn't show inside a headset, and most BMS pilots who fly in VR use OpenXR, which has no widely supported way for one app to draw over another. Recognition and the captions themselves stay the same; only the drawing changes.

1. **Try first: feed [OpenKneeboard](https://openkneeboard.com).** It already draws in OpenXR games and can show other windows or web pages in the headset, so the app offers its captions, replies and menu as a page at `http://localhost:47810/`. It's off by default, and only this PC can open it. Not yet tested in a headset.
2. **If that isn't good enough: our own OpenXR API layer.** This small add-on loads into the game and draws the captions there. It gives full control of placement, but is native code running inside BMS, so a fault could crash the game.

Either way it needs testing by someone with a headset, because text size and placement matter more there.

## Install and setup

Captions need no driver, so a captions-only setup is one installer and a short wizard. The virtual cable is needed only for spoken replies through the generic adapter.

**Installer**

- One signed, per-user installer with .NET included. Only the optional virtual cable needs administrator rights.
- Automatic updates, with a way back to the previous version.
- Speech models download on first run, with progress and a file integrity check.
- Uninstalling restores any voice client settings the app changed.

**Setup wizard**

1. **Find BMS.** Detect the install, theatre and version, and ask only if detection fails.
2. **Choose the voice client.** Suggest OpenFreq first and IVC second, show what each supports, and let the user switch later. Say plainly that ordinary OpenFreq lacks the link, and how to add it.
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

- Saving audio is off, and is available only as a visible recording mode for testing. It's on the Help tab, asks each time whether everyone on the radio has agreed, shows "Recording" on the overlay throughout, and is never on when the app starts. It stops when captions are turned off, because the next flight may have different people. Recordings go in the user's own folder rather than Documents, which Windows often copies to OneDrive. Uninstalling leaves them alone, because they're the pilot's.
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
| v0.1 Captions (trial) | Overlay, generic adapter for both clients, installer and basic wizard | A new user gets from download to first caption in 10 minutes without help |
| v0.2 Replies | Binds, layered menu, pre-rendered speech, cable setup, push-to-talk | 100 test replies in a row reach the right radio with no stuck transmission |
| v0.3 Speakers | OpenFreq adapter, speaker names, and voice-matched colours for IVC | Displayed names are right at least 95% of the time; the rest stay neutral |
| Later | VR captions, and wingman alerts that trigger a flash or bass shaker without speech recognition | To be set |

v0.1 is being built before the spike's accuracy target is met, because there is nobody to record with yet. It is labelled as a trial in the app for that reason, and a deaf pilot's first missions are now the accuracy test.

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

- [ ] Can NordoBMS say when a channel has been stepped on? Through OpenFreq's link, yes: both calls are captioned and marked “stepped on” once two people have transmitted on one channel for 0.3 seconds, and the pilot is told if someone talked over them. It depends on what reached this PC, so it can't say what anyone else heard. It hasn't been tried in a real flight. IVC plays a tone and neither call is heard, so it needs a recording of that tone. SimpleRadio names only one person on each radio at a time, so it can't be told from that.
- [ ] Does IVC’s `radio-log.txt` name who is transmitting? If so, it replaces voice matching on IVC.
- [x] Does `offset = 2` separate the radios fully, or only partly? Only partly: 5.3 dB between the ears in the first IVC test. Labels were right, but overlapping calls need the leak removed.
- [ ] Does turning a cockpit radio down reduce the captured audio, and by how much?
- [ ] Can Windows 10 be supported? Microsoft lists [build 20348](https://learn.microsoft.com/en-us/windows/win32/api/audioclientactivationparams/ns-audioclientactivationparams-audioclient_process_loopback_params) as the minimum for per-process capture, which is newer than consumer Windows 10. Plan for Windows 11 and test Windows 10.
- [ ] Would OpenFreq’s maintainers accept a local audio interface? The patch is ready to show them.
- [x] What licence will this project use? MPL-2.0.
- [x] Which live values does BMS shared memory publish for T12? Fuel, position, altitude, heading and bullseye, all now in use.
- [ ] Do the first testers fly in English or Greek? An English-only trial is little use to a Greek-speaking group.
