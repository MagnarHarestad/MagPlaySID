MagPlaySID's DJ voice
=====================

These files were downloaded by MagPlaySID when its DJ voice was switched on. They are not part of
MagPlaySID itself; each is used under its own licence, the texts of which are in this folder.

engine/
  sherpa-onnx 2.0.3 - the speech synthesis library (sherpa-onnx-c-api)
    https://github.com/k2-fsa/sherpa-onnx - Apache License 2.0 (sherpa-onnx-LICENSE.txt)
    from the NuGet package org.k2fsa.sherpa.onnx.runtime.<platform> 2.0.3
  ONNX Runtime 1.28 - runs the voice model (onnxruntime)
    https://github.com/microsoft/onnxruntime - MIT License (onnxruntime-LICENSE.txt)
    from the same NuGet package
  piper-phonemize 1.6.1 - turns English text into phonemes (piper_phonemize_core), with espeak-ng
    built in
    https://github.com/csukuangfj/piper-phonemize - GNU General Public License version 3 or later
    https://github.com/espeak-ng/espeak-ng - GNU General Public License version 3 or later
    (GPL-3.0.txt); the source code is at those addresses
    from the NuGet package com.github.csukuangfj.piper.phonemize.runtime.<platform> 1.6.1

voice/
  Piper's en_US-ljspeech-medium voice, as packed by sherpa-onnx
    https://huggingface.co/rhasspy/piper-voices/tree/main/en/en_US/ljspeech/medium
    https://github.com/k2-fsa/sherpa-onnx/releases/tag/tts-models
    (vits-piper-en_US-ljspeech-medium.tar.bz2)
    Trained by Bryce Beattie from the LJ Speech dataset, which is in the public domain - see
    voice/MODEL_CARD. The voice's espeak-ng-data is espeak-ng's, under the GPL version 3 or later.
