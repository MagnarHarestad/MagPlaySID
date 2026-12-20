# Third-party notices

MagPlaySID contains or is derived from the following third-party software.

## reSID

`src/MagSid.Sid` is a C# translation of reSID, the MOS6581/8580 SID emulator engine by Dag Lem.
It follows reSID's `sid`, `voice`, `wave`, `envelope`, `filter` and `extfilt` classes; it was changed
in translation - only the single-cycle `clock()` path is ported, not the bulk-clocking or windowed-sinc
resampling paths - and is used by MagPlaySID for all of its audio.

```
reSID, a MOS6581 SID emulator engine.
Copyright (C) 2004  Dag Lem <resid@nimrod.no>

This program is free software; you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by
the Free Software Foundation; either version 2 of the License, or
(at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU General Public License for more details.
```

The GNU General Public License, version 2, is in [LICENSE](LICENSE).

## Shine

`src/MagPlaySID/Export/Mp3Encoder.cs` and `Mp3Tables.cs`, the encoder behind **Export sound as
MP3**, are a C# translation of Shine, the fixed-point MP3 encoder (https://github.com/toots/shine),
with its Huffman tables and analysis window. It was changed in translation: mono only, the smallest
Huffman table tried first, the input scaled so the sound comes out as loud as it went in, and a
frame's spare bits written as ancillary data. Shine's bit stream code credits Jean-Georges Fritsch,
C-Cube Microsystems, and P. Everett.

Shine is free software under the GNU Library General Public License, version 2:

```
This library is free software; you can redistribute it and/or modify it under the terms of the GNU
Library General Public License as published by the Free Software Foundation; either version 2 of
the License, or (at your option) any later version.

This library is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without
even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU
Library General Public License for more details.
```

As section 3 of that license allows, MagPlaySID applies the terms of the GNU General Public License,
version 2 - in [LICENSE](LICENSE) - to its translation.

## NAudio

MagPlaySID uses NAudio.Core 2.2.1 for its audio buffers and FFT. It is included in the
MagPlaySID executable.

```
Copyright 2020 Mark Heath

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## NLayer

MagPlaySID uses NLayer 3.0.1 (https://github.com/naudio/NLayer) to decode MP3 files. It is
included in the MagPlaySID executable.

```
Copyright (c) Mark Heath, Andrew Ward

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## NVorbis

