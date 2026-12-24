# Jellyfin Pre-Transcode

[![Release](https://img.shields.io/github/v/release/Andrei-Home/jellyfin-plugin-pre-transcode-vaapi?style=flat-square&color=00A4DC&label=release)](https://github.com/Andrei-Home/jellyfin-plugin-pre-transcode-vaapi/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/Andrei-Home/jellyfin-plugin-pre-transcode-vaapi/total?style=flat-square&color=00A4DC&label=downloads)](https://github.com/Andrei-Home/jellyfin-plugin-pre-transcode-vaapi/releases)
[![Jellyfin](https://img.shields.io/badge/Jellyfin-12.x-00A4DC?style=flat-square&logo=jellyfin&logoColor=white)](https://jellyfin.org)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com)
[![License](https://img.shields.io/badge/license-GPLv3-blue?style=flat-square)](LICENSE)

**Transcode it once, in the background, instead of every time somebody presses play.**

Pre-Transcode converts your library to a compatibility baseline you define, so Jellyfin stops
live-transcoding the same files over and over. Nothing is hardcoded — the codec, encoder,
container, preset and tone-map dropdowns are built by probing your server's own `ffmpeg`, so
whatever your build supports is what you can pick.

![The plugin's settings page in the Jellyfin dashboard](/docs/image.png)

### Install

In Jellyfin: **Dashboard → Plugins → Repositories → +**, add this URL, then install
**Pre-Transcode** from the catalogue and restart:

```
https://raw.githubusercontent.com/Andrei-Home/jellyfin-plugin-pre-transcode-vaapi/main/manifest.json
```

The repository offers **1.0.0.4** for Jellyfin 12.x and retains **0.10.2.0** for Jellyfin 10.11.

> **Read this first.** Test on a copy of your media, and start with the default **Separate
> directory** output policy, which never touches your originals. The **Replace in place** policy
> deletes the source after the new file is verified.

## Why?

Jellyfin's built-in transcoding is **live** and **per-session**: it happens while you watch,
uses CPU/GPU for the duration of playback, and the result is thrown away afterward. If ten
people play the same incompatible 4K HEVC HDR file, the server transcodes it ten times.

Pre-Transcode does the work **once, ahead of time**, and stores the compatible result. You
trade a one-off background encode (when a file is added, or on a schedule) for never having
to live-transcode that file again.

## Features

- **Fully dynamic, nothing hardcoded.** Target video/audio codec, encoder implementation
  (software or hardware), container, resolution policy, quality mode (CRF *or* bitrate),
  encoder preset, audio downmix and HDR tone-mapping — all admin-configurable, with dropdowns
  populated from what your ffmpeg actually supports (`-codecs`, `-muxers`, per-encoder presets,
  the `tonemap` filter).
- **Reusable encoding profiles** and **editable resolution presets**.
- **Keeps bit depth where it matters.** A 10-bit source is no longer flattened to 8-bit by default: the
  chosen encoder is asked which pixel formats it accepts (they differ — `yuv420p10le` for libx265,
  `p010le` for the NVENC/QSV/AMF families, none at all for `h264_qsv`) and 10-bit is kept for HEVC/AV1/VP9
  targets and for HDR that isn't being tone-mapped. H.264 still gets 8-bit, because its 10-bit profile
  isn't hardware-decodable on most clients. Overridable per profile.
- **Hardware decoding, separately from hardware encoding.** Point `-hwaccel` at your GPU so the *source*
  is decoded there instead of on the CPU — worth a lot on 4K HEVC, where decoding is a large share of the
  work, and useful even when you encode in software. The dropdown lists what your ffmpeg reports
  (`-hwaccels`). Off by default: the list says what the binary was *built* with, not that this machine has
  the device. For non-VAAPI setups (or whenever software filters such as HDR tone-mapping are needed),
  decoded frames are copied back to system memory so resolution caps and tone-mapping compose cleanly.
- **VAAPI hardware acceleration support (including zero-copy GPU transcoding).** When using VAAPI encoders
  (such as `hevc_vaapi` or `h264_vaapi`), the plugin automatically attaches `-vaapi_device` (configured in
  General settings, defaulting to `/dev/dri/renderD128`) and configures the VAAPI filter pipeline (`nv12`
  or `p010le` to preserve 10-bit depth) out of the box. When **Hardware decoding** is also set to `vaapi`,
  decoded surfaces stay in GPU memory (`-hwaccel_output_format vaapi` with `scale_vaapi` passthrough or GPU
  scaling) to avoid the GPU-to-RAM-to-GPU round-trip — automatically uploading from CPU if a stream falls
  back to software decode, and dropping back to system-memory frames only when software filters (HDR
  tone-mapping, custom `-vf`), rotation, container cropping, or odd source dimensions require them.
- **A rules engine** that decides *when* a file should be queued: combinable conditions
  (video codec, resolution, bitrate, HDR/Dolby Vision, audio codec/channels, container, …) with
  AND/OR inside a rule and OR across rules.
- **Per-library overrides** — Movies, TV and Home Videos can each use a different profile and rules.
- **A persistent job queue** that survives restarts, deduplicates, and supports cancel / requeue /
  pause from a live status page with progress bars.
- **A daily processing window.** Set "start processing at" and "pause processing at" in 30-minute steps
  (server local time, over-midnight windows like 22:00–06:00 included). Outside the window nothing new is
  claimed and a running encode is **frozen where it is** at the OS level — no CPU, no lost progress — so a
  file that arrives at 19:00 waits in the queue instead of encoding while you are watching. Items keep
  being evaluated and queued throughout; the control center says which window is holding them, and
  *Resume queue* is an explicit "run now" that lasts until the window's next edge.
- **Queue one item by name *or* file name.** The single-item search matches every word you type against
  both the item's label and its full path, so a show name, an `S03E06`, a `1080p` or a release-group tag
  finds the file — including a series name that appears in no episode title.
- **Safety first.** Each encode is written to a temp file and **verified** (non-empty,
  ffprobe-parseable, duration within tolerance) before any output policy is applied. The default
  policy never modifies your originals. Files still being written (active downloads) are skipped.
- **Keeps every track.** All audio tracks (every language) are carried across — a track already in the
  target codec is copied verbatim (no quality loss) **when the output container can store it**, the rest
  are re-encoded, and each is downmixed only if it individually exceeds the channel cap. A codec the
  container has no tag for (TrueHD into mp4; anything but Opus/Vorbis into webm) is re-encoded rather than
  copied, because a muxer handed one rejects the output header and fails the whole job. For a **Matroska
  (mkv)** output, all subtitle tracks and embedded fonts (for ASS/SSA) are copied losslessly too.
  *(MP4/MOV can only hold `mov_text`, so choose an mkv container in your profile if you want subtitles
  preserved.)*
- **Idempotent.** Files already compliant with the target profile are detected and skipped cheaply.
  That check compares codec, container, resolution, audio and HDR — **not** file size or bitrate — so a
  profile built to *shrink* material that already carries the target codec should switch off
  **"Skip files already matching this profile"**, or its trigger rules will match and then be vetoed.
- **Explains itself.** Turn on **"Explain every decision in the log"** and each item logs what ffprobe
  found, every rule condition with the value it was compared against and whether it passed, and the
  reason anything was skipped.
- **Feeds itself.** A post-scan hook and an item-added monitor queue new items automatically (opt-in).
  A freshly-added file that is still inside its stability window (an in-progress copy/download) is
  **deferred and re-checked until it settles** rather than skipped, so a new movie is picked up shortly
  after it lands instead of waiting for the next sweep. A **"Pre-Transcode: sweep library"** scheduled
  task (daily by default) re-checks everything as a backstop.

## How it differs from Tdarr / Unmanic

Tdarr and Unmanic are excellent, mature, standalone tools and for large or complex libraries
they are probably still the better choice. Pre-Transcode is deliberately narrower:

| | Pre-Transcode | Tdarr | Unmanic |
|---|---|---|---|
| Runs as | A Jellyfin **plugin** (no extra container) | Separate server + node containers | Separate container |
| Config lives in | Jellyfin dashboard | Its own web UI | Its own web UI |
| Library awareness | Native — reads Jellyfin libraries & items directly | Watches folders | Watches folders |
| Multi-node / clustering | No (single server) | Yes | No |
| Plugin/flow ecosystem | No — a focused rules engine | Large plugin/flow marketplace | Plugin system |
| Best for | "I just want my Jellyfin files pre-made compatible, configured in one place" | Large libraries, distributed encoding, complex flows | Home users wanting a standalone watcher |

**Honest tradeoffs:** Pre-Transcode runs inside the Jellyfin server process, so a heavy encode
competes with your server for CPU. A default concurrency of 1 holds that to one encode at a time,
the queue can be paused and resumed, and a **daily processing window** keeps the work off the hours
you actually use the machine. It has no distributed encoding and a smaller feature surface than Tdarr. If
you already run Tdarr/Unmanic happily, you don't need this. Its value is being **Jellyfin-native**:
no extra containers, library-aware rules, and everything configured from the Jellyfin dashboard.

## Requirements

- Jellyfin **12.x** (this build targets `net10.0` / `targetAbi 12.0.0.0`). Built against the 12.0
  packages, so it installs on 12.0 and later 12.x releases. **Still on 10.11?** The manifest keeps
  0.10.2.0, the latest 10.11-compatible build — a 12.x build cannot load on 10.11 and vice versa.
- An `ffmpeg`/`ffprobe` binary available to the server. The official and linuxserver.io images
  bundle `jellyfin-ffmpeg`; the plugin uses the encoder path Jellyfin is configured with (and
  derives `ffprobe` from it when the server doesn't report one).

## Installing

### Option A — plugin repository (recommended)

The three steps at the top of this page. Installing from the repository rather than side-loading
also lets Jellyfin show the plugin's details and offer updates.

### Option B — manual

Download and extract the package for your Jellyfin version:

- [Jellyfin 12.x — pre-transcode-1.0.0.4.zip](https://github.com/Andrei-Home/jellyfin-plugin-pre-transcode-vaapi/releases/download/v1.0.0.4/pre-transcode-1.0.0.4.zip)
- [Jellyfin 10.11 — pre-transcode-0.10.2.0.zip](https://github.com/mugurc/jellyfin-plugin-pre-transcode/releases/download/v0.10.2.0/pre-transcode-0.10.2.0.zip)

Extract the DLL and `meta.json` into a version-named subfolder of Jellyfin's **plugins** directory,
using the version that matches the package:

- **Windows 12.x**: `C:\ProgramData\Jellyfin\Server\plugins\Pre-Transcode_1.0.0.4\`
- **Windows 10.11**: `C:\ProgramData\Jellyfin\Server\plugins\Pre-Transcode_0.10.2.0\`
- **linuxserver.io Docker**: `/config/data/plugins/Pre-Transcode_<version>/` inside the container.

For Docker, download the Jellyfin 12 package and run this from the directory containing the zip:

  ```bash
  CID=jellyfin       # your container name (docker ps)
  VER=1.0.0.4
  mkdir -p "Pre-Transcode_$VER"
  unzip "pre-transcode-$VER.zip" -d "Pre-Transcode_$VER"
  docker exec "$CID" mkdir -p "/config/data/plugins/Pre-Transcode_$VER"
  docker cp "Pre-Transcode_$VER/." "$CID":"/config/data/plugins/Pre-Transcode_$VER/"
  docker restart "$CID"
  ```

Restart Jellyfin, then open **Dashboard → Plugins → Pre-Transcode**.

**When upgrading manually:** stop Jellyfin and remove the previous Pre-Transcode DLL from the
plugin install directory before copying in the new package. Keep only the DLL shipped in the
selected package and its `meta.json`; loading both `Jellyfin.Plugin.PreTranscode.dll` and
`Jellyfin.Plugin.PreTranscode-vaapi.dll` causes a configuration type collision and prevents startup.
Do not delete the separate plugin configuration/data directory.

## Configuration

All settings live on the plugin's page (**Dashboard → Plugins → Pre-Transcode**):

- **General** — master enable switch, "queue new items automatically after a scan", max concurrent
  jobs (default 1), **hardware decoding** (off by default; see below), **VAAPI device path** (device
  node used by VAAPI encoders, defaults to `/dev/dri/renderD128`), the file-stability window (seconds
  a file must be untouched before it is eligible, to avoid grabbing active downloads), how many finished
  jobs to keep (0 = all), and **"Explain every decision in the log"** (see *Why isn't my rule firing?*
  below). Pausing the queue is remembered across restarts.

  **VAAPI device path** is used whenever an encoding profile selects a VAAPI video encoder (such as
  `hevc_vaapi` or `h264_vaapi`). It points ffmpeg to your GPU render node (`-vaapi_device <path>`,
  default `/dev/dri/renderD128`). For containerized setups (e.g. Docker), ensure this device node is passed
  through to the container (e.g. `--device /dev/dri/renderD128:/dev/dri/renderD128`).

  **Hardware decoding** is a server-wide setting, not a per-profile one: it describes the machine, so the
  same GPU decodes the source whichever profile encodes it. Try one job before leaving it on — a method
  your ffmpeg lists but the host cannot open (a cuda-enabled build on a box with no NVIDIA card) makes
  every job fail, with the ffmpeg error visible on the queue page.
- **Processing schedule** — optionally confine transcoding to one daily window: *start processing at*
  and *pause processing at*, in 30-minute steps, in the **server's** local time. A stop earlier than the
  start is an over-midnight window (22:00 → 06:00); equal times mean "all day". Outside the window
  nothing new is claimed and any running encode is suspended at the OS level until the window opens
  again, while evaluation and queueing carry on as normal. *Resume queue* on the control center still
  works outside the window — it asks for confirmation and then runs until the window's next edge.
- **Encoding profiles** — one or more named profiles. Each defines the target video codec + encoder,
  quality (CRF/QP *or* target/max bitrate), preset, resolution policy (unchanged / cap width / cap
  height / cap longest edge / match a preset), audio codec + encoder + bitrate + downmix policy,
  HDR tone-mapping (on/off + algorithm), container, optional title/date/comment/genre/artist/album
  metadata overrides, and the **output handling policy**.
- **Resolution presets** — editable named resolutions (2160p/1080p/720p/480p seeded).
- **Global trigger rules** — an item is queued when **any enabled rule** matches. Within a rule,
  conditions are combined by **AND** or **OR**.
- **Per-library overrides** — assign a specific profile and/or rule set to individual libraries.

### File metadata tags

Source-wide metadata and chapters are carried into the output by default. Each encoding profile can
override common global tags (title, date/year, comment, genre, artist and album); blank fields leave
the source tag unchanged. Audio and subtitle track labels/language and supported disposition flags
are carried with mapped streams where FFmpeg and the selected output container support them. MP4
cannot represent every Matroska tag or track property, so some MKV-only metadata may not survive an
MP4 conversion. MP4 may expose a track title as a `name`/handler label rather than a `title` tag.

### Output handling policies

- **Separate directory** *(default, safest)* — writes the result to a chosen output directory (or
  alongside the source with a suffix), leaving originals untouched.
- **Replace in place** — after verification, replaces the original (deleting it if the container/
  extension changed). Reclaims space, irreversible. When the container change renames the file
  (`Movie.mp4` → `Movie.mkv`), the plugin **repoints the Jellyfin item at the new path** and queues a
  re-probe, so the item plays immediately instead of failing with a file-not-found error until the next
  library scan. Note that Jellyfin derives an item's id from its path, so its next full scan still
  re-creates the renamed item — keeping the container unchanged avoids that.
- **Add as alternate version** — writes a companion file next to the original and then **registers it
  as a Jellyfin alternate version** the same way the dashboard's *Merge Versions* does: a database link
  (the source stays the primary version), **not** a filename convention — so your original file keeps
  its name and the two show up as one movie with a version selector. It waits for a library scan to
  index the new file (nudging one if needed), so registration completes shortly after the encode.
  *Best-effort:* if the item cannot be indexed/linked, the companion file is still on disk and can be
  merged manually.

## Usage

1. Configure a profile and at least one **enabled** rule (nothing is processed until a rule is on).
2. Queue work either by enabling **"queue new items automatically"** (post-scan hook + item-added
   monitor) or by running the **Pre-Transcode: sweep library** task (Dashboard → Scheduled Tasks,
   run now or on its daily schedule).
3. Watch progress on the plugin's **Control center** page (Dashboard sidebar → *Pre-Transcode*): the
   queue counts, what is encoding right now with its progress and ETA, the next few jobs, the last few
   that finished, plus the sweep / pause / cancel-all / clear-finished controls and the single-item
   search (which matches your words against both the item's label and its file path). When a processing
   window is holding the queue, the summary line says so and names the time it resumes.
4. **Open full queue** and **Open full history** lead to the job list, which is paged, searchable and
   filtered — the control center never loads more than a screenful, so a library that produces tens of
   thousands of jobs no longer means a page hundreds of screens long.

### Optional: Show transcoding progress on the Jellyfin Web home page

Jellyfin's plugin API only allows pages inside the **Admin Dashboard** — it has no native hook for
adding widgets to the user-facing home page, and native client apps (Android TV, Roku, Swiftfin, etc.)
render their own UIs.

For **Jellyfin Web**, you can display a live progress banner at the top of the home page by polling
the plugin's `PreTranscode/Queue/Overview` endpoint with the community **JavaScript Injector** plugin
(or a custom `<script>` loaded in Jellyfin Web's `index.html`):

```javascript
(function () {
    var BANNER_ID = 'pretranscode-home-banner';
    var POLL_MS = 3000;

    function ensureBanner() {
        var home = document.querySelector('#indexPage:not(.hide) .homeSectionsContainer');
        if (!home) return null;
        var el = document.getElementById(BANNER_ID);
        if (!el) {
            el = document.createElement('div');
            el.id = BANNER_ID;
            el.style.cssText = 'margin:0 3.3% 1.2em;padding:0.8em 1em;border-radius:6px;background:rgba(255,255,255,0.06);display:none;';
            home.parentNode.insertBefore(el, home);
        }
        return el;
    }

    function poll() {
        if (!window.ApiClient || !ApiClient.isLoggedIn()) return;
        var homeVisible = document.querySelector('#indexPage:not(.hide)');
        if (!homeVisible) return;

        ApiClient.ajax({
            type: 'GET',
            url: ApiClient.getUrl('PreTranscode/Queue/Overview', { upNext: 0, recent: 0 }),
            dataType: 'json'
        }).then(function (data) {
            var banner = ensureBanner();
            if (!banner) return;

            var jobs = data && data.ProcessingJobs || [];
            if (!jobs.length && !(data && data.Pending > 0)) {
                banner.style.display = 'none';
                return;
            }

            banner.style.display = 'block';
            banner.textContent = '';

            jobs.forEach(function (job) {
                var pct = Math.max(0, Math.min(100, Number(job.Progress) || 0)).toFixed(1);
                var row = document.createElement('div');
                row.style.marginBottom = '0.4em';

                var label = document.createElement('div');
                label.style.cssText = 'display:flex;justify-content:space-between;font-size:0.9em;margin-bottom:0.25em;';
                var title = document.createElement('span');
                title.textContent = 'Pre-Transcoding: ' + (job.DisplayName || 'Item') +
                    (data.Pending > 0 ? ' (+' + data.Pending + ' queued)' : '');
                var right = document.createElement('span');
                right.textContent = (job.StatusDetail ? job.StatusDetail + ' · ' : '') + pct + '%';
                label.appendChild(title);
                label.appendChild(right);

                var track = document.createElement('div');
                track.style.cssText = 'height:4px;background:rgba(255,255,255,0.15);border-radius:2px;overflow:hidden;';
                var fill = document.createElement('div');
                fill.style.cssText = 'height:100%;background:#00a4dc;transition:width 0.4s;width:' + pct + '%;';
                track.appendChild(fill);

                row.appendChild(label);
                row.appendChild(track);
                banner.appendChild(row);
            });

            if (!jobs.length && data.Pending > 0) {
                banner.textContent = 'Pre-Transcode: ' + data.Pending + ' item(s) queued' +
                    (data.IsPaused ? ' (paused)' : '');
            }
        }).catch(function () {
            // Non-admin users receive 403 Forbidden; hide silently.
        });
    }

    setInterval(poll, POLL_MS);
    document.addEventListener('viewshow', poll);
})();
```

> **Note:** Because the `/PreTranscode/*` API requires administrator privileges (`RequiresElevation`),
> only Jellyfin administrators will see the home-page banner; standard users will not see it.

### Why isn't my rule firing?

Switch on **"Explain every decision in the log"** (General) and run a sweep. Every item then logs the
probed facts, each condition with the value it was compared against, and the reason it was skipped:

```
Pre-Transcode evaluation of /media/Movie.mkv:
  video=hevc 1920x1080 @ unknown (probe reported none) kbps, fps=23.976, audio=aac/2ch,
  container=matroska,webm, duration=118 min, size=4021 MB, hdr=false, dolbyvision=false
  rule 'h265 too big (2hr)' (match ALL) => MATCH
      VideoCodec In 'HEVC' | actual: hevc => PASS
      VideoDurationMinutes GreaterThanOrEqual '100' | actual: 118 => PASS
      FileSizeMb GreaterThanOrEqual '950' | actual: 4021 => PASS
  verdict: at least one rule matched
```

Turn it off again afterwards — it writes a block per library item.

Two traps worth knowing about, both of which this log makes visible:

- **A matched rule can still be vetoed.** If the log says *"a rule matched, but the file is already
  compliant"*, the target profile would change nothing it compares — codec, container, resolution,
  bit depth and chroma, audio, HDR. **File size and bitrate are not compared.** A profile that exists to
  shrink material already in the target codec must therefore switch off **"Skip files already matching
  this profile"**.
- **Container and audio conditions ask about the file, not one string.** `Container` is decided by the
  file's extension: `mkv` matches `.mkv`, `mov` matches `.mov`, and `matroska` covers both `.mkv` and
  `.webm`. ffprobe reports one name for several containers (`mov,mp4,m4a,3gp,3g2,mj2` for both `.mov` and
  `.mp4`, `matroska,webm` for both `.mkv` and `.webm`), so before 0.11.1 `Container Equals mov` matched
  every mp4 and `mkv` matched every webm. Other names fall back to what ffprobe reports (`mpegts` still
  finds `.ts`). `AudioCodec` and `AudioChannels` are
  answered over **every** audio track: a positive operator means "some track is like this", a negating
  one means "no track is". They used to see only the first track, so a remux whose commentary is muxed
  ahead of the main audio was never queued.
- **An unknown value fails every operator.** A numeric condition whose value the probe could not
  determine is reported as `unknown (probe reported none)` and fails for *any* operator — it is not a
  threshold miss. Matroska, for instance, carries no per-stream video bitrate, so `VideoBitrateKbps`
  conditions cannot be used on mkv sources.

## Building

Requires the **.NET 10 SDK**.

```bash
dotnet build --configuration Release
dotnet test   --configuration Release   # unit + integration tests
```

The plugin DLL is produced at
`Jellyfin.Plugin.PreTranscode-vaapi/bin/Release/net10.0/Jellyfin.Plugin.PreTranscode-vaapi.dll`.

To produce an installable, checksummed ZIP package, run:

On Windows (PowerShell):

```powershell
./build-plugin.ps1 -Version 1.0.0.4
```

On Linux or macOS:

```bash
./build-release.sh 1.0.0.4
```

Both produce the package under `artifacts/`, create the matching `meta.json`, print the MD5 checksum,
and refuse to overwrite an existing archive.

## What's next

Nothing here is promised and the order is not fixed. Each item is a problem the plugin does **not**
solve today; if one of them is the one costing you time, say so in an issue — that is what moves it up.

- **Hardware decoding fails every job instead of failing the setting**
  ([#9](https://github.com/mugurc/jellyfin-plugin-pre-transcode/issues/9))**.** The `-hwaccel` dropdown lists
  what your ffmpeg was *built* with, which is not what the machine can actually open: a cuda-enabled build on
  a box with no NVIDIA card turns every job red one after another, and the only clue is the ffmpeg error on
  the queue page. Attempting a one-frame decode when the setting is saved would reject the method there, once,
  instead of at every encode.
- **`VideoBitrateKbps` is unusable on the container most libraries are in**
  ([#10](https://github.com/mugurc/jellyfin-plugin-pre-transcode/issues/10))**.** Matroska carries no
  per-stream video bitrate, so the condition reports `unknown (probe reported none)` and fails for any
  operator — on exactly the files people most want to shrink. The obvious fix is already ruled out: the
  format-level total covers audio and subtitles too, and reporting it as the video figure would inflate it
  (`MediaProber.cs`). So this needs an estimate that subtracts the other tracks' share and is labelled as an
  estimate, not a probe result — a rule only needs to know which side of a threshold a file sits on, but a
  *wrong* answer here silently re-encodes the wrong files.
- **External subtitle extraction**
  ([#11](https://github.com/mugurc/jellyfin-plugin-pre-transcode/issues/11))**.** Write embedded subtitle
  tracks out as sibling `.srt` files, for clients that will not render a muxed track.
- **A missing ffmpeg still passes the test suite**
  ([#12](https://github.com/mugurc/jellyfin-plugin-pre-transcode/issues/12), *good first issue*)**.** The
  integration suites return early when they cannot find a binary, which xUnit counts as a pass rather than a
  skip. CI installs ffmpeg now, but nothing would notice if that stopped working — an environment variable
  that turns "not found" into a failure would close the hole for good.

Each links to an issue — that is where the thinking happens, and where a comment counts as a vote.
Issues labelled [good first issue](https://github.com/mugurc/jellyfin-plugin-pre-transcode/issues?q=is%3Aissue+is%3Aopen+label%3A%22good+first+issue%22)
are the ones that need no Jellyfin server to work on.

Version history is in the [releases](https://github.com/Andrei-Home/jellyfin-plugin-pre-transcode-vaapi/releases),
each with its own notes; what the plugin does **today** is the [Features](#features) list above.

## Contributing

Contributions are welcome — bug reports, reproductions, docs and code. Start with
[CONTRIBUTING.md](CONTRIBUTING.md): it covers the development setup, the analyzer rules (warnings are
errors), what makes a test worth keeping, and how to verify a change against a throwaway Jellyfin
instance.

- **Found a defect?** [Open a bug report](https://github.com/mugurc/jellyfin-plugin-pre-transcode/issues/new?template=bug_report.yml)
  — with *"Explain every decision in the log"* turned on, a log excerpt usually identifies the cause
  immediately.
- **Want a capability?** [Open a feature request](https://github.com/mugurc/jellyfin-plugin-pre-transcode/issues/new?template=feature_request.yml).
  Both features in 0.10.0.0 started as one.
- **Question or setup advice?** Use [Discussions](https://github.com/mugurc/jellyfin-plugin-pre-transcode/discussions).
- **Security issue?** See [SECURITY.md](SECURITY.md) — report it privately, not as an issue.

Everyone taking part is expected to follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## License

[GPLv3](LICENSE). This plugin links against Jellyfin's GPLv3 packages and is therefore
distributed under the same license.
