# AGENTS.md - start here (Claude Code, Codex and other coding agents)

Repo: **MagPlaySID**, a C64 `.sid` player (and tracker modules, recordings, HVSC/Modland online, a DJ
voice) in C# / .NET 8 with Avalonia 11 and SkiaSharp 2.88, for Windows, macOS and Linux. Owner:
Magnar. He works on this repo from more than one computer; this file is what travels with it. An
agent's own memory stays on the computer it was written on, so anything every computer needs is here.

## 1. Moving between computers

- **Paths differ per computer**: the repositories are in `%USERPROFILE%\GitHub\` on every computer
  (`$env:USERPROFILE` in PowerShell). Write repo-relative or `%USERPROFILE%` paths, never a user folder.
- **VICE**: when a C64 program must be run, use Magnar's latest one, 3.11:
  `%USERPROFILE%\iCloudDrive\_C64 Programming\GTK3VICE-3.11-win64` (the C64 is `bin\x64sc.exe`).
- **Start with** `git status` and `git pull` (`main` only, no branches). Work left uncommitted on
  another computer is not here: if something you expect is missing, ask before redoing it.
- **Git identity** may not be set on a computer. Don't set a global one; commit with the identity of the
  earlier commits: `git -c user.name="<name>" -c user.email="<email>" commit ...`, both from
  `git log -1 --format='%an / %ae'`.
- **Line endings**: Git keeps LF in the repo (`core.autocrlf=true` on Windows); working files may be
  CRLF. Git Bash's `sed -i` can drop the CRs from a whole file. Before committing, `git diff --stat`
  must show only the lines you changed - a whole file changed means its line endings did; put them back
  (`sed -i 's/\r*$/\r/' file` restores CRLF).
- **Tools**: the .NET SDK (8 or newer; it targets net8.0) and `gh` (logged in to GitHub) are needed.
  Python and Blender may be missing: don't count on them. Blender is only for re-exporting the 3D models
  (section 5).

## 2. Rules from the owner

- Magnar writes English, sometimes Swedish: answer in the language he wrote in. Code, comments,
  commits and release notes in English.
- **Commit, push, publish or release only when he asks.** Leave finished work uncommitted until then.
  Stage files by name, never `git add -A`.
- **"Publish" means `publish-latest`** (section 3), not a release, and not a test build somewhere else:
  don't make separate test builds for him to try. When a change is done and he asked for a publish,
  publish to `publish-latest`; that is the build he runs.
- Stop only programs you started. If MagPlaySID is running from `publish-latest`, ask him to close it.
- Comments in the code's own style: whole sentences, plain words, British spelling (colour, normalise,
  metres), saying what the code does and why. No debug code left behind.
- Commit messages: a title line - `X.Y: what is new` for a release - then a body in plain words, then
  `Co-Authored-By: <your tool> <noreply@...>`.

## 3. Build, run, publish

- Build: `dotnet build MagPlaySID.sln` (or `src/MagPlaySID` alone). No test projects in this repo:
  check a change by building, and by rendering or running it.
- Run: `dotnet run --project src/MagPlaySID -c Release -- tune.sid`.
- **Publish to `publish-latest`** (repo root, git-ignored):
  1. Check no `MagPlaySID.exe` is running from `publish-latest`.
  2. Publish to a scratch folder outside the repo:
     `dotnet publish src/MagPlaySID -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false -p:PublishReadyToRun=true -p:DebugType=none -o <scratch>`
     (`-p:Version=X.Y.N` marks a build in between releases). The project file has a Windows build compiled ahead of time as
     one whole with .NET and Avalonia (`PublishReadyToRunComposite`), which starts a quarter quicker.
  3. Copy every file from there (the exe and its native DLLs) into `publish-latest`.
  4. Compare the exe's MD5 in both folders; tell him the path and the MD5.

## 4. Releasing

Windows and Linux are built on Magnar's PC; GitHub builds only the Mac packages, as a Mac app can only be
signed on a Mac. His choice (2026-12-26), and the way his other repos do it: no workflow here starts from a
push or a tag, and none builds Windows or Linux.

1. Raise `<Version>` in `src/MagPlaySID/MagPlaySID.csproj`. The app compares versions as .NET's
   `System.Version` (`UpdateCheck.cs`) and shows two parts: after the dot is a whole number, so 1.99 <
   1.100 and 2.01 is the same as 2.1. Write no leading zeros: after 2.0 comes 2.1.
2. In `docs/index.html` (the website) change the version in `<span id="version">`, the three download
   links (`releases/download/vX.Y/MagPlaySID-X.Y-...`) and the version in the script's comment.
3. Write what is new for people using the app in a Markdown file outside the repo. Notes as earlier
   releases have them:

   ```markdown
   ## MagPlaySID X.Y

   **Aurora meter**
   - What changed, in a short sentence a listener understands.
   ```
4. Commit (`X.Y: ...`) and push `main`.
5. `powershell -ExecutionPolicy Bypass -File tools/Release.ps1 -Notes <notes.md>` does the rest, in about 5
   minutes: builds the Windows and Linux packages, tags the commit, opens a **draft** release with them,
   starts `.github/workflows/macos-release.yml` for the Mac packages (Apple Silicon and Intel) and waits for
   it, looks that everything is there and publishes. The website's downloads and the app's "update in one
   click" follow the latest published release, so it is not published without the Mac packages. Did the Mac
   build fail, the draft stays: put it right and run it again with `-Resume`.

- `tools/Build-Packages.ps1` (or `Release.ps1 -DryRun`) only builds the two packages, into `out/`: both at once,
  each in a build folder of its own (`out/build/<system>`, kept, so the next build takes seconds), at low priority and
  with two of the processor's threads left free. `packaging/magplaysid/package.sh` makes one of them, in Git Bash.
- The Linux package can be tried in WSL: unpacked, `./MagPlaySID --voice /none /none < /dev/null` starts the program
  without a window and ends with 0.

## 5. Map of the code

- `src/MagPlaySID/` - the app: `PlayerWindow.cs` (the window; feeds every meter from one timer),
  `UpdateCheck.cs` / `AppUpdate.cs` (updates), `Player/` (the meters and the tracker view).
- `src/MagSid.*`, `src/MagPlay.*` - the C64 and SID emulation, playback, audio output, tracker modules,
  sheet music; `README.md` has the full list. `docs/PLAN.md` - how it fits together.
- **One window** (`OneWindow.cs`): Windows and Linux start the program again for each tune double-clicked. The first to
  start keeps `running.lock` beside the settings locked; one started later sends it its files through a pipe and ends. Files
  that come within 0.3 s of each other are opened as one playlist, as Explorer starts one program per file. So a build started
  while MagPlaySID runs from `publish-latest` only brings that window forward: close it first. Only `--graphics=` with
  another way than the one kept starts a second one. A Mac needs none of it: it sends the running program an event.
- **Media keys** (`MediaKeys.cs`): the system hands them to the program that says it plays. `Refresh` tells it what plays, and
  a key does what the window's button does (`PressMediaKey`). Windows: the media transport controls, WinRT called as plain COM;
  Linux: an MPRIS player on D-Bus, with the library Avalonia brings. Both can be driven from another program without a window
  to be seen: `GlobalSystemMediaTransportControlsSessionManager` from PowerShell, `gdbus` in WSL. A Mac has none yet.
- **Films** (`Video/`): `FilmFile.Open` tries the computer's own engine - `MediaFoundation.cs` on
  Windows, `AppleFilm.cs` (AVFoundation) on a Mac - then `FfmpegFilm.cs`, which runs an installed
  ffmpeg. `VideoDecoder` lays sound and picture on the film's clock; `FilmTiming.cs` puts right the
  moments Media Foundation gets wrong; `Subtitles.cs` reads subtitle files and MKV text tracks;
  `VideoView.cs` draws the picture, the subtitles and the full-screen controls. `AppleFilm` has only
  been compiled, never run on a Mac.
- **Repeating a song** is done inside the sound, never by opening it again: `ITunePlayback.RestartAt` is the
  sample after which a tune starts again by itself, and `PassAt` says how many times it has and where in the
  song it is. Tune samples count on over the repeats. `PlayerWindow.CameToEnd` decides: a song that comes
  round by itself (`ComesRound`) just plays on; the others have their next round made ready on another
  thread and joined at the exact sample. The repeat belongs to the song: another tune or sub-song clears it.
- **Jumping in a .sid** (`C64Places.cs`): while a tune is measured, the C64's whole state is kept every 4 s
  (`C64.Snapshot`), and a jump goes on from the nearest one. Anything new that has a state in the C64 (a chip's
  field, a CPU flag) must be in its `CopyFrom`, or a jump sounds different from playing there.
- **Songs as their editor saves them** (`src/MagSid.Playback/Songs/`, `SidFile.SongFile`): `SongFile.Read` tells them by what is in
  them, as sound fonts are `.sf2` too and a `.prg` can be anything. A `.sf2` has its driver in it (`Sf2File.cs`; its other songs are chosen by
  a routine put in after the file). SID Duzz' It's and SIDSys's files are the song alone: a `SongPlayer` works out each call here, and four
  pages in the C64 hold the routine that writes it to the SID and all that is remembered between calls - keep it all there, or
  jumps and the song's length go wrong. Read a song with `At`, which goes round at the memory's end: a damaged file can point anywhere.
  A SIDSys file does not say which of three players it is for: 1.0 has 16 columns of sounds and the older ones 9 (`SidSysSong.Read`), and
  18.6 is told from 18.4 by vibratos and gate times that only it has (`SidSysSong.Older`). `PitchTrace` does not follow them, there being no
  player to follow. SID Duzz' It and SID Factory II have no licence: their players are read to understand, no code of theirs is copied and
  no song of theirs is kept here.
- **The time bar before the length is known**: `PlayerWindow.BarLength` is the length measured, or until then the
  likely one of HVSC's list (`_likelyLength`), which never ends a song.
- **The CPU reads and writes plain RAM straight** by two page tables that `C64.Bank()` sets. Whatever watches or
  changes what is behind an address must call it.
- **Tunes that make their own waves** (`Streamed.cs`): a register written over 1000 times a second is no note;
  the notes come from how often the test bit starts the wave again.
- **The instrument panel** (`ScoreView.DrawPanel`): wave, pulse and filter have places set by the view's height alone, so
  nothing in it moves with the music. Keep it so. Nor may anything in it flash: no mark on the step sounding (Magnar had it taken
  out after 2.14), an instrument and a page of a program stay half a second, lamps fade, the resonance and how the cutoff moves are
  read five times a second and the filter's curve glides as one piece. The pulse width and the cutoff themselves are always those
  of the call sounding: held as well, they lagged behind the music, and Magnar asked for them as they are played.
- **Selected tunes** (`PlaylistStrip.Selection.cs`): Shift or Ctrl and a click marks tunes (`IsMarked`), to be dragged or
  added together. It is apart from the list box's `SelectedItem`, which is the tune playing and moves with it. A playlist takes in no
  tune it has already (`NotIn`): told by the file, or by what is in it (`PlaylistTune.Contents`), as a tune often lies in several folders.
- **The search** (`TuneQuery.cs` reads what is typed, the same for the playlists - `PlaylistStrip.Search.cs` - and the
  collections - `MusicCatalog.Search.cs`): words, and conditions such as `year=1985-1987` or `length>5:00`. All conditions about a
  song must hold for the same song, and that one is played (`Playlist.FoundSongs`). Misspellings (`Spelling.cs`) are looked for only
  when nothing is found as typed. The names, years and lengths of HVSC's tunes are in `Hvsc.index` (`HvscIndex.cs`), found by the file's
  MD5, so it works for a tune in any folder. `tools/HvscIndex` makes it: run it with a new HVSC
  (`dotnet run --project tools/HvscIndex -c Release -- <C64Music>`, about a minute). Tunes newer than it are read from the user's own
  copy of HVSC. Tempo, speed, filter, ring, sync and digi are not in it, as only playing a song tells them: Magnar chose to have them
  collected as songs are played, in `tunes.json` (`TuneHistory.Heard`, told by `SongSound.cs` from the recording made for the
  notes), so they find only what has been played. The tempo is an estimate: it can be half or double, and a song with no steady
  beat has none.
- **Repeat, shuffle and the DJ** (`PlayerWindow.ByIcon`): a click on an icon that is not lit opens its menu, and leaving
  the menu with the mouse switches it on (`WatchPointerLeave`); a click on a lit one switches it off.
- **Screens at 125 % and other scalings**: laptops have them, and a picture kept to be drawn again (`RenderTargetBitmap`)
  has more pixels than the window has units there. `DrawImage` is told the part of the picture in pixels and its
  place in units; 2.13 gave units for both, and the piano's keys lay beside the notes. Try such a view at 1.25 too.
- **A low window** (`PlayerWindow.ShareHeight`), as on a laptop whose screen is scaled up (1536 x 793 units): the scopes are
  half as high, so the rows and all of the instrument panel fit under them. By the window's height and the text's size
  alone. The piano is always whole: the buttons lie on the title's line and the song picker beside the play controls, so
  neither has a line of its own. Try a view there, at 1180 x 900 and at the least, 900 x 600.
- **Priority when the computer is busy** (`ProgramPriority.cs`, `WindowPriority.cs`, `Shortage.cs`): sound, then the
  window's buttons, then the meters, then the notes. A thread of low priority must never be starved: .NET's garbage
  collection waits for every thread, and one that got no time stopped the sound for seconds. So work on such a
  thread is done within `using ProgramPriority.Working()`.
- **Shapes with many corners, wide lines and blurred ones** are drawn through `Player/SmoothMesh.cs` (outlines kept in
  `SmoothShape.cs`), as triangles whose rim fades over a pixel. Skia works such shapes out on the processor and sends the card a
  picture of each, about 1 ms apiece over a full screen: the Landscape and Neon meters took 28 and 45 ms that way, and take
  under 1 now. Small shapes and plain rectangles are quick in Skia itself. Without a graphics card it is the other way
  round, so Skia draws them itself then (`SmoothMesh.ByCard`): try both. What seldom changes is drawn once into a picture
  (`PianoView.Unlit`). `SKVertices` takes whole arrays only: a few kept sizes, what is over filled with triangles of no size.
- **The SID chip** (`MagSid.Sid/SidChip.Run`) works out up to 32 cycles at once where no envelope steps and no oscillator
  starts another over, and goes cycle by cycle (`Clock`) elsewhere. The two must give the very same samples: a change to a
  wave, the filter or an envelope goes in both, and is checked by hashing the sound of many tunes before and after.
- **What bends a note is kept apart from its instrument** (`MagPlay.Transcribe`): slides, glides, vibrato and detune belong to the
  rows, or to the instrument's own vibrato, and the wave program is only what the tune's wave table has. There are three ways of telling:
  - **GoatTracker** (`GoatTracker.cs`, `Music.GoatTracker.cs`): the player is found by its code, and its variables are read before each
    call: rows, notes, instruments and commands as the tracker has them, and the instruments' own tables from its memory.
  - **Any other player that is called** (`PitchTrace.cs`, `Music.Traced.cs`): each call is run once more beside the C64, by a CPU of its
    own over a copy of the memory, and every number is followed from the tables it was read from into the frequency registers. That
    gives the note behind each pitch, and what the player added to it. It must never touch the C64 it follows.
  - **The rest**, and what cannot be followed: from how the pitch moves alone (`Music.Bends.cs`).

  What the score cannot say is put right by the raw layer, so the score always sounds exact: judge a change by how much of what is *heard*
  the music itself gets right, by how many instruments and wave steps there are, and by reading the rows of some tunes.
- **Reading a tune's notes** (`MagPlay.Transcribe`, `MagPlay.Score`) goes over tens of thousands of calls: no list, set or
  lambda is made per call there, as the memory cleared up afterwards stops every thread, the sound's too.
- **Shader meters** (`Player/ShaderMeterView.cs` and its subclasses, such as `AuroraView`): one SkSL
  shader each, fed the bass, middle, treble, eight bands, a beat and the tune's time. SkiaSharp 2.88's
  SkSL has no `smoothstep` and only fixed-length loops. Never multiply time by a music level
  (`time * (a + b * mid)`): every change in the music then throws the picture far ahead, more the longer
  the tune has played. Use `travel`, or sum a phase of your own in `Prepare` and pass it in `AddInputs`,
  as `AuroraView` does.
- **A new meter** goes last in `MeterKind` (the settings keep the chosen one by its number) and where it is
  to be shown in `Meters.Order` and `PlayerWindow.ShaderMeters`.
- **Shaders cannot run without a graphics card**: drawing one on a CPU surface crashes SkiaSharp
  (meters draw `Fallback` there). To check what a shader does over time, port its SkSL to C# and render
  frames from that.
- **Fireworks and Christmas** (`FireworksView.cs`, `ChristmasView.cs`): several passes each, drawn in
  `DrawSelf`; sparks, snow and dust are `LightStreaks`. The Christmas city is followed ray by ray.
  Direct3D's compiler writes out every call of a function: calling the city's `town()` in nine places
  took it half a minute, so each shader calls its distance function in one place, in one loop, and the
  scene is split in three shaders, built one per picture behind the plain fallback. A chimney's place is
  worked out both in C# (`Chimney`) and in the shader (`town`): change them together. SkSL here also has
  no `mod` and no `atan` of two numbers.
- **The game in the Christmas meter** (`ChristmasView.Game.cs`): the first move of a joystick or gamepad while the meter is
  shown takes the reins; 15 s without a touch gives them back. `At` is the sleigh's way, flown by hand or by itself (`Way`),
  and everything that asks where the sleigh is or was goes through it. Where a parcel lands is worked out as it is thrown
  (`Land`), so the ring, the picture and the score agree. Without a joystick the flight must be the very same as before.
  `Gamepads.cs` reads them, on a thread that rests unless `Want` is called: XInput and winmm, Linux's `/dev/input/js*`,
  Apple's GameController. None has been tried with a real joystick yet, the Mac's never run.
  Balloons and airships hang over one row of houses or the other, so the player has to change sides; one house in some has
  a golden chimney, worth more; a parcel on a car costs points. Where on its roof a chimney stands comes from whole-number
  arithmetic, the same in C# (`Chimney`) and in the shader, and the lots come round every `Round` (970) of them.
- **How fast a meter is** depends on the card's own speed, which falls to a tenth when it has little to do: a
  meter that takes 3 ms flat out took 10 at sixty pictures a second, and 25 at the card's idle speed. Time it at the
  pace of the window, or on Windows' software device (ANGLE's WARP), whose times are steady. `PixelBudget` times the Christmas meter now and then and makes
  fewer pixels when it is too slow. In its shader, `town` and `team` leave out what is far away by boxes round each
  group of things (a box too small makes edges disappear), and `ReachSource` first finds how far each 4 by 4
  square of rays goes through clear air.
- **The colours** (`SidPlayerPalette.Schemes`, Menu > Colours): five sets for the voices, the notes and the window's accent;
  Classic, the first, is the one everybody had before, and stays the default (Magnar's choice). `AccentBrush` hands out brushes
  that change colour themselves when another set is chosen, so a control given one needs no telling; what keeps a colour in a
  picture or a shape of its own has to ask again (`VoiceScopeView.Recolour`, `PianoPainter`). The meters keep their own colours.
- **The piano** (`Player/PianoPainter.cs`): the keys, their shadows and three slow lamps, painted by Skia. The lamps move all the
  time, paused and without a tune too (`PianoView.MoveLamps`; Magnar asked for it), and the keys unlit are kept as pictures. There is one
  shadow, laid between the white keys and the black ones, so it falls the same way from every key. Shadows thrown away from each lamp made
  some fall to the left and some to the right, and the white between two black keys grey: Magnar had them taken out after 2.20.
- **Digis mixed in software** (`MagPlay.Transcribe/DigiMixer.cs`, shown by `ScoreView.Digi.cs`): ThcMOD's tunes, as LMan's, play up to
  four channels of a module through the third voice, and never tell the chip a note. The notes are read from the mixer itself, in
  the zero page, once a frame: how far it steps through a sample is the pitch, and a place it would not have come to by itself a new
  start. `SamplePitch.cs` hears what note the sample itself is. None of ThcMOD's own code is in here.
- **The Dancer meter** (`Player/FaceView.cs`, menu name Dancer, class still Face): a dancer posed by a
  skeleton of 19 bones. Her model is `Player/Face/dancer.gz`, made from Blender's human base mesh by
  `3d-objects/export-dancer.py` (how to run it is at its top). No embedded resource may be named
  `name.xx.ext` with `xx` a language code: MSBuild takes it for a translation and leaves it out of the
  program - `dancer.bin.gz` went that way.
  - Model units are metres: x to her left, y behind her (she faces -y), z up.
  - On loading, in this order: `HeadWhole`, `Groin`, `PartLips` (bone weights fixed), then
    `Reshape`: `Breasts` and `Hips` reshape the skin in the model's own measures, then each bone's
    length and thickness are changed by `Dancer.Shape`. `Dancer.Tall` is her height after that; the
    full-body camera aims from it.
  - Her hair is drawn in two parts, behind her and before her. Which part a point goes in is told by
    `MapSkin`, a small depth picture of her skin made for each frame, so `LayBody` must come before `LayHair`.
  - What keeps her hair from going frizzy (`Hair`): her head's movement is shared out over the steps of a picture, no piece of a hair turns
    more than 60 degrees from the one before it, and a point takes some of its speed from those beside it. Judge a change there over a whole
    lively dance, by how many points shake and how many pieces are folded back, and by pictures of leaps.
  - Her clothes (`FaceView.Clothes.cs`, made by `Dancer.Dress` after `Reshape`): what is worn close is cut out of
    her own skin's triangles and moves as the skin does; the skirt and the strips are cloth, simulated in
    `Clothes` and drawn finer than simulated. Their points and triangles come after her skin's in the same
    arrays (16-bit indices: at most 65,535 points in all), so they are sorted, lit and lined with her.
  - Her bow (`FaceView.Bow.cs`): every 15 to 25 s she takes it from her back, goes into one of six `Stances` and shoots a burning
    arrow, 15 times in 100 at the viewer. Bow, quiver and arrows are points and triangles after her clothes', in the same arrays. Her
    arms are bent by where her hands have to be (`TwoBones`); `Steady` keeps them from turning quicker than a body can, as the
    shortest way between the dance and a stance may change sides from one picture to the next.
  - Unlike the shader meters, `FaceView` draws on the CPU (only its contour lines need the graphics
    card). So a small console app with a `ProjectReference` to `src/MagPlaySID` can make a `FaceView`
    by reflection, set its camera fields, call `DrawSelf` on an `SKSurface` and save PNGs. That is how
    her shape has been checked; such tools belong in a scratch folder, not the repo.

## 6. State (2026-12-29)

Released 2.21 (`v2.21`): the piano's shadows short, soft and the same for every key, its light moving without music too, and the Dancer's hair smooth in leaps and quick turns.

2.20: songs as SID Factory II, SID Duzz' It 2.0/2.1 and SIDSys 1.0, 18.4 and 18.6 save them, and the Dancer's hair no longer thrown about by her quiver. The songs were checked call by call against the players
themselves (3,000 calls a song, SID Factory II 1,500): SID Factory II 71 songs of 71 alike, SID Duzz' It 137 of 147 from CSDb and 137 of 140 from
Magnar's own disks, SIDSys 1.0 50 of 52, 18.4 and 18.6 226 of 226. The others are apart only in notes past the end of the note table, where the players
read whatever follows it. A SIDSys 18 song with none of 18.6's marks is played as 18.4's; four copies of one song on his disks (GROGS DANCE) are such
and were probably made with 18.6. Not read: SID Duzz' It before 2.0 and the previews of 3.0. Nobody has listened to these songs in the program yet.

2.19: tunes whose note table has silent places (frequency 0, a rest) are followed too, and a dip just before a glide is written once. 2.18: slides, glides and vibrato in the notes instead of in the instruments, GoatTracker tunes read from their own player, the player of other tunes followed. 2.17: the search by what a tune is, one window, media keys, the notes of digis mixed in software, a piano with depth and light, sets of colours, balloons and golden chimneys in the Christmas game, the Dancer's bow. 2.16: a game for joystick and gamepad in the Christmas meter, the buttons on the title's line and a whole piano in low windows, no duplicates in playlists. 2.15: an instrument panel where nothing flashes. 2.14: the piano right again on scaled screens, a layout for low windows; the first built on Magnar's PC. 2.13: seven meters, the scopes, the piano, the SID chip, the start and the opening of tunes made quicker. 2.12: the Christmas meter is lighter and keeps up with slower graphics cards. 2.11: heavy digi tunes open and jump at once, song lengths take in filter sweeps, a clearer instrument panel. 2.10: several tunes selected and carried, the sound first when the computer is busy, glides in the notes, the Dancer's clothes. 2.9: repeats without a gap, the wheel over the meter. 2.8: the Dancer's hair and shape, and song lengths put right. 2.7: two meters, New Year
fireworks and Christmas sleigh. 2.6: the user's copy of
HVSC keeps itself up to date (`HvscKeeper.cs`,
`HvscPlaceWindow.cs`: asked once where it is to be kept, copied there, then updated; playlists follow
the tunes an update moves). 2.5 brought films on a Mac; the website was redesigned after it.
