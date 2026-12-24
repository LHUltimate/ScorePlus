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
