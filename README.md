## What is DTXManiaNX?
DTXManiaNX is a program that replicates gameplay from Konami's music video game, Gitadora - Drummania/GuitarFreaks. This project was forked from the DTXManiaXG verK SVN repository. It processes DTX files (including older formats such as BMS/BME or GDA/G2D) and allows playing of custom created charts with a use of a game, keyboard or MIDI controller.

For more information regarding creation of DTX files and its data formats, do visit the original [DTXMania Wiki](https://osdn.net/projects/dtxmania/wiki/DTX%20data%20format). Various video tutorials are available from [APPROVED DTX Gaming's YouTube page](https://youtu.be/9GlSk62pgGw) or [
Furukon Rhythm Gaming's YouTube page](https://www.youtube.com/playlist?list=PLj22ny7-DS2V-l0pWLhp8cLRYLF3jskCs).

## Features added in this fork

* **Per-song BGM volume.** Each chart stores its own BGM level (`SongVolume=` in `score.ini`, 0–100, default 100) next to the existing timing settings. The value is applied when the song starts and can be changed while playing with `Ctrl`+`Shift`+`Left`/`Right` in 5% steps; a short toast shows the new level. Only the BGM channel is affected, so drum and guitar hits stay at full level and the level is never boosted above 100%.

* **UTF-8 charts without conversion.** Game data was always read as Shift-JIS, so UTF-8 charts showed mojibake and `#WAV` names containing non-ASCII characters could not be resolved. Charts (`.dtx` / `.gda` / `.bms`), `box.def`, `set.def`, `score.ini` (read only) and the skin script `Script\difficult.dtxs` are now decoded by checking the BOM first, then whether the bytes are valid UTF-8, and finally falling back to CP932 — so existing Shift-JIS data behaves exactly as before.

* **Level 1–2 collection.** The song list starts with a `Lv.1-2` box that gathers every chart whose drums level is 1 or 2 (120 songs in a 965-chart library). It is a virtual list built at scan time; no files are moved or copied, and the normal folder tree is unchanged.

* **Artist / comment font from the config.** The artist name and song comment used a hard-coded font; they now follow `SelectListFontName` in `Config.ini`, falling back to Yu Gothic when the configured family is not installed.

* **Jackets keep their aspect ratio.** Non-square jacket images (`#PREIMAGE`) are centre-cropped to fill their square frames — the song list thumbnails, the large jacket panel, the loading screen and the play-field panel — instead of being stretched to fit.

* **Automatic updates from GitHub Releases.** `DTXManiaNXUpdater.exe` sitting next to the game asks GitHub for the newest release each launch (throttled to once per 6 hours) and replaces `DTXManiaNX.exe` under the running process by renaming it first — the current session keeps playing and the next launch is the new build. `DTXManiaNXUpdater.exe --check` prints the channel state, `--apply` installs immediately, and `DTXNX_NO_UPDATE=1` turns the start-up check off. The version in the window title is read from the assembly, so it always matches the release that is actually running.

## Original and Ongoing Forks
* [DTXMania](https://osdn.net/projects/dtxmania) (yyagi)

https://osdn.net/projects/dtxmania

* [DTXMania2](https://dtxmania.net) ([ＦＲＯＭ](https://github.com/DTXMania))

https://dtxmania.net

* [DTXMania AL](http://senamih.com/dtxal) (Sena)

http://senamih.com/dtxal

* [DTXManiaXG verK](https://osdn.net/projects/dtxmaniaxg-verk) ([kairera0467](https://github.com/kairera0467))

https://osdn.net/projects/dtxmaniaxg-verk

## Installation
1. Download the [latest release](https://github.com/limyz/DTXmaniaXG/releases) of DTXMania and extract it to a location of your choice

2. Download and install the [.NET Framework 4.7.1](https://dotnet.microsoft.com/download/dotnet-framework/net471) (if prompted)

3. Download and install the [DirectX End-User Runtime (DirectX v9.0c)](https://www.microsoft.com/en-us/download/details.aspx?displaylang=en&id=35)

## Community Support
For additional help or support, ask away in DTXMania on Discord! 
[https://discord.gg/ST5MWHe](https://discord.gg/ST5MWHe)

## Development status
Activity on the upstream repository has slowed down considerably, so current development is happening here in this fork. The fork follows `upstream/master` and keeps its changes as ordinary commits on top of it — no rewritten history — so this work can be merged back into the main repository at any time.