MagPlaySID uses NVorbis 0.10.5 (https://github.com/NVorbis/NVorbis) to decode Ogg Vorbis files. It
is included in the MagPlaySID executable.

```
MIT License

Copyright (c) 2020 Andrew Ward

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## SharpJaad

MagPlaySID uses SharpJaad 0.2.0 and SharpJaad.AAC 0.2.0 (https://github.com/jimm98y/SharpJaad) to
read MP4 (.m4a) and ADTS (.aac) files and decode their AAC sound. SharpJaad is a C# port of JAAD
(https://sourceforge.net/projects/jaadec). It is included in the MagPlaySID executable. Its AAC
Huffman code books are also copied into `src/MagPlaySID/Export/AacTables.cs`, for the AAC encoder
behind **Export sound as AAC (M4A)**.

```
MIT License

Copyright (c) Lukas Volf

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## OggVorbisEncoder

MagPlaySID uses OggVorbisEncoder 1.2.2 (https://github.com/SteveLillis/.NET-Ogg-Vorbis-Encoder) to
write Ogg Vorbis files for **Export sound as Ogg Vorbis**, and its Ogg pages for Opus. It is a C# port
of the encoder in libvorbis, by the Xiph.Org Foundation. It is included in the MagPlaySID executable.

```
MIT License

Copyright (c) Steve Lillis

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

libvorbis, from which it was ported:

```
Copyright (c) 2002-2020 Xiph.org Foundation

Redistribution and use in source and binary forms, with or without modification, are permitted
provided that the following conditions are met:

- Redistributions of source code must retain the above copyright notice, this list of conditions
  and the following disclaimer.
- Redistributions in binary form must reproduce the above copyright notice, this list of conditions
  and the following disclaimer in the documentation and/or other materials provided with the
  distribution.
- Neither the name of the Xiph.org Foundation nor the names of its contributors may be used to
  endorse or promote products derived from this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR
IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND
FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE FOUNDATION OR CONTRIBUTORS BE
LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING,
BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR
BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT
LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Concentus

MagPlaySID uses Concentus 2.2.2 (https://github.com/lostromb/concentus), a C# port of the Opus codec
(https://opus-codec.org), to encode **Export sound as Opus**. Only its C# encoder is used, not the
native libopus it can also load. It is included in the MagPlaySID executable.

```
Copyright (c) by various holding parties, including (but not limited to):
Skype Limited, Xiph.Org Foundation, CSIRO, Microsoft Corporation,
Jean-Marc Valin, Gregory Maxwell, Mark Borgerding, Timothy B. Terriberry,
Logan Stromberg. All rights are reserved by their respective holders.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright notice, this
  list of conditions and the following disclaimer.

* Redistributions in binary form must reproduce the above copyright notice,
  this list of conditions and the following disclaimer in the documentation
  and/or other materials provided with the distribution.

* Neither the name of Internet Society, IETF or IETF Trust, nor the
   names of specific contributors, may be used to endorse or promote
   products derived from this software without specific prior written
   permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## SharpCompress

MagPlaySID uses SharpCompress 0.48.0 (https://github.com/adamhathcock/sharpcompress) to unpack
HVSC's .7z archive. It is included in the MagPlaySID executable.

```
The MIT License (MIT)

Copyright (c) 2014  Adam Hathcock

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## Nuked OPL3

MagPlaySID plays the FM chip of the SFX Sound Expander and FM-YAM cartridges - for SID tunes that
ask for it - with a C# translation of Nuked OPL3 1.8 (https://github.com/nukeykt/Nuked-OPL3), in
`src/MagPlay.C64/NukedOpl3.cs`. That file stays under the GNU Lesser General Public License, version
2.1 or later (https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html); its source is the file
itself, in this repository.

```
Nuked OPL3
Copyright (C) 2013-2020 Nuke.YKT

Nuked OPL3 is free software: you can redistribute it and/or modify
it under the terms of the GNU Lesser General Public License as
published by the Free Software Foundation, either version 2.1
of the License, or (at your option) any later version.

Nuked OPL3 is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU Lesser General Public License for more details.
```

## Microsoft BASIC for 6502

`src/MagPlay.C64/Basic/m6502.asm` is Microsoft's source of its 6502 BASIC, version 1.1 (1978), as
Microsoft published it at https://github.com/microsoft/BASIC-M6502. MagPlaySID builds it, with
changes of its own (`patches.py`, `tail.mac`, `glue.mac`), into the BASIC ROM its emulated C64 runs
BASIC tunes with (`Basic.bin`, `BasicKernal.bin`). The KERNAL routines beside it (`kernal.mac`) are
MagPlaySID's own.

```
MIT License 

    Copyright (c) Microsoft Corporation.

    Permission is hereby granted, free of charge, to any person obtaining a copy
    of this software and associated documentation files (the "Software"), to deal
    in the Software without restriction, including without limitation the rights
    to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
    copies of the Software, and to permit persons to whom the Software is
    furnished to do so, subject to the following conditions:

    The above copyright notice and this permission notice shall be included in all
    copies or substantial portions of the Software.

    THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
    IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
    FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
    AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
    LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
    OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
    SOFTWARE
```

## Compute!'s Sidplayer, as libsidplayfp carries it

`src/MagSid.Playback/Sidplayer/player1.bin` and `player2.bin`, which play Compute!'s Sidplayer
music (`.mus` files, and a `.str` beside one for a stereo tune), are the assembled code of
libsidplayfp's `src/sidtune/sidplayer1.a65` and `sidplayer2.a65` (https://github.com/libsidplayfp/libsidplayfp),
taken from libsidplayfp's own build: Sidplayer's player, by Craig Chamberlain, published by COMPUTE!
in "All About the Commodore 64, Volume Two", for one SID and for a second at $D500. MagPlaySID puts
them in where libsidplayfp does and points them at the music as it does (`SidplayerMus.cs`).

```
This file is part of libsidplayfp, a SID player engine.

Copyright 2011-2022 Leandro Nini <drfiemost@users.sourceforge.net>
Copyright 2007-2010 Antti Lankila
Copyright 2000-2001 Simon White

This program is free software; you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by
the Free Software Foundation; either version 2 of the License, or
(at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU General Public License for more details.
```

The GNU General Public License, version 2, is in [LICENSE](LICENSE).

## High Voltage SID Collection song lengths

`src/MagPlaySID/HvscLengths.json` holds lengths from the High Voltage SID Collection's own list of
song lengths (`Songlengths.md5`, https://www.hvsc.c64.org/), for the songs whose length
MagPlaySID cannot measure itself - music played at random, or timed by the clock - by HVSC's key
for each tune. MagPlaySID measures every song first, and uses these only when measuring finds no
length. Thanks to the HVSC crew for the collection and its lengths.

## SIDId

`src/MagPlaySID/SidPlayers.cs`, which names the music player a .sid was made with, is a C#
translation of SIDId's signature matching (`identifybytes`, `readconfig`) by Cadaver
(https://github.com/cadaver/sidid). `src/MagPlaySID/SidId/sidid.cfg` is SIDId's signature file, with
signatures by Ian Coog, Ice00, Ninja, Yodelking, Wilfred/HVSC, Prof. Chaos, Toddler-Boy and others,
and `src/MagPlaySID/SidId/sidid.nfo` is the HVSC crew's file of what each player is, who made it and
when - both as SIDId has them.

```
SIDId - Quick & dirty HVSC playroutine identity scanner
Copyright (C) 2006-2026 by the author & contributors. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice,
   this list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the
   documentation and/or other materials provided with the distribution.
3. The name of the author may not be used to endorse or promote products
   derived from this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE AUTHOR ''AS IS'' AND ANY EXPRESS OR IMPLIED
WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF
MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO
EVENT SHALL THE AUTHOR BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL,
EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO,
PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS;
OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER
IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE)
ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
POSSIBILITY OF SUCH DAMAGE.
```

## LibVLCSharp

MagPlaySID uses LibVLCSharp 3.10.2 (https://code.videolan.org/videolan/LibVLCSharp), by VideoLAN and
its contributors, to play films through VLC's engine. It is included in the MagPlaySID executable,
under the GNU Lesser General Public License, version 2.1 or later
(https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html); its source is at the address above.

## Downloaded only for the DJ voice

None of the following comes with MagPlaySID. They are downloaded when the user switches the DJ voice
on (Menu > DJ voice), each checked against a SHA-256 checksum kept in `src/MagPlaySID/Dj/VoiceFiles.cs`,
into the folder `Voice` beside MagPlaySID's settings, together with their licence texts
(`src/MagPlaySID/Dj/Licences`) and the voice's model card. They run in a process of their own -
MagPlaySID started again with `--voice` - and are loaded by MagPlaySID's own declarations of their C
functions; no code of theirs is built into MagPlaySID.

- **sherpa-onnx 2.0.3** (https://github.com/k2-fsa/sherpa-onnx), the speech synthesis library, by
  Xiaomi Corporation and the Next-gen Kaldi team - Apache License 2.0. From the NuGet package
  `org.k2fsa.sherpa.onnx.runtime.<platform>`.
- **ONNX Runtime 1.28** (https://github.com/microsoft/onnxruntime), by Microsoft Corporation - MIT
  License. In the same package.
- **piper-phonemize 1.6.1** (https://github.com/csukuangfj/piper-phonemize), with **espeak-ng**
  (https://github.com/espeak-ng/espeak-ng) built in, which turn English text into phonemes - GNU
  General Public License, version 3 or later. From the NuGet package
  `com.github.csukuangfj.piper.phonemize.runtime.<platform>`.
- **Piper's en_US-ljspeech-medium voice** (https://huggingface.co/rhasspy/piper-voices), trained by
  Bryce Beattie for Piper (https://github.com/rhasspy/piper, MIT License) from the LJ Speech dataset
  (https://keithito.com/LJ-Speech-Dataset/), which is in the public domain; as packed by sherpa-onnx
  (`vits-piper-en_US-ljspeech-medium.tar.bz2`, with espeak-ng's data, GPL version 3 or later).
- **Kokoro-82M v1.0** (https://huggingface.co/hexgrad/Kokoro-82M), by hexgrad - Apache License 2.0 -
  whose English speakers are the DJ's other voices (Menu > DJ voice > Voice). Downloaded only when one
  of them is first chosen, as packed by sherpa-onnx (`kokoro-int8-multi-lang-v1_0.tar.bz2`: the model
  in 8 bits, with espeak-ng's data, GPL version 3 or later), into the folder `VoiceKokoro` with its
  licence; its Chinese files are not kept.

## Downloaded only for films

VLC's engine does not come with MagPlaySID. It is downloaded the first time a film is played, checked
against a SHA-256 checksum kept in `src/MagPlaySID/Video/VideoFiles.cs`, into the folder `Video`
beside MagPlaySID's settings, with a note of its licence; MagPlaySID loads it through LibVLCSharp.

- **libVLC 3.0** (https://www.videolan.org/vlc/libvlc.html), by VideoLAN and the VLC authors - GNU
  Lesser General Public License, version 2.1 or later; some of its plug-ins are under the GNU General
  Public License, version 2 or later. VideoLAN's own builds, from the NuGet packages
  `VideoLAN.LibVLC.Windows` 3.0.24 and `VideoLAN.LibVLC.Mac` 3.1.3.2; on Linux the system's own
  libVLC is used. Its source is at https://code.videolan.org/videolan/vlc.
