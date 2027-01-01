# NordoBMS

NordoBMS puts captions for human radio calls on top of Falcon BMS, for deaf and hard-of-hearing pilots. It works with both of BMS's voice clients:

- **OpenFreq with the NordoBMS link (recommended).** Captions show who is talking, even when people talk over each other, and say when a call was stepped on. They also tell you if someone talked over you, and NordoBMS can speak for you without a virtual audio cable. Ordinary OpenFreq doesn't have the link yet, so for now you [build your own copy](integrations/openfreq/README.md), which takes some technical know-how. Ordinary OpenFreq works too, without names.
- **IVC**, the client that comes with BMS. Captions show which radio each call is on, but not who is talking.

Your squadron's server decides which one you can use.

It can also speak for you: press a button, choose a phrase, and it says it on the radio. With IVC or ordinary OpenFreq this needs a virtual audio cable, such as the free [VB-CABLE](https://vb-audio.com/Cable/), and setup walks you through it. OpenFreq with the NordoBMS link needs no cable.

**This is a trial.** Captions can be wrong, including bearings, altitudes and callsigns, and some calls may be missed. It hasn't been tested in a real mission yet. Don't rely on it alone.

## Other games

**DCS World with SimpleRadio (SRS):** choose **SimpleRadio (SRS)** in setup. Captions show the radio and its frequency, and who is talking if the server allows names (servers hide them unless the owner turns them on). NordoBMS reads what SimpleRadio already shares with cockpit panels on your PC. It doesn't change SimpleRadio or join the server. It hasn't been tested in a real mission yet. Only one program can use that information at a time, so a cockpit panel program that reads SimpleRadio on port 7082 won't work alongside it.

NordoBMS can also speak your replies through SimpleRadio. It needs a virtual audio cable such as VB-CABLE, chosen as SimpleRadio's microphone. Replies go out on the radio you've selected in SimpleRadio.

**Sending a reply:** choose a phrase, then hold your own transmit key. NordoBMS talks while you hold it, marks each word on the overlay as it's said, and tells you when to let go. Letting go early stops it. If you'd rather NordoBMS transmitted for you as soon as you choose, change that on the Replies tab. For SimpleRadio it then needs a keyboard key for Push To Talk, and the tab can set F13 for you. SimpleRadio shows that as F11, but it is F13.

**More than one game:** tick each game you play in setup. NordoBMS changes to each one when you start it, and says so on the overlay when it's ready. Each game keeps its own callsigns, reply buttons, transmit key and overlay position.

**Anything else:** NordoBMS can also caption another voice app, such as Discord or TeamSpeak. Tick **Other games** in setup. It shows captions only: it can't show who is talking or which radio a call is on, and it can't speak for you. It hasn't been tested with a real conversation yet, and it was tuned for short radio calls in English, so expect more mistakes in casual chat.

Some games let you choose which sound device voice chat plays to. If yours does, choose **A sound device** in setup instead, which keeps the game's other sound out of the captions:

1. Pick a device that nothing else plays to. That can be a spare output, or a virtual audio cable such as [VB-CABLE](https://vb-audio.com/Cable/).
2. Choose the same device for voice chat in the game's sound settings.
3. To hear the voices as well through a cable, open the cable's recording end in Windows' sound settings and turn on **Listen to this device**.

## Install

You need Windows 11, Falcon BMS running in a window or borderless, about 1 GB of free memory and 2 GB of free disk space.

1. Download `NordoBMS-win-Setup.exe` from the [releases page](https://github.com/TobyGlazebrook/NORDO/releases) and run it.
2. Windows may say it protected your PC, because the installer isn't signed yet. Choose **More info**, then **Run anyway**.
3. Follow the setup steps. They take about 10 minutes, and you don't need to hear anything.

To update, run the newer `NordoBMS-win-Setup.exe`. You don't need to uninstall first: it closes the old version, replaces it, and keeps your settings and the speech model. Do it between flights, not in one. The **Help** tab shows which version you have.

Before each flight, press **Print** on the BMS briefing screen so NordoBMS knows the callsigns in your package.

With the ordinary OpenFreq, set **Radio 1 Pan** fully left and **Radio 2 Pan** fully right in its settings. That's how NordoBMS knows which radio each call is on.

## Privacy

Everything happens on your PC. NordoBMS never sends what it hears, and doesn't save it unless you record a test flight. It goes online only to download the speech model and check for updates.

## Uninstall

Uninstall it from Windows Settings. That also puts back any lines it changed in IVC's settings. Your NordoBMS settings stay in `%LocalAppData%\NordoBMS-Data`, which you can delete.

## For developers

See [the spec](docs/spec.md) and [the project notes](CLAUDE.md). Licensed under [MPL-2.0](LICENSE).
