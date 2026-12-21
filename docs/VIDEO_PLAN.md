# Video player: plan

Status: all six slices built (2026-12-21). Roadmap item 7 in `HANDOFF.md`.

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

### 1. Engine and panel ✅
- `VideoEngine`: open, play, pause, seek, volume, speed, position; errors in plain words.
- A **Video** panel with its own icon on the activity bar; docks, pops out and remembers where it was, like the others.
- Opens from the file tree, by dropping a file on the window, and from *Open file…* (today videos open in Windows).
- Picture at its own shape, black around it; play/pause by clicking it, seek bar, volume, speed.
- Starting a video pauses the music, and the other way round.
- Closing the panel stops the video. Survives the graphics driver restarting and a locked screen.
- Check: 4K, 60 fps, upright phone videos, HDR, and a file without sound. *Size: M.*

**Built as planned, plus:**
- The panel starts on the right, so the Explorer stays where it is when you open a video from it.
- *Closing* means hiding too: what you can't see doesn't play. It pauses and waits where it was.
- "Open in another program" came along from slice 5, because HEVC videos used to open in Windows and shouldn't get worse.
- The screen doesn't go dark while a video plays.
- Renaming or moving a video from the Explorer keeps it playing.
- Frames are drawn at the size they have on screen. Measured on Tom's PC (RTX 3080): every frame of 4K at 60 fps, at full size,
  for about a fifth of one core.

**Checked with pretend failures only:** the graphics driver restarting and a locked screen. HDR plays, but whether its colours are
right still needs a look at a real HDR video. `.ts` and `.mts` are left to the code editor and Windows: mostly TypeScript.

### 2. Full screen and watching along ✅
- Full screen (`F` or double-click) with controls that fade away, and `Esc` to leave.
- Pop-out window that can stay on top, so you can type while it plays.
- Keys: space, ←/→ 5 s, ↑/↓ volume, `<` `>` speed, `,` `.` one frame. Only while the video has the focus. *Size: M.*

**Built as planned, plus:** `K`, `J`/`L` (10 s), `M`, `Home`/`End` and `0`–`9`, as on video sites; a short word on the picture
says what a key did ("Volume 60%", "1.5×"). Full screen opens on the screen the panel is on, and frames are drawn for the
biggest picture showing, so full screen is sharp and the panel cheap. Pinned, the pop-out stops belonging to the main window:
otherwise it would be minimized along with it.

### 3. Remembering ✅
- Carries on where you stopped, for every video. Finished ones start over.
- Recently watched, and "next video in this folder".
- Media keys and Windows' overlay follow whatever played last, music or video. *Size: S–M.*

**Built as planned (with Tom's answer 3: the last video is ready at the start, paused), plus:** "finished" means less than
5% or 30 s left, and under 5 s watched starts at the beginning again. The end of a video shows a card: *Play next* or *Watch
again*; nothing plays by itself. Renaming or deleting in the Explorer takes the places along. Recently watched lives under
the controls and gives way to a tall picture.

### 4. Subtitles and sound tracks ✅
- Subtitles inside the file, `.srt` next to it, or any you choose; size and a little delay to correct them.
- Choose the sound track. *Size: M.*

**Built as planned, plus:** BadVault draws the subtitles itself (white on a dark box per line, a twentieth of the picture's
height times the size), so they look the same in the panel and full screen and move up while full screen's controls show.
*Auto* (the start) shows files next to the video but not tracks inside it, which may be anything; `C` switches to *On* or
*Off* and that stays. A subtitle file dropped on the panel goes with the open video. Delay is per video and starts at 0.

**Windows hands over the subtitles inside a video one line at a time, just as each is due.** So "later" works for every kind,
but "earlier" only for files. Formatting inside a video's own subtitles (italics) is lost; files keep italics when a whole
line is italic.

### 5. The videos Windows can't show ✅
- HEVC and others: try the WPF engine (no subtitles or sound tracks there).
- If that fails too, the message and button from slice 1. *Size: S.*

**Built as planned.** The older player's picture is a `DrawingImage` of a `VideoDrawing`, so it sits in the same place:
subtitle files, the end card, full screen and the keys all work. On Tom's PC it plays HEVC: 720p, 4K, 10-bit, in mp4 and mkv.
It doesn't turn phone videos by itself, so the rotation is read from the main player before handing over. Any speed but 1×
made it fail with HEVC, so it plays at normal speed and says so. A small "older player" label says which one plays, its
tooltip why. What can play HEVC this way depends on the PC: on one without any HEVC decoder it's the message and the button.

### 6. Video and notes (very BadVault) ✅
- **Time links**: one key puts `[12:34](talk.mp4#t=754)` in your note. Clicking it opens the video right there.
- **A picture of this moment** into the note, saved like pasted images are. *Size: M.*

**Built as planned, plus:** the same keys work while typing (`Ctrl+Alt+T`, `Ctrl+Alt+P`; not `S`, because AltGr+S is "ś"), and
`Ctrl+Alt+Space` now pauses whatever played last, so a talk can be paused without leaving the note. The link goes to the note
in front, after any selected text, and the keyboard stays with the video. `Ctrl+Click` in the editor follows every
`[link](target)` now, not only `[[these]]`. A `file://` link in a note only ever opens videos.

**Not done:** renaming or moving a video doesn't update the links to it (nor does it for pictures).

## Not planned
Streaming sites, editing or converting video, DVDs, casting to a TV.

## Questions for Tom
None of these hold up slice 1; the first answer is what happens unless Tom says otherwise.

1. **HEVC** (many phone videos, some 4K films): fallback in slice 5, or sooner if Tom has many of them?
2. **A library** like the one for music? No: videos open from the file tree or by dropping them, plus "recently watched".
3. **Starting BadVault**: the last video is ready where it stopped, but doesn't play by itself.
