# OpenFreq companion link

`companion-link.patch` adds a small local link to [OpenFreq](https://github.com/UOAF/OpenFreq)'s client, so NordoBMS can:

- caption each speaker separately, with their name, even when people talk over each other on one radio
- say when a cockpit radio is switched off
- send a spoken reply without a virtual audio cable, either while you hold your own transmit key or by itself.

It hasn't been offered to OpenFreq's maintainers, and it isn't endorsed by them. NordoBMS also works with the ordinary OpenFreq client, without names.

## Build it

You need Windows, git and the [.NET 10 SDK](https://dotnet.microsoft.com/download). From this folder:

```powershell
./Build-OpenFreq.ps1 -Version 1.2.4
```

Use your server's version, because OpenFreq refuses a client whose first two version numbers differ. The patch was written for 1.2.4 and may not fit others.

Run it again at any time to rebuild. It replaces its earlier download and build, and keeps your OpenFreq settings. Close OpenFreq first.

Close your usual OpenFreq and run the one this builds. To keep your settings, copy `OpenFreq.Client.json` into the new folder. In NordoBMS, choose OpenFreq as the voice client; it finds the link by itself.

The link also works in OpenFreq's Linux client, which has no BMS radios to report. NordoBMS only runs on Windows, so the ordinary client is enough on a Linux PC.

## How it works

- It's a named pipe, `OpenFreq.Companion`, that only the same Windows user can open. Nothing is opened on the network.
- OpenFreq sends each call's sound before radio effects. Calls too weak to hear aren't sent. With the squelch closed, that's anything the squelch would hide. With it open, calls are sent until the noise is louder than the speech.
- A slow or stuck companion app never holds up OpenFreq: old messages are dropped.
- OpenFreq says when the pilot starts and stops transmitting. A reply can then take the microphone's place until it ends or they let go. OpenFreq won't transmit without a microphone, even a silent one, so a PC with none needs replies that NordoBMS sends by itself.
- With radio effects on, OpenFreq drops whatever it receives on a frequency the pilot is transmitting on. It now tells NordoBMS that it did, who it was and for how long, so NordoBMS can say that someone talked over them. Calls too weak to hear aren't counted.
- A reply that NordoBMS sends by itself is refused if the pilot is already transmitting. If the pilot starts to talk during a reply, the reply stops and they carry on. If NordoBMS closes or crashes mid-reply, OpenFreq lets go of the radio.
- The message format is described at the top of `CompanionService.cs` in the patch.

The patch changes OpenFreq's files, so it's under OpenFreq's licence, MPL-2.0.
