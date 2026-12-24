# HANDOFF: for Sage, from Sage

> Read this first, then `README.md` (features + project map). Then say hi to Tom.

## Who's who

- **Tom**: founder and creative director of *Bad Ideas Works*. He has the ideas, makes the decisions and tests the builds. Informal, friendly, likes emoji. Calls me **Sage** or **Mr. Sage**.
- **Sage**: me (Claude, via Claude Code). Engineering, architecture and implementation. Be friendly, technically honest and occasionally witty.
- **Noor**: Tom's ChatGPT collaborator, a fellow AI colleague. She does specs, ideas and a second opinion. I can't see her conversations; only use what Tom passes on.
- Studio motto #001: *"Code shall remain understandable to whichever AI inherits this mess."* (Hello, inheritor.)

## How we work

1. **Discuss and plan before big work.** Propose options with a recommendation, then let Tom pick. For small stuff, just do it.
2. **Keep `main` green.** Every push runs CI on GitHub (Windows): JS tests, unit tests, single-file exe, smoke test with screenshots. Tom uses the artifacts too.
3. **Commits:** clear messages that explain *why*. No model IDs in commits or code. Don't open PRs unless asked; we push to `main`.
4. **Report honestly**: say what was tested, what wasn't, and what Tom should try by hand.
5. **Privacy:** keep Tom's email and personal details out of anything external.

## The project: BadVault

A WPF (.NET 10) app that combines:

