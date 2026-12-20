# Music overhaul: plan

Status: all seven slices ✅ done. Roadmap item 6 in `HANDOFF.md`.

## Where we are today

- `Services/AudioEngine.cs` wraps WPF's `MediaPlayer` (54 lines). It is easy, but it is a black box: no access to the
  samples means **no EQ, no loudness levelling, no gapless**, and Windows decides which formats play (`.ogg`/`.opus`
  are in our list but usually don't play on Windows 10).
- `ViewModels/MusicViewModel.cs` holds one flat list of tracks. On **every start** it rescans every music folder and
  reads every file's tags with TagLib, on the UI thread. That's fine for 200 songs and painful for 20,000.
- Nothing is remembered about a track: no play counts, ratings or "added on", so smart collections have nothing to
  work with yet.
- Media keys work only while BadVault has focus. (Fixed in slice 2.)

## Principles

- **Your music files are sacred**, like notes are. Anything that writes to them (tags, artwork, renaming, moving)
  previews first, writes safely (copy, change, swap) and can be undone.
- **Each slice ships on its own**, keeps `main` green and gets smoke checks, like the Write mode phases did.
- **One new dependency**: [NAudio](https://github.com/naudio/NAudio) (MIT, Windows, the de facto .NET audio
  library). Plus small decoders for Ogg Vorbis / Opus if we want those formats.
- **Library cache as a JSON file** in the data folder, not a database. It's fast enough for tens of thousands of
  tracks, readable by humans and AIs, and avoids a SQLite dependency. Revisit only if it gets slow.

## Slices (in order; each depends only on the ones above it)

### 1. New engine: NAudio (parity first) ✅
Swap `MediaPlayer` for NAudio (`MediaFoundationReader` → our own sample pipeline → `WasapiOut`). The user sees the
same player, with a few bonuses:
- gapless playback (the next track is opened before this one ends)
- Ogg Vorbis / Opus actually play
- a smooth fade on pause/resume instead of a click

The sample pipeline is what makes slice 3 possible. **Risk:** device changes (headphones unplugged, Bluetooth). It
needs a reconnect-to-default-device path, tested by hand. *Size: M.*

**Done (notes for whoever continues):**
- NAudio **3.x**, not 2.x: `ISampleProvider.Read(Span<float>)`, `WasapiOut` is obsolete, so it uses
  `WasapiPlayerBuilder` with `WithDefaultDeviceStreamRouting()`, where Windows moves the stream to the new
  default device. `IMMNotificationClient` is internal now.
- `Services/Audio/PlaybackChain.cs` (WPF-free, unit-tested with generated audio) does format conversion, gapless
  hand-over, fades, volume and mute. `Services/AudioEngine.cs` owns the device and is opened on the first Play
  only, so CI never needs a sound card.
- The chain runs at the device's mix rate, because shared mode doesn't resample.
- Media Foundation readers are created on a pool (MTA) thread. One made on the UI thread can't be read on
  the audio thread.
- The view model queues the next track when a song starts (`QueueNext`) and re-queues when shuffle, repeat,
  the filter or the list changes.
- Hand-checked on Tom's PC:
  - WAV → WAV → m4a advance on their own
  - mp3 and m4a play
  - pause/resume and seek work
  - closing mid-song exits cleanly
  - **.ogg fails** ("byte stream type is not supported": no Web Media Extensions), the same as the old
    player. (Fixed later: see question 1 below.)

### 2. Up next + system media controls ✅
- **Up next queue:** "Play next" / "Add to queue" from the track's right-click menu, and a queue view you can
  reorder and clear. Shuffle and repeat work around it.
- **System Media Transport Controls (SMTC):** media keys work when BadVault isn't focused, and Windows' volume
  overlay and lock screen show the title, artist and artwork. Needs the Windows 10 SDK target framework
  (`net10.0-windows10.0.19041`). *Size: S–M.*

**Done (notes for whoever continues):**
- `Services/Audio/PlayOrder.cs` (WPF-free, unit-tested) decides what plays next. `Context` is the last song played
  from the list, so queued songs are a detour. Repeat One wins at the end of a song; the Next button takes the queue.
- The queue is saved in settings as paths (`UpNext`).
- `Services/MediaControls.cs` mirrors the view model to Windows. With it active, the window's own media key
  bindings are removed, or a key press while focused would count twice.
- Artwork must be a Windows stream (`InMemoryRandomAccessStream`). A wrapped `MemoryStream` silently shows nothing.
- Windows picks which app gets the media keys. While a browser is playing, it can keep them: that isn't our bug.
- Testable without a mouse: `GlobalSystemMediaTransportControlsSessionManager` (from PowerShell 5.1) reads and
  drives the session the way the overlay does.
- A song that can't be played is skipped (`PlayOrSkip`); after ten in a row the music stops.

### 3. EQ + loudness levelling ✅
- **10-band EQ** (BiQuad peaking filters) with presets (Flat, Bass boost, Vocal, Late night…) and your own. It lives in
  the Music panel's ⋯ menu and its own small popup.
- **Loudness levelling:** use ReplayGain tags when a file has them. Otherwise measure the track in the background
  (EBU R128 integrated loudness) and cache the result. Modes: off / per track / per album. A soft limiter prevents
  clipping. *Size: M.*

**Done (notes for whoever continues):**
- It opens from a sliders button next to the volume (and the Music menu and palette), not the ⋯ menu: easier to find.
- Order in `PlaybackChain`: each track's level, then EQ, limiter, volume and fades. With everything off, samples
  pass through untouched.
- EQ boosts lower the whole signal by the biggest boost (headroom), so a boosted preset sounds quieter, not distorted.
- Levelling aims for -16 LUFS. It never turns a song up past its own peak, so quiet but spiky songs can end up below
  the target. The limiter is only a safety net.
- The meter (`Audio/Loudness.cs`) passes two EBU Tech 3341 reference signals in the unit tests and matches ffmpeg's
  `ebur128` to 0.1 LU on real files. Mono files read 3 LU higher than
  ffmpeg's default on purpose: they play through both speakers (ffmpeg calls that `dualmono`).
- Only the current and the next song (in album mode, their albums) are measured, never the whole library. Results
  live in `loudness.json` with each file's size and date. Slice 4's library cache could absorb it.
- If a song's loudness arrives while it plays, its level glides there over a second.
- An "album" of more than 60 tracks is treated as separate songs: it's usually one tag on a whole collection.

### 4. Library ✅
A background scan builds the cache: incremental by file date and size, never on the UI thread, with a progress line.
On top of it:
- Music panel views: **Songs / Albums / Artists / Folders**, with search across all of them
- per-track stats: play count, last played, date added, ★ rating (stored in the cache, not the files)
- album art grid for Albums
- startup loads the cache instantly instead of rescanning

*Size: L.* This is the biggest slice and could be split: 4a scan + cache + Songs view; 4b Albums/Artists views + art
grid; 4c ratings and stats.

**4a done (notes for whoever continues):**
- `Services/MusicLibrary.cs` (WPF-free, unit-tested) keeps every song and its tags in `music.json`. A scan compares
  size and date, and opens only new or changed files. An unreachable folder (unplugged drive) keeps its songs.
- `MusicViewModel` shows the remembered songs at once, scans when the window is idle, and changes the list in place
  for small differences. Track objects survive a rescan, because they may be playing or queued.
- A first scan fills the list as it goes and saves every 1000 songs, so closing the app half way loses little.
- Measured on Tom's library (9,516 songs among 541,000 files on a hard disk): reading all tags took about 2 minutes
  on every start. Now only the first scan does that; later starts read about 4 MB and are done within seconds.
- Already stored for later: album artist, genre, track, disc, year, and the date each file arrived (its creation date).
- Loose files (dropped on the window) aren't remembered, as before.
- **For 4b:** that library has hardly any albums and is nearly all one artist in one folder, so Albums and Artists
  views would be almost empty. Sorting (newest first, title, length) and grouping by month added would help it more.

**4b done (sorting, months and folders instead of Albums and Artists, which wait for the tag editor):**
- `Services/SongArranger.cs` (WPF-free, unit-tested) sorts and builds one flat list of headings and songs. WPF's own
  grouping is slow with thousands of rows. `MusicViewModel.Rows` is what's shown; `VisibleTracks()` is what plays,
  in the same order, including songs under folded headings.
- `Song.Date` is the best guess at a song's age: the date Suno writes in the comment, else the older of the file's
  created and modified dates. Copying a collection to a new disk resets the first but not the second.
- Raise `MusicLibrary.Version` when `SongTags` gains a field: the old list stays visible while every file is reread.

**4c done:**
- `Services/SongStats.cs` (WPF-free, unit-tested) keeps ratings, plays and last played in `music-stats.json`, apart
  from the rebuildable `music.json`: the bin button doesn't touch it, and a damaged file is put aside.
- Entries are keyed by path. A new file with the same name and size as a vanished one takes over its stats. Slice 6
  changes file sizes and slice 7 moves files, so both should update the entries themselves.
- `PlayCounter`: a play counts after half the song or four minutes of listening. Skipping ahead and pauses don't count.
- The list isn't re-sorted the moment a rating or play count changes: rows would jump, and the play order with them.

### 5. Playlists + smart collections ✅
- **Playlists:** M3U/M3U8 import and export, with relative paths so a playlist survives moving the music folder.
- **Smart collections:** saved rules like "rating ≥ 4", "not played in 30 days", "added this month", "genre is
  Synthwave", or "most played", combined with all/any. They update live and show next to playlists.
- **Vault tie-in (optional, very BadVault):** a note can embed a playlist, e.g. a `music:` property, or a code block
  that renders a "▶ Play this" button in Preview/Write. A writing session's soundtrack lives with the story. *Size: M.*

**Done, except the vault tie-in (notes for whoever continues):**
- `Services/Playlists.cs`: one `.m3u8` per playlist in the data folder's `playlists/`, with full paths; exports use
  relative ones. A song is in a playlist once (the player finds its place in a list by song). Deleted playlists move to
  `playlists/deleted/`. After a scan, entries follow a moved song if name and length match exactly one.
- `Services/SmartCollections.cs`: rules, all/any, order, limit, in `smart-collections.json`.
- `MusicViewModel`: `_source` is the list on screen and `_playingSource` the one that plays, so browsing doesn't change
  what comes next. Sorting a playlist lasts until the app closes and never rewrites it.
- A smart collection is worked out when it is opened, not while you listen: songs would vanish under the mouse.
- `Services/Patient.cs`: while a file is being opened for the very first time, Windows can deny a second opening for
  about 20 ms. Song and artwork open together, so some `.wav` files didn't start. Open music files through it.

### 6. Tag editor + artwork ✅
- Edit title, artist, album, album artist, track/disc number, year and genre, for one track or many at once (fields
  that differ show "‹keep›").
- Artwork: paste, drop or pick an image; remove it; "use folder.jpg".
- Safe writing: copy, edit the copy with TagLib, swap it in. The old tags are kept in an undo log. *Size: M.*

**Done (notes for whoever continues):**
- `Services/TagWriter.cs` is the only code that changes music files: copy next to the original, change, read back, save
  the undo data, then `File.Replace`. Never write to a music file any other way.
- Undo is exact: it keeps the bytes that differ (a few KB, plus old artwork) and the original's SHA-256, rebuilds the
  file and puts it back only if the checksum agrees. Kept for 90 days or 2 GB in `tag-undo/`.
- Don't trust TagLib's `InvariantStartPosition` alone: it's wrong for FLAC and for M4A with the index at the end.
- A changed file's date moves by two seconds: backups notice, and the song keeps its age in the list.
- The unit tests make their own mp3 and wav. Set `BADVAULT_TAG_SAMPLES` to a folder to run the round trip on copies of
  real songs (done for mp3, m4a, wav, flac, ogg, opus, wma, aac). Killing it 40 times while writing broke nothing.
- The player lets go of the playing song for its turn and carries on where it was (`Release` / `Reopen`).
- Slice 7 should go through `WriteFilesAsync` (progress, stop, closing the app) and update stats and playlists itself.

### 7. Batch organizer ✅
Rename and move files by a pattern like `{albumartist}/{year} - {album}/{disc}{track:00} {title}`. It is
**preview-only until you press Apply**, shows clashes and illegal characters, keeps a full undo log (a move list you
can reverse) and updates playlists and the library cache. *Size: M.* Last on purpose: it's the most dangerous one.

**Done (notes for whoever continues):**
- Three WPF-free, unit-tested parts: `NamePattern` (the pattern, and names Windows accepts), `MovePlanner` (who goes where;
  only looks) and `SongMover` (the only code that moves music files). Never move a music file any other way.
- `SongMover` writes a journal line to disk before each step, in `move-undo/`. Undo and crash recovery both read it.
  `Settle` means "ratings, playlists and the rest know"; an unsettled journal is caught up with at the next start
  (`CatchUpWithMoves`). Anything new that remembers song paths must be added there and in `MoveFilesAsync`.
- It never overwrites. Songs that trade names go through "Title (moving).mp3": a visible name, because the library scan
  deletes our old temp files.
- Songs stay in their own music folder. One without a tag the pattern needs stays put, unless that part is in [ ].
- Lyrics and pictures named after a song go along. Folders that end up empty are removed; undo makes them again.
- Planning twice gives the same names: a song that is "Title (2)" keeps its number while "Title" exists.
- Measured: a preview of Tom's 9,516 songs takes 0.6 s the first time and 0.1 s after that. Most of them share their
  title with another one (6,900 get a number). Killed 60 times while moving: nothing lost, everything undone.

### Afterwards

- **Folders to leave alone** (2026-12-20): `Services/LeftAlone.cs`. Tom's music folder has a whole game in it, and organizing
  everything would have taken it apart. The library doesn't go into these folders; `MovePlanner` refuses to move anything
  in or out. Anything new that walks through the music folders must respect them.

## Questions for Tom

1. **Formats:** decided (2026-12-20): yes. `Services/Audio/OggAudio.cs` plays Vorbis (NVorbis) and Opus (Concentus), and
   reads the Ogg pages itself. Notes for whoever touches it:
   - NVorbis 0.10.5 can't be trusted to seek: wrong places, missing ends, endless loops. Only its decoder is used.
   - Concentus' `ResetState` leaves the decoder in a bad state. A seek starts a new one instead.
   - Checked against ffmpeg with whole files and 600 random seeks each: Vorbis is exact, Opus on the right sample.
   - FLAC or Speex inside `.ogg` is left to Windows, which usually can't play it.
2. **Library scope:** decided (2026-12-15): only the folders you add.
3. **Ratings:** decided (2026-12-15): in BadVault only, never written into the files.
4. **Vault tie-in** (playlists in notes): yes, later, or never?
