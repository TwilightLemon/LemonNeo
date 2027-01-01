# BASS third-party binaries

The built-in audio engine contains the following third-party binaries:

- BASS_FX by Arthur Aminov (JOBnik!), including SoundTouch by Olli Parviainen, for tempo and equalization on Windows, Linux, and macOS
- Bass.Net.dll 2.4.14.1
- [BASSenc 2.4.17 and BASSenc_FLAC 2.4.5](https://www.un4seen.com/bass.html)
  for Windows, macOS and Linux, copyright Un4seen Developments Ltd.
  BASSenc_FLAC uses libFLAC 1.5.0 (see below).
- bass.dll 2.4.16.7 for Windows x64 and x86
- bassflac.dll 2.4.5 for Windows x64 and x86
- BASSmix 2.4.13.1 for Windows x64 and x86, macOS x64 and ARM64, and Linux x64, x86, ARM hard-float and ARM64
- basswasapi.dll 2.4.4.1 for Windows x64 and x86
- bassasio.dll 1.4.3 for Windows x64 and x86
- libbass.so and libbassflac.so for Linux x64, x86, ARM hard-float, and ARM64
- universal libbass.dylib and libbassflac.dylib for macOS x64 and ARM64

These binaries are distributed with LemonNeo and are subject to their respective
licenses. [BASS](https://www.un4seen.com/bass.html),
[BASSmix](https://www.un4seen.com/doc/bassmix/BASS_Mixer_StreamCreate.html),
[BASSASIO](https://www.un4seen.com/doc/bassasio/bassasio.html),
[BASS.NET](https://www.radio42.com/bass/bassnet.html)

## libFLAC

~~~text
Copyright (C) 2000-2009  Josh Coalson
Copyright (C) 2011-2025  Xiph.Org Foundation

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions
are met:

- Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.

- Redistributions in binary form must reproduce the above copyright
notice, this list of conditions and the following disclaimer in the
documentation and/or other materials provided with the distribution.

- Neither the name of the Xiph.Org Foundation nor the names of its
contributors may be used to endorse or promote products derived from
this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
``AS IS'' AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED.  IN NO EVENT SHALL THE FOUNDATION OR
CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL,
EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO,
PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR
PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF
LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
~~~