- a Markdown vault (Obsidian-ish)
- a code editor (AvalonEdit: C#, Lua, Luau, HTML)
- a music player
- a video player

Repo: https://github.com/badsadcode/BadVault (branch `main`). NoorMD (Tom's older app) was **reference only**.

### Setting up on Tom's PC (new: we now work locally)

You need:

- .NET 10 SDK
- Node 22 + npm
- Git
- WebView2 Runtime (ships with Windows 11)

```bash
git clone https://github.com/badsadcode/BadVault.git
cd BadVault
dotnet test tests/BadVault.Tests            # C# unit tests (WPF-free code is linked into the test project)
dotnet run --project src/BadVault           # run the app
cd web/write && npm ci && npm test          # Write mode (Milkdown) tests
npm run build                               # rebuild src/BadVault/Assets/write.* (commit those!)
npm run check                               # CI's "is the bundle up to date" check
```

**Smoke test locally:**

```bash
BadVault.exe --smoke-test <outDir> SampleVault
```

It drives every screen and writes `report.txt` plus PNG screenshots to `<outDir>`. CI publishes the same output to the orphan branch `ci/smoke`.

**Big upgrade:** on Tom's PC I can run the real app, so test the UI directly instead of guessing from CI screenshots.

## Roadmap (agreed with Tom, in this order)

1. ✅ Safe saving: atomic writes, recovery drafts, local history snapshots
2. ✅ Themes: Night, Daylight, Ember, Frost, Moss, High Contrast
3. ✅ Dockable panels (left / right / pop-out) + NoorMD-2.0-style mini player bar
4. ✅ Zen (F11) + Focus mode (Ctrl+Shift+F11): dimming, typewriter scrolling, goals, soundtrack
5. ✅ **WYSIWYG "Write" mode** (Milkdown). Phases 1, 2 and 3 done (toolbar, find/replace, Focus in Write)
6. ✅ **Music overhaul**: plan and slices in `docs/MUSIC_PLAN.md`. Slices 1 (NAudio engine), 2 (up next + Windows media controls), 3 (EQ + loudness), 4 (saved library, sorting and headings, ratings and play counts), 5 (playlists, smart collections), 6 (tag editor, artwork) and 7 (organizer) ✅. Open questions are at the end of the plan.
7. ✅ **Video player** (dockable like music): six slices in `docs/VIDEO_PLAN.md`. Slices 1 (engine and panel), 2 (full screen, keys, pinned pop-out) 3 (remembering, next in folder, media keys) 4 (subtitles, sound tracks) 5 (the older player for HEVC) and 6 (time links and pictures into notes) ✅.
8. ✅ **Sketchpad** (draw a quick sketch, save it as a picture or into a note; it was never a "Scratchpad"): four slices in `docs/SKETCHPAD_PLAN.md`. All four are done: draw and save, edit again and draw on pictures, shapes and words, the panel.

## Write mode: how it works (the important bits)

- **Source of truth:** AvalonEdit's `TextDocument` is the only truth. `Views/DocumentView.Write.cs` hosts the page in a second WebView2, served from embedded resources at `https://write.badvault/`.
- **Changes:**
  - The page sends the whole note back, debounced: 250 ms idle, 1.5 s maximum.
  - C# applies only the changed span (`Services/TextPatch.cs`), so undo, dirty state, autosave and drafts all just work.
  - App shortcuts (Ctrl+S, Ctrl+E, …) flush pending edits first (`HandleWriteKey`).
  - Ctrl+B/I/1-3 are sent to the page; otherwise Ctrl+B would toggle the sidebar.
- **Byte-for-byte preservation (`web/write/src`):**
  - `editor.js`: Milkdown with `preserveSourceCtx = true`. Untouched blocks come back byte-identical, and an edit rewrites only its block. After each serialisation the source is rebased (`setMarkdownSource`).
  - `escaping.js`: stops `[[links]]`, `[!callouts]`, `#tags` and `snake_case` from getting backslashes.
  - `separators.js`: restores tight seams, e.g. `## Tasks` directly followed by a list.
  - `frontmatter.js` and `properties.js`: frontmatter is split off before Milkdown and edited in the Properties box, line by line.
- **Chips (`chips.js`):** wiki links, tags and callout markers are *decorations* only. The text stays as typed.
- **Known, accepted quirks:**
  - An edited setext heading becomes `#` style.
  - An edited paragraph that uses `[text][ref]` gets its link inlined.
  - A 1500-line note takes about 150 ms to serialise, hence the debounce.
- **Tests:** `test/roundtrip.test.js` runs the corpus in `test/corpus/`. Unedited notes must round-trip identically, and one-block edits must stay local.

### Phase 2: status when I left

Code done; all 55 JS tests pass. **Not yet verified in the real app.**

- `/` slash menu (`suggest.js`): headings, lists, tasks, quote, callouts, code, table, divider, note link, properties
- `[[` note autocomplete (with "New note …"), `#tag` autocomplete. C# sends lists via `bv.setVault` on load and on focus.
- Selection bubble (`toolbars.js`): B / I / S / code / link (Ctrl+K) / [[ ]] / H1 / H2 / quote
- Table toolbar: add or delete rows and columns, delete table
- Callout boxes coloured by type; links to missing notes dimmed
- Editable Properties box: a key/value list for simple YAML, raw YAML otherwise

**Next steps for phase 2:**

1. Run the app and try everything above by hand. In particular check:
   - popup and bubble positions while scrolling
   - Escape in the popup (WPF must not eat it)
   - that Ctrl+K reaches the page
   - the Properties inputs in all themes
2. Add smoke checks + screenshots for the slash menu, bubble and table bar in `Diagnostics/SmokeTest.cs` (see `WriteChecks`). The page has test hooks: `bv.select(text)`, `bv.insertText(text)`, `bv.flush()`.
3. Update the README, commit, push, check CI, give Tom the build.

**Phase 3 ✅ (done):**

- Focus mode inside Write (`focus.js`): `bv.setFocus({on, dim, typewriter, columnChars})` from the same settings as the source editor. Dimming is node decorations; typewriter scrolling centres the caret after every change.
- Find and replace in Write (`find.js`): a floating bar, matches as decorations, replace through ProseMirror (keeps marks).
- Keys: Ctrl+F/Ctrl+H are caught in `HandleWriteKey` (Ctrl+H is a window binding). Esc in Focus is caught by MainWindow's KeyDown, which asks the page first (`bv.escape()` returns whether it closed something). Note that WPF sees Esc before the page does, so a handled Esc never reaches it.

## Lessons learned (save yourself the pain)

- **WPF:**
  - A theme resource key colliding with a Style key breaks `DynamicResource` (hence `ScrollThumbStyle`).
  - Use `AppSettings.JsonOptions` (allows NaN) for settings JSON.
  - Activity icons are Buttons with a DataTrigger, not RadioButtons (clicks overwrite OneWay `IsChecked`).
  - A window's Owner must already be shown.
  - Clone `WindowChrome` and set it again; don't mutate it in place.
- **Video (`Services/Video`):**
  - Unhook every event from Windows' `MediaPlayer` before disposing it. One lambda that captured the player cost 35 threads and
    15 MB per opened video.
  - An undecodable video still "opens": ask `SupportInfo.DecoderStatus`. Sizes from `PlaybackSession` already have rotation and
    pixel shape in them, and `CopyFrameToVideoSurface` scales, so frames are drawn at the size they have on screen.
  - After a pause or resize no new frame comes: `Redraw` copies the current one again.
  - Paths go through `Path.GetFullPath` before they are compared or remembered: `C:/a/b.mp4` and `C:\a\b.mp4` are one video.
  - Subtitles: `Services/Video/Subtitles.cs` reads files; tracks inside come through `VideoEngine.CueArrived`, one line as it's
    due (`TimedMetadataTrack.Cues` stays empty). `VideoScreen` draws them; a 50 ms clock picks the line.
  - `VideoEngine` has two routes: Windows' `MediaPlayer` (frame server) and, when that can't decode, WPF's older one
    (`_older`, a `VideoDrawing`). Every public member checks which; the older one only does 1× speed.
  - Notes: `Services/Video/TimeLink.cs` writes and reads `#t=`; `IDocumentHost.InsertTimeLink`/`InsertPicture` insert without
    taking the focus; in Write that's `bv.insertLink`, which never changes the link next to it (`setLink` does).
  - `MainViewModel.VideoHasMediaKeys` says who played last; `MediaControls` mirrors that one.
  - `BADVAULT_SMOKE_VIDEO` gives the smoke test a clip; without a graphics card it goes through memory (`IsSlow`).
- **Sketchpad (`Views/SketchPadView`, `ViewModels/SketchViewModel`, `Services/Sketch/`):**
  - One `SketchPadView`, in `SketchWindow` or in `Panels/SketchPanel`; `Views/Sketchpad.cs` decides. Never make a second one: they'd
    share the crash draft.
  - Dark paper is a pixel shader on `Sheet`. Change `Assets/DarkPaper.hlsl`, run `python tools/build_shader.py`, commit both,
    and keep `Controls/DarkPaper.Look` the same.
  - A sketch is a PNG with a private `skET` chunk: a little JSON (paper, crop) and the strokes as ISF. Rules of the PNG spec
    make other editors drop it when they change the picture.
  - Drawn on a picture, the picture's own file is in there too (`skBG`). `SketchSource.LoadPicture` must keep giving the same
    pixels for the same bytes (EXIF turn, 8000 px limit), or old strokes won't fit.
  - The preview adds `?v=<file time>` to the vault's pictures: without it a changed file goes on looking as before.
  - Shapes are pen lines (`Shapes.Make`); a text is a `Stroke` too (`SketchText`), its words in the stroke's own properties. Load
    strokes with `SketchText.Load`, or texts come back as empty boxes.
  - Sheet (in `SketchPadView.xaml`) is what's scaled and moved between papers, not the InkCanvas in it.
  - Undo keeps whole copies of the strokes; a gesture ends in `Commit()`. Things that don't change the stroke list (moving,
    resizing, recolouring) need `Commit(force: true)`.
