<p align="center">
  <img src="docs/banner.png" alt="Kazoo" width="100%">
</p>

<p align="center">
  <a href="https://github.com/slashneck/Kazoo/releases/latest"><img src="https://img.shields.io/github/v/release/slashneck/Kazoo?style=flat-square&color=ff6b35&labelColor=17120e&label=release" alt="Latest release"></a>
  <a href="https://github.com/slashneck/Kazoo/releases"><img src="https://img.shields.io/github/downloads/slashneck/Kazoo/total?style=flat-square&color=ffd23f&labelColor=17120e" alt="Downloads"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%26%2011-58b4ff?style=flat-square&labelColor=17120e" alt="Windows 10 and 11">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0-4fd69c?style=flat-square&labelColor=17120e" alt="GPL 3.0"></a>
</p>

<p align="center">
  <a href="https://github.com/slashneck/Kazoo/releases/latest"><b>Download for Windows</b></a>
  &nbsp;&nbsp;|&nbsp;&nbsp;
  <a href="#features">Features</a>
  &nbsp;&nbsp;|&nbsp;&nbsp;
  <a href="#discord">Discord</a>
  &nbsp;&nbsp;|&nbsp;&nbsp;
  <a href="#building">Build it yourself</a>
</p>

<br>

Kazoo is a soundboard for Discord, games and anything else that listens to a microphone. Click a pad or press a hotkey
and everyone in the call hears it, together with your voice. It sets up its own virtual mic, so there is nothing to
route and no server slots or Nitro to think about.

## Features

**Your sounds, your way.** From one-second memes to whole songs up to ten minutes. Drop in MP3, WAV, OGG, Opus, FLAC, M4A or the audio of a video. Trim it, give it a color and an
emoji or a picture, and sort everything into boards. A pad can restart, layer, toggle, loop or play only while you hold
it, and it can hold several takes, so the same joke doesn't sound the same twice.

**Catch what just happened.** Switch Catch on and Kazoo remembers the last seconds of your PC or only of Discord. Your
friend said something legendary? Press the hotkey and it's a pad. (Needs
Windows 11.)

**Discover.** Search thousands of free sounds and songs without leaving Kazoo, listen to them and add them with one click.
They come from Freesound and Jamendo through [Openverse](https://openverse.org), and Kazoo remembers who made them.

**Twists.** Chipmunk, slowed, reverse, underwater, cave, phone and fried, live on any sound.

**Two volumes.** One knob for you, one for everyone else. Mute yourself and only they hear it, or the other way round to
try something out first.

**Reaction sounds.** Pick an entrance for when you join a call and a sound for when you leave one.

**No more broken ears.** Every sound is brought to the same loudness, and a limiter catches the rest.

**Little things.** Quick search over your game, recording from your mic, sounds that get quieter while you talk,
push-to-talk that is held for you, packs to share with friends, and an export that fits Discord's own soundboard.

## Discord

Click **Set it up for me** once and you're done. Kazoo installs a virtual mic, mixes your real mic and your sounds into it,
and makes it the Windows default while Kazoo runs. Discord follows as long as its input device is set to **Default**. When
you close Kazoo, the mic you had before is the default again.

**Known problem:** Noise Suppression and Krisp in Discord keep speech and remove the rest, so sounds come out muffled or cut
off. Turn them off under Voice & Video while you use Kazoo, and back on when you talk without it. Automatic
Gain Control makes sounds far too loud, so turn that off too. Echo Cancellation can also damage them.

The virtual mic is [VB-CABLE](https://vb-audio.com/Cable/) by VB-Audio. It is donationware, all participations are
welcome. Kazoo downloads it from VB-Audio and leaves one device called "Kazoo Mic" instead of a list of cables. If you
already have VB-CABLE, Kazoo uses that one and doesn't change it.

## Install

Download `KazooSetup` from the [latest release](https://github.com/slashneck/Kazoo/releases/latest) and run it. It installs
for your Windows account only and keeps itself up to date. Windows asks for admin rights once, when you add the virtual
mic.

The setup isn't code signed yet, so Windows SmartScreen may say it "protected your PC". Click **More info** and then
**Run anyway**. Every release lists the SHA-256 checksum of its files.

You need Windows 10 (version 1903 or newer) or Windows 11, 64 bit. The window uses the Microsoft WebView2 Runtime, which
comes with Windows 11 and most Windows 10 PCs.

## Where your files are

| What | Where |
| --- | --- |
| Sounds, boards and settings | `%AppData%\Kazoo` |
| The program | `%LocalAppData%\Programs\Kazoo` |

Updates only replace program files. Uninstalling removes the program and the virtual mic it installed, and leaves your
sounds and settings where they are.

## Privacy

Everything stays on your PC. There is no account, no telemetry and no upload. Kazoo goes online for three things: it asks
GitHub whether a new version exists, which you can switch off in Settings, it downloads VB-CABLE from VB-Audio when you
set up the virtual mic, and it asks Openverse when you search in Discover, then gets the sounds you pick from their site. Catch is off until you switch it on, and it keeps its few seconds in memory only.

Please ask before you record people.

## Building

You need the .NET 8 SDK.

```powershell
.\build-release.ps1
```

The script publishes Kazoo and writes the setup, the update zip with its checksum and a source zip to `dist`. For
development, use `dotnet run --project src\Kazoo`.

## License

Copyright (C) 2026 slashneck. Kazoo is free software under the [GNU General Public License version 3](LICENSE): you can
use, change and share it, and any version you share has to stay under the same license with its source code available.
The license doesn't cover the Kazoo name or logo (GPLv3 section 7e), so please give modified versions their own name.

Kazoo is built with NAudio, NVorbis, Concentus, the WebView2 SDK and the .NET runtime. See
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
