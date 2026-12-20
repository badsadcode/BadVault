# Video player: plan

Status: planned (2026-12-20), nothing built yet. Roadmap item 7 in `HANDOFF.md`.

A video panel that docks left or right, pops out or fills the screen, like the Music panel. For watching something next to
your notes: a tutorial, a game recording, a talk.

## Which engine (tested on Tom's PC, 2026-12-20)

Nine small test videos, opened muted, with a jump to the middle:

| | Windows' `MediaPlayer` (WinRT) | WPF's old `MediaPlayer` | VLC (LibVLC) |
|---|---|---|---|
| mp4, mov, mkv (H.264) | ✅ | ✅ | ✅ not tested |
| webm (VP9), avi (Xvid), wmv | ✅ | ✅ | ✅ not tested |
| AV1 | ✅ | ❌ | ✅ not tested |
| HEVC / H.265 | ❌ needs Microsoft's HEVC extension | ✅ (with a decoder this PC happens to have) | ✅ not tested |
| Subtitles, choice of sound track | ✅ | ❌ | ✅ |
| Extra download | none | none | 145 MB (LGPL) |

**Choice: Windows' own player**, with the old WPF one as a fallback for what it can't show. VLC stays in reserve.

- It hands us every frame (`IsVideoFrameServerEnabled`), and we draw it ourselves: Direct3D 11 → shared texture →
  `D3DImage`. A prototype did this at 30 frames a second for 4% of one core (720p, RTX 3080).
- So the video is an ordinary part of the window: controls, subtitles, rounded corners and themes can be on top of it.
  Players with a window of their own (VLC, WebView2) always cover everything.
- It needs a Direct3D wrapper: Vortice (MIT, about 1.3 MB).
- **The trap:** a video it can't decode still "opens", and then only the sound plays. Ask
  `VideoTracks[0].SupportInfo.DecoderStatus`; don't wait for `MediaFailed`.
- What plays depends on the PC: AV1 and VP9 come from Microsoft's free Store extensions (both are on Tom's PC).

## Slices (in order)

### 1. Engine and panel
- `VideoEngine`: open, play, pause, seek, volume, speed, position; errors in plain words.
- A **Video** panel with its own icon on the activity bar; docks, pops out and remembers where it was, like the others.
- Opens from the file tree, by dropping a file on the window, and from *Open file…* (today videos open in Windows).
- Picture at its own shape, black around it; play/pause by clicking it, seek bar, volume, speed.
- Starting a video pauses the music, and the other way round.
- Closing the panel stops the video. Survives the graphics driver restarting and a locked screen.
- Check: 4K, 60 fps, upright phone videos, HDR, and a file without sound. *Size: M.*

### 2. Full screen and watching along
- Full screen (`F` or double-click) with controls that fade away, and `Esc` to leave.
- Pop-out window that can stay on top, so you can type while it plays.
- Keys: space, ←/→ 5 s, ↑/↓ volume, `<` `>` speed, `,` `.` one frame. Only while the video has the focus. *Size: M.*

### 3. Remembering
- Carries on where you stopped, for every video. Finished ones start over.
- Recently watched, and "next video in this folder".
- Media keys and Windows' overlay follow whatever played last, music or video. *Size: S–M.*

### 4. Subtitles and sound tracks
- Subtitles inside the file, `.srt` next to it, or any you choose; size and a little delay to correct them.
- Choose the sound track. *Size: M.*

### 5. The videos Windows can't show
- HEVC and others: try the WPF engine (no subtitles or sound tracks there).
- If that fails too, say which format it is and offer to open it in another program. *Size: S.*

### 6. Video and notes (very BadVault)
- **Time links**: one key puts `[12:34](talk.mp4#t=754)` in your note. Clicking it opens the video right there.
- **A picture of this moment** into the note, saved like pasted images are. *Size: M.*

## Not planned
Streaming sites, editing or converting video, DVDs, casting to a TV.

## Questions for Tom
None of these hold up slice 1; the first answer is what happens unless Tom says otherwise.

1. **HEVC** (many phone videos, some 4K films): fallback in slice 5, or sooner if Tom has many of them?
2. **A library** like the one for music? No: videos open from the file tree or by dropping them, plus "recently watched".
3. **Starting BadVault**: the last video is ready where it stopped, but doesn't play by itself.
