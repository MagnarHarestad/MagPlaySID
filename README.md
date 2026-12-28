# MagPlaySID

A universal music and video player for Windows, macOS and Linux. It plays the retro tracker formats -
SID, MOD, XM, IT and S3M - beside MP3, WAV, FLAC, OGG and AAC, and films too, and shows how the music
is played: a `.sid` runs on an emulated C64 and is read back as tracker rows, a module shows its own
patterns, and a recording's notes are heard as it plays - all of them on a piano, with a scope per
voice.

By Magnar Harestad of Censor Design. Built on the engine of the
[MagSID editor](https://github.com/MagnarHarestad/MagSID).

**Website and download: [magnarharestad.github.io/MagPlaySID](https://magnarharestad.github.io/MagPlaySID/)** -
packages for Windows, macOS and Linux on the [releases](https://github.com/MagnarHarestad/MagPlaySID/releases)
page: Windows and Linux built on a PC by `tools/Release.ps1`, the Mac on GitHub by
`.github/workflows/macos-release.yml` (`packaging/magplaysid`).

```bash
dotnet run --project src/MagPlaySID -c Release -- tune.sid
```

## What it plays

- **C64 tunes:** `.sid` - PSID and RSID, PAL and NTSC, tunes in BASIC, 2SID and 3SID, the file format's
  version 5 with up to 15 SIDs in stereo, the SFX Sound Expander's FM chip and its digis, and digis
  streamed from an NMI - with the notes of those mixed from several channels, as in LMan's tunes. Compute!'s Sidplayer music too: `.mus`, with the `.str` beside it for stereo and the `.wds` words of a
  Singalong song shown line by line as the music flags them.
  The tune's own code runs on a C64 emulated cycle by cycle; 6581 or 8580, switched as it plays.
- **Songs as their editor saves them**, without exporting a `.sid`: SID Factory II's `.sf2`, all the songs in it, and the
  `.prg` song files of SID Duzz' It 2.0 and 2.1 and of Geir Tjelta's SIDSys 1.0, 18.4 and 18.6.
- **Tracker modules:** Amiga `.mod` as an Amiga 500 plays it, and `.s3m`, `.xm`, `.it` and `.mptm`.
- **Recordings:** WAV, FLAC, MP3, OGG and AAC (`.m4a`), their notes heard and shown as a piano roll.
- **Films:** MP4, M4V, MOV, MKV, WebM, AVI, WMV, MPG, TS and more, in the meter's place or full screen
  with a film player's controls: soundtracks, and subtitles from the film's own text tracks (MKV) or
  from `.srt`, `.vtt`, `.ass` and `.ssa` files. Decoded by Windows' Media Foundation or macOS's
  AVFoundation; what those cannot read, and films on Linux, by ffmpeg when it is installed. Which
  codecs play depends on the computer.

## What it does

- **Reads the tune back:** a `.sid` is transcribed into a score - notes, instruments, filter,
  patterns - shown as scrolling rows; click a voice for its instrument's envelope, hard restart and
  wave, pulse and filter programs. The music player a tune was made with is named (by SIDId's
  signatures), with how many times a frame it plays.
- **Playlists:** drop a folder for a playlist, keep your own with **♥ Add to playlist**, drag tunes
  into order or onto another playlist - several at once, selected with Shift or Ctrl - sort them,
  search every playlist, open and save M3U. Each playlist's play button plays and pauses it.
  Tunes opened from the file manager play in the window already open; several at once become a playlist.
- **Play controls:** shuffle - this playlist or all of them - crossfade into the next tune where the
  one playing would start again, repeat a tune without a gap or the playlist, hold fast-forward, click the time bar
  to jump, and every song of a tune as a round button. On Windows and Linux the keyboard's media keys and the buttons on
  headphones pause and change tune whatever window is in front, and the system shows what plays.
- **DJ voice:** an offline voice that introduces the tunes - when the playlist goes on by itself, and
  when you pick one or press next or previous. LJ Speech, or one of sixteen of Kokoro's American and
  British voices, calm or as at a party. Downloaded only when asked for; nothing is sent anywhere.
  Its button beside repeat switches it on and chooses its voice and style.
- **HVSC and Modland online:** browse and search all of the High Voltage SID Collection and Modland's
  modules, fetched as they play; download a folder as a playlist; keep a copy of HVSC on your computer
  and it is kept up to date by itself, where you choose to keep it (**Music archives** in the menu).
- **Search:** by words, or by what a tune is: `hubbard year=1985 length>5:00`. HVSC's tunes are found by title,
  composer, publisher, year, length, number of songs, music player and chip, in HVSC and in your playlists;
  Modland's by name and composer. Tunes you have played are found by their tempo and sound too: `bpm=120-130`,
  `filter=yes`, `digi=yes`, `ring=`, `sync=`, `speed=2`. A name spelled nearly right is found as well. The **?** in
  the search box has examples to click.
- **Export:** the notes of a tune, module or recording as sheet music (PDF or MusicXML), text or
  MIDI, and its sound as WAV, AIFF, FLAC, MP3, Ogg Vorbis, Opus or AAC (M4A) - a recording's in
  any format but its own.
- **To look at:** fourteen meters, a scope per voice or channel, and a piano; every format played at about
  the same loudness. **Menu > Graphics** draws the window another way where the graphics card will
  not, and **Menu > Colours** has five sets of colours for the notes, the scopes and the piano. In the Christmas
  meter a joystick or gamepad flies the sleigh: drop the parcels down the chimneys, the golden ones above all, and
  keep clear of the balloons and the cars.

Where it is going - a song format with every effect C64 players use, played in C# and checked
against the original frame by frame - is in [docs/PLAN.md](docs/PLAN.md).

## Layout

```
MagPlaySID.sln
src/
  MagPlaySID/              the app: the player window, the tracker rows, the piano, playlists, the DJ voice
  MagPlay.C64/             a C64 for SID tunes - CIA timers, interrupts, the raster, banked memory, the FM chip
  MagPlay.Score/           the score format tunes are transcribed into, and its C# player
  MagPlay.Transcribe/      any .sid into a score
  MagPlay.Amiga/           tracker modules - MOD, S3M, XM and IT - played and read as patterns
  MagPlay.Audio/           recordings decoded, and their notes heard
  MagSid.Core/             from the MagSID editor: the song model and the grid finding transcription uses
  MagSid.Sid/              from the MagSID editor: a reSID port - the chip itself
  MagSid.Playback/         from the MagSID editor: the 6502, the .sid and Sidplayer loaders, the audio output
  MagSid.Audio.PortAudio/  sound through PortAudio on Windows, macOS and Linux
packaging/magplaysid/      the release packages
tools/                     building the packages, releasing, and making the list HVSC is searched by
docs/                      the website
```

## Building

Needs the .NET 8 SDK.

```bash
dotnet build MagPlaySID.sln
```

## License

MagPlaySID is free software: you can redistribute it and/or modify it under the terms of the GNU
General Public License as published by the Free Software Foundation, either version 2 of the License,
or (at your option) any later version. It is distributed in the hope that it will be useful, but
WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
PARTICULAR PURPOSE. See [LICENSE](LICENSE) for the full text.

Its SID emulation is a C# translation of reSID by Dag Lem, which is licensed under the GPL, version 2
or later - so MagPlaySID is too. The third-party software it includes, and what it downloads only when
asked - the DJ voice's engine and voices - is credited in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
