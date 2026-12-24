# Third-party notices

## Bundled horn sounds

All three built-in horn recordings are from Mixkit and are used under the
[Mixkit Sound Effects Free License](https://mixkit.co/license/#sfxFree).

| Option | Recording | Source page | Bundled file |
| --- | --- | --- | --- |
| Air horn | **Truck horn** (ID 720) | https://mixkit.co/free-sound-effects/horn/ | `Assets/horn-air.mp3` |
| Buzzer | **Basketball buzzer** (ID 1647) | https://mixkit.co/free-sound-effects/buzzer/ | `Assets/horn-buzzer.mp3` |
| Siren | **Siren tone** (ID 1649) | https://mixkit.co/free-sound-effects/siren/ | `Assets/horn-siren.mp3` |

The local synthesizer remains as a fallback if an embedded recording cannot be loaded.

## Grass Valley K-Frame protocol reference

The Grass Valley K-Frame / X-Frame / XP-Frame CPL connection uses protocol details
from the Bitfocus Companion module
[companion-module-grassvalley-kframe](https://github.com/bitfocus/companion-module-grassvalley-kframe),
used under the [MIT License](https://github.com/bitfocus/companion-module-grassvalley-kframe/blob/main/LICENSE).
Copyright (c) 2022 Bitfocus AS - Open Source. Copyright (c) 2024-2026 Brad Shaffer (@orthicon).
No source code from that project is bundled in ScorePlus.

## FFmpeg

ScorePlus can use [FFmpeg](https://ffmpeg.org/) for provider streaming, annotated
burn-in export and cutup video publishing. FFmpeg is not bundled in the ScorePlus
package. When no FFmpeg is found, Stream Studio can download a static Windows build
from [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds) (the win64 GPL
build) into `%LOCALAPPDATA%\ScorePlus\tools`. FFmpeg is licensed under the
[GPL/LGPL](https://ffmpeg.org/legal.html), depending on the build; the downloaded
GPL build keeps its own license and source offer. The build scripts in
BtbN/FFmpeg-Builds are available under the MIT License.

## NuGet packages and runtime libraries

ScorePlus uses these packages and runtime libraries. Their transitive dependencies
are distributed under the same or compatible open-source licenses.

| Package or library | Version | Copyright | License |
| --- | --- | --- | --- |
| Microsoft.Web.WebView2 | 1.0.4314.35 | Copyright (C) Microsoft Corporation | BSD-3-Clause-style Microsoft license, https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4314.35/License. The WebView2 Runtime is a separate Microsoft Edge component installed on the machine. |
| NAudio | 3.3.0 | Copyright 2008-2026 Mark Heath | MIT, https://github.com/naudio/NAudio/blob/main/LICENSE |
| OpenCvSharp4 | 4.13.0.20260627 | Copyright Shimatani and contributors | Apache-2.0, https://github.com/shimat/opencvsharp/blob/main/LICENSE |
| OpenCvSharp4.runtime.win | 4.13.0.20260627 | Copyright Shimatani and contributors; includes OpenCV | Apache-2.0 (OpenCvSharp) and Apache-2.0 (OpenCV, https://opencv.org/license/), https://github.com/shimat/opencvsharp/blob/main/LICENSE |
| System.IO.Ports | 10.0.14 | Copyright (c) .NET Foundation and Contributors | MIT, https://github.com/dotnet/runtime/blob/main/LICENSE.TXT |
| .NET and WPF runtime | 10.0 | Copyright (c) .NET Foundation and Contributors | MIT, https://github.com/dotnet/runtime/blob/main/LICENSE.TXT |

MIT License text (for NAudio, System.IO.Ports and .NET/WPF):

```text
Permission is hereby granted, free of charge, to any person obtaining a copy of this
software and associated documentation files (the "Software"), to deal in the
Software without restriction, including without limitation the rights to use, copy,
modify, merge, publish, distribute, sublicense, and/or sell copies of the Software,
and to permit persons to whom the Software is furnished to do so, subject to the
following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS
FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN
AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

Microsoft.Web.WebView2 license text:

```text
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright notice, this
  list of conditions and the following disclaimer.
* Redistributions in binary form must reproduce the above copyright notice, this
  list of conditions and the following disclaimer in the documentation and/or other
  materials provided with the distribution.
* The name of Microsoft Corporation, or the names of its contributors may not be
  used to endorse or promote products derived from this software without specific
  prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS
OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN
IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```