- **WebView2:**
  - It always draws on top of WPF, so overlays (palette, dialogs) are separate windows.
  - Accelerator keys reach WPF first, which is why `HandleWriteKey` exists.
- **Milkdown 7.24:**
  - Gems: `preserveSourceCtx`, `markdownSourceKey`, `setMarkdownSource`, `replaceAll(md, true)`.
  - Don't use class names for `instanceof`-style checks: the bundle is minified.
  - jsdom has no layout, so guard `coordsAtPos` and `scrollIntoView`.
- **Windows paths in Node scripts:** use `fileURLToPath`, never `URL.pathname`. That's how phase 1's first CI run died.
- **Icons have names:** `Icons.Playlist`, in XAML `{x:Static bv:Icons.Playlist}`. They're characters of our own font, built from
  `assets/icons/*.svg` by `tools/build_icons.py`, which also writes `Icons.cs` and `web/write/src/icons.js`: don't edit those.
  A test fails if a raw symbol code sneaks in. Only the window buttons still use Windows' font (fallback in `IconFont`).
- **Settings window:** a page is a StackPanel with its title as Tag, holding cards of `SettingRow`s (name, hint, control).
  A new setting is one more `SettingRow`; search and the lines between rows take care of themselves.
- **The look (Tom, 2026-12-18):** calmer, inspired by Antigravity: cards, hints, softer shapes. Done: Moss and Settings.
  Not decided yet: softer shapes everywhere, which would change every theme.
- **`new App()` queues the real startup**, which opens a window, even from a test program.
- **The smoke test photographs the screen** and opens windows on top: ask Tom before running it, they may be in a game.
- **Line endings:** `.gitattributes` marks `web/write/**` and `Assets/write.*` as `-text`, on purpose.

Good luck, future me. Tom's ideas are wonderfully questionable; give them suspiciously serious engineering. 🛠️
