#!/bin/bash
# Builds MagPlaySID for Windows or Linux as one self-contained executable and packs it.
#   packaging/magplaysid/package.sh win-x64 0.1    -> out/win-x64/MagPlaySID-0.1-windows-x64.zip
#   packaging/magplaysid/package.sh linux-x64 0.1  -> out/linux-x64/MagPlaySID-0.1-linux-x64.tar.gz
# Both are built on a Windows PC, from Git Bash; tools/Build-Packages.ps1 builds the two at once.
# Nothing to install first: .NET is inside, and the native libraries (Skia, PortAudio) are beside the
# program or in it. The Mac app is package-macos.sh's, and is built by GitHub.
set -euo pipefail

rid="$1"
version="$2"
root="$(cd "$(dirname "$0")/../.." && pwd)"
out="$root/out/$rid"
dir="$out/MagPlaySID-$version"

# The code comes compiled ahead of time: the window and the first sound in half the time, on a
# first start most of all, for a quarter more to download.
ahead=true

# On Windows the native libraries - Skia, HarfBuzz, ANGLE, PortAudio - sit beside the exe: packed
# inside it, each new version unpacked them into %TEMP%\.net on its first start, slowly, and left
# them there. On Linux they stay inside, so the one file can be installed alone (see README.txt).
unpack=true
case "$rid" in win-*) unpack=false ;; esac

# How many things to build at once; everything the processor has, if nobody says.
workers="${WORKERS:-$(nproc)}"

rm -rf "$out"
# Each system has a build folder of its own, kept for the next time, so that both can be built at
# once without writing over each other's files.
dotnet publish "$root/src/MagPlaySID" -c Release -r "$rid" --self-contained true \
  -m:"$workers" --artifacts-path "$root/out/build/$rid" \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=$unpack -p:PublishReadyToRun=$ahead \
  -p:DebugType=none -p:Version="$version" -o "$dir"

cp "$root/LICENSE" "$root/THIRD-PARTY-NOTICES.md" "$dir/"

case "$rid" in
  win-*)
    package="$out/MagPlaySID-$version-windows-${rid#win-}.zip"
    # Windows' own tar, which writes a .zip as well; Git Bash's does not.
    (cd "$out" && "$(cygpath "$SYSTEMROOT")/System32/tar.exe" -a -cf "$(basename "$package")" "MagPlaySID-$version")
    ;;
  linux-*)
    # A launcher entry and the icon, for whoever wants it in their menu (see README.txt).
    cp "$root/docs/logo.png" "$dir/magplaysid.png"
    cat > "$dir/magplaysid.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=MagPlaySID
Comment=Plays C64 .sid tunes, tracker modules and recordings, and shows how they are built
Exec=MagPlaySID %f
Icon=magplaysid
Categories=AudioVideo;Audio;Player;
MimeType=audio/prs.sid;
DESKTOP
    cat > "$dir/README.txt" <<README
MagPlaySID $version for Linux (${rid#linux-})

Run ./MagPlaySID, or ./MagPlaySID tune.sid to play one - or drop a .sid, a .mus, a tracker
module, a recording, an M3U playlist or a whole folder on the window.
Sound goes through PortAudio (ALSA, or PulseAudio/PipeWire through ALSA).
The DJ voice (Menu > DJ voice) is downloaded only when it is switched on.

To have it in the desktop menu:
  install -Dm755 MagPlaySID ~/.local/bin/MagPlaySID
  install -Dm644 magplaysid.png ~/.local/share/icons/hicolor/512x512/apps/magplaysid.png
  install -Dm644 magplaysid.desktop ~/.local/share/applications/magplaysid.desktop
README
    package="$out/MagPlaySID-$version-linux-${rid#linux-}.tar.gz"
    # Windows keeps no mark for what may be run, so the archive is told: the folder and the program
    # may, the other files are only read.
    name="MagPlaySID-$version"
    (
      cd "$out"
      tar --owner=0 --group=0 --mode=755 --no-recursion -cf package.tar "$name" "$name/MagPlaySID"
      tar --owner=0 --group=0 --mode=644 --exclude="$name/MagPlaySID" -rf package.tar "$name"/*
      gzip -9 -c package.tar > "$package"
      rm package.tar
    )
    ;;
  *)
    echo "Unknown runtime $rid" >&2
    exit 1
    ;;
esac

echo "$package"
