# 📚 BadVault

**Notes, code and a soundtrack in one window.**
A WPF knowledge vault + code editor (C#, Lua, Luau, HTML and friends) with a built-in music and video player.
Made at **Bad Ideas Works**, where bad ideas receive suspiciously serious engineering.

---

## Getting it

**Just want the app?** Grab the latest zip from [Releases](../../releases), or the `BadVault-win-x64` artifact of any [Build run](../../actions/workflows/build.yml).
It's one self-contained `BadVault.exe` (no .NET install needed) plus the sample vault.
Windows 10/11 only; the Markdown preview uses the WebView2 runtime, which ships with Windows.

**Building it yourself** needs the .NET 10 SDK:

```bash
dotnet run --project src/BadVault
```

Or open `BadVault.sln` in Visual Studio / Rider and press F5.

### CI and releases

Every push runs `.github/workflows/build.yml` on a Windows runner. It publishes the exe, then launches it with
`BadVault.exe --smoke-test <outDir> <vaultDir>`, which clicks through the main screens, screenshots each one,
and fails the build on any exception, error toast or WPF binding error. Screenshots and `report.txt` are kept
as the `smoke-test` artifact. Pushing a tag like `v0.2.0` also publishes a GitHub Release with the zip.

First time? **File → Open vault…** and pick the included `SampleVault` folder. It shows off most features.

You can also pass a path: `BadVault.exe C:\Notes` opens a folder as the vault, `BadVault.exe script.lua` opens a file.

---

## What it does

### 🗂 Vault
- Any folder is a vault. Notes are plain `.md` files, nothing proprietary.
- BadVault's own icon set (139 icons, in `assets/icons/`; see `docs/ICON_SPEC.md`), coloured by your theme.
- File tree with icons per type, plus create / rename / delete (to Recycle Bin), reveal in Explorer, copy path or wiki link.
- `[[Wiki links]]`, `[[Note#Heading]]`, `[[Note|alias]]`, plus `![[image.png]]` embeds.
  - Typing `[[` autocompletes note names, and `#` autocompletes tags.
  - Clicking a link to a note that doesn't exist yet creates it.
  - Renaming a note offers to update every link pointing to it.
- **Backlinks** and outgoing links for the current note (right panel).
- **#tags** (nested `#roblox/scripting` and front-matter `tags: [a, b]` too) with a Tags panel.
- **Full-text search** across the vault with match case / regex, results grouped by file.
- **Daily notes** (`Ctrl+Shift+D`) and **templates** (`Templates/*.md` with `{{title}} {{date}} {{time}} {{datetime}} {{weekday}}`).
- **Paste an image** (`Ctrl+V`) into a note: it's saved to `Attachments/` and linked.
- Watches the disk: edits from other programs reload automatically.

### ✍️ Markdown
- Edit / **Split (live preview)** / Preview / **Write** modes (`Ctrl+E`), with scroll sync.
- **Write mode** is formatted (WYSIWYG) editing built on [Milkdown](https://milkdown.dev). The file stays plain Markdown: blocks you don't touch are kept byte for byte, and an edit only rewrites the block you changed. `[[links]]` and `#tags` show as chips (`Ctrl+click` to follow), task boxes are clickable, frontmatter shows as a Properties box, and `Ctrl+B`/`Ctrl+I`/`Ctrl+1…3` format. Notes open in Split by default (Settings → Notes → *Open notes in*).
  - **No Markdown knowledge needed:** a toolbar along the top has buttons for headings, bold/italic/strikethrough, lists and checklists, quotes, callouts, code, links, note links, tables, dividers and **images**. Buttons light up for the formatting you're in, and pressing a lit one turns it off. The image button copies the picture into `Attachments/` (unless it's already in the vault) and shows it right away. Hide the toolbar in Settings → Notes.
  - **Find and replace** (`Ctrl+F`, `Ctrl+H` or the 🔍 button): matches are highlighted as you type, `Enter`/`F3` steps through them, and replacing keeps the formatting (`**hello**` → `**goodbye**`). Replace all is one undo step.
  - Prefer the keyboard? Type `/` for the block menu, `[[` to link a note, `#` for tags, or select text for a formatting bubble.
- Preview has GitHub-flavoured tables, task lists, footnotes, emoji, callouts (`> [!tip] Title`), and **syntax-coloured code blocks** using the editor's own highlighters.
- **Click a checkbox in the preview** to tick it in the source. Double-click preview text to jump to it in the editor.
- List continuation on Enter, `Ctrl+B/I` bold/italic, `Ctrl+K` link, `Ctrl+T` toggle task, `` Ctrl+` `` inline code.
- Word count and reading time.

### 💻 Code editor (AvalonEdit)
- Dark-theme highlighting for **C#, Lua, Luau** (incl. `` `string {interpolation}` ``, types, `continue`, compound ops), **HTML** (with embedded `<script>`/`<style>`), CSS, JavaScript/TypeScript, JSON, XML/XAML and Markdown.
- **Code folding** for every language (braces, Lua `function…end` / `repeat…until`, HTML tags, Markdown headings, `#region`).
- **Autocomplete**: keywords, words in the file, snippets (`fori`, `forp`, `lfunction`, `service`, `connect`, `html5`, `prop`, …), Lua library members after `string.` / `table.` / `task.` …, and Roblox globals and services for Luau.
- Smart Enter: auto-indent, `{|}` expansion, **auto `end`** for Lua blocks (`Connect(function() … end)` included), auto-close HTML tags.
- Auto-closing brackets/quotes, wrap-selection-in-quotes, bracket match highlight, highlight other occurrences of the selected word.
- `Ctrl+/` comment, `Ctrl+D` duplicate, `Alt+↑/↓` move lines, `Ctrl+Shift+K` delete line, `Ctrl+L` select line, `Ctrl+Enter` new line below, `Ctrl+[ / ]` outdent/indent, `Alt+drag` box selection.
- `Ctrl+F` find, `Ctrl+H` find & replace (regex with `$1` groups), `Ctrl+G` go to line.
- Outline panel for headings, classes, methods and functions.
- `Ctrl+Mouse wheel` zoom.

### 🎬 Video player
- **Watch next to your notes**: open a video from the Explorer, drop it on the window, or use *View → Video*. The panel docks
  left or right, or pops out into its own window. Click the picture to pause.
- mp4, mov, mkv, webm, avi, wmv and mpg, up to 4K at 60 frames a second. HEVC (H.265, many phones) without Microsoft's
  extension gets a second try with Windows' older player ("older player" next to the title: normal speed only, no subtitles
  or sound tracks from inside the video). What neither can play says why, with a button to open it in another program.
- Seek bar, volume and speed (0.5× to 2×). A video pauses the music and the other way round; hiding the panel pauses the video.
- **Full screen**: `F`, a double-click or the ⛶ button. The controls fade away while it plays; `Esc` leaves.
- **Pin** the popped-out panel to keep it above other programs, also while BadVault is minimized.
- **Keys**, once you've clicked the picture: space or `K` play/pause, `←` `→` 5 s, `J` `L` 10 s, `↑` `↓` volume, `M` mute,
  `<` `>` speed, `,` `.` one frame back or on, `Home` `End`, `0`–`9` jump to 0–90%, `N` `P` next or previous in the folder.
- **Carries on where you stopped**, in every video; finished ones start over. The one open when you closed BadVault is
  ready again at the start, paused. Places are kept in `video.json`.
- **Next in this folder** (by name, "Part 2" before "Part 10") with ⏮ ⏭, and a card at the end of each video.
- **Recently watched** fills the space under the controls, with how much is left.
- The **media keys** and Windows' volume overlay follow whatever played last, music or video.
- **Subtitles**: a `.srt`, `.vtt` or `.ass` file next to the video (`talk.srt`, `talk.pl.srt`) shows by itself; the ones inside
  the video, or any file you choose or drop on the panel, from the CC button. Old files in Windows-1250 and friends read right.
  `C` on/off, `G` `H` a tenth of a second earlier or later, five sizes.
- **Sound tracks**: pick one from the CC button, or `A` for the next.

- **Time links**: `T` on the video, or `Ctrl+Alt+T` while you type, puts `[12:34](talk.mp4#t=754)` at the cursor of your note.
  Click it in the preview (`Ctrl+Click` in the editor and in Write) and the video opens right there. `[[talk.mp4#t=754]]`
  works too. Videos outside the vault get a `file://` link.
- **A picture of this moment**: `S`, or `Ctrl+Alt+P` while you type. Full size, saved with your attachments.

### ✏ Sketchpad
- **Draw a quick sketch** with the mouse, a pen or a finger: `Ctrl+Alt+D`, *Edit → Draw a sketch…*, or ✎ in Write's toolbar.
- Pen, highlighter, eraser (whole lines) and rub out, a lasso to move, resize, recolour or delete, eight colours and your own,
  three widths, undo. Free paper (saved cut to the drawing) or 16:9, square, page; white or see-through.
- **Put in the note** at its cursor (saved with the attachments as `Sketch 2026-12-21 14.30.png`), **save as picture**
  anywhere, or **copy**. Nothing drawn is lost in a crash.
- **Lines, arrows, boxes, circles and text.** `Shift` keeps them level, square or round, a **grid** (`G`) gives them something to
  snap to. Or draw by hand and **hold still at the end**: a wobbly line, box or circle becomes a proper one. The lasso moves
  all of them, and a click with the text tool on a text changes its words.
- **As a panel**: *View → Sketchpad* docks it next to a note or a video, or pops it out. A button at the top moves what's drawn
  between the panel and the big window. On a dark theme the paper is dark to look at; the picture is saved on white all the same.
- **Edit a sketch again**: double-click it in the preview or in Write, or click it in the Explorer. The PNG keeps its lines, so
  each can still be moved, recoloured or erased; saving writes the same file.
- **Draw on any picture**: double-click it in a note, *Draw on it…* in the Explorer's menu, or paste, drop or pick one in the
  Sketchpad. The original stays as it is: you get `photo (sketch).png` next to it, and that note shows the copy.

### 🎵 Music player
- Add folders (remembered between runs) or files, or just drag audio onto the window.
- mp3, wav, wma, m4a/aac, flac, ogg and opus. A file that can't be played is skipped, so it doesn't stop the music.
- **Gapless**: the next track is lined up in advance and starts on the very next sample. Pause and resume fade
  instead of clicking, and when Windows switches output device (headphones, Bluetooth) the music follows.
- Album art and tags via TagLib, shuffle, repeat off/all/one, seek, volume/mute, filter.
- **Mini player** along the bottom of the window once something plays: art, title, shuffle / previous / play /
  next / random, seek, volume. ✕ hides it (the music keeps going) and ♫ in the status bar brings it back.
- **Remembers your library**: songs and their tags are kept between starts, so even thousands are there right away.
  New, changed and deleted files are picked up in the background at each start, or with the refresh button.
- **Sort and group**: by file, date, title, artist or length, with headings per month or folder that fold up. Music
  plays in the order you see. A song's date comes from its tags (Suno writes one), otherwise from the file.
- **Ratings and play counts**: click the stars under the song, press `1`–`5` (`0` clears) on songs in the list, or
  right-click. A play counts once you've heard half a song, or four minutes. Sort by highest rated, most played or
  recently played. Kept by BadVault, not in your files; a song you move keeps its stars.
- **Playlists**: right-click songs → *Add to playlist*. Reorder by drag or `Alt+↑/↓`, take songs out with `Delete`.
  They are plain `.m3u8` files; import (or drop on the window) and export work with other players.
- **Smart collections** fill themselves by rules: rated 4 or more, not played in 30 days, title contains "rain"…
  Five come ready-made. Music keeps playing from the list you started it in while you look at another.
- **Tag editor** (`F2`): title, artist, album, genre, numbers and artwork, for one song or thousands at once. Only what
  you change is written, on a copy that then takes the file's place. *Music → Undo tag changes* gives back the very
  same files, byte for byte.
- **Organizer**: renames and moves songs by a pattern like `{albumartist}/{album}/{track:00} {title}`. A live preview shows
  every old and new name, and what can't move and why; nothing happens until you press the button. Files are never
  overwritten, ratings and playlists follow along, and *Music → Undo organizing* puts everything back.
- **Folders to leave alone**: a game or a project inside your music folder? Right-click one of its sounds → *Leave a folder
  alone*. They disappear from the list, and the organizer never touches them. *Settings → Music* has the list.
- **Up next**: right-click songs for *Play next* or *Add to up next* (or press `Q`). The *Up next* view reorders by
  drag or `Alt+↑/↓`, removes with `Delete`, and survives a restart. Queued songs are a detour: the list then carries
  on where it was.
- **Equalizer**: ten bands with presets (Bass boost, Vocal, Late night…) and your own, behind the sliders button next
  to the volume. Boosts turn the rest down to make room, so it doesn't distort.
- **Even out loudness**: plays every song (or every album) about equally loud. Uses ReplayGain tags when a file has
  them, otherwise measures the song in the background and remembers it. Your files are never changed.
- **Windows media controls**: media keys work from any app, and the volume overlay and lock screen show the song,
  artist and artwork. If several apps have media open, Windows decides which one gets the keys.

### ⚡ Quality of life
- **Command palette** `Ctrl+P` (files), `Ctrl+Shift+P` (commands). Prefixes: `>` commands, `#` tags, `@` symbols in file, `:` line, `!` music.
- Tabs keep their own undo, scroll, folding and preview. Middle-click closes. `Ctrl+Tab` cycles. `Ctrl+Shift+T` reopens.
- Auto-save (configurable), session restore (vault, tabs, window, panel sizes, volume).
- **Dockable panels.** Explorer, Search, Tags, Music, Video, Outline, Links and the Sketchpad can each sit on the left, on the right,
  or in their own window. Drag a panel by its title (drop it on either half of the window, or outside to pop it
  out), or use its ⋯ menu or right-click its icon. Close a pop-out and it docks back where it came from.
  Each side has its own icon bar; the layout is remembered.
- **Zen mode** (`F11`): hides the side panels, their icon bars and the mini player; the tabs and status bar stay.
- **Focus mode** (`Ctrl+Shift+F11`, `Esc` or `F11` to leave): full screen, just the page, a centred column of
  about 72 characters. Move the mouse to the top for its bar:
  - **Dim** everything but the paragraph you're in (Markdown; in Write mode, in a list just the item you're in)
  - **Typewriter scrolling**: the line you're typing on stays in the middle (Markdown)
  - **Session goal**: 250 to 2000 words, or 15 to 60 minutes, with a thin progress line along the bottom
  - **Focus soundtrack**: starts the music when you go in and stops it when you leave (only if it started it)
  Tabs keep their own edit/split/preview setting; Focus shows the editor while it's on, or stays in Write mode (without
  the toolbar) if the tab is in Write. There `Esc` first closes the find bar or a menu, then leaves Focus.
- Collapsible left side (`Ctrl+B`) and right side (`Ctrl+Shift+B`).
- Custom dark chrome, Windows 11 rounded corners, per-monitor DPI.
- **Settings** (`Ctrl+,`): five sections, a line explaining each setting, and a search box (`Ctrl+F`).
- **Themes**: Night, Daylight, Ember, Frost, Moss and High Contrast, switched live (View → Theme, the palette, or Settings),
  plus any accent colour. One theme file colours the UI, the code editor and the Markdown preview together.
  Custom themes are `.json` files in `%AppData%\BadVault\themes`; start with `"base": "Night"` and list only
  what differs. Built-in themes are unit-tested for WCAG contrast.
- **Safe saving.** Saves are atomic (temp file + swap), so a crash can't leave a half-written note.
  Unsaved text is mirrored to a draft and recovered after a crash; Ctrl+Z after recovery shows the saved version.
- **Local history** (File → History, Ctrl+Shift+H): earlier versions are kept before saves overwrite a file
  (at most every 10 minutes), whenever a file changes outside BadVault, and before restores and link updates.
  See what changed since any version and restore it as an undoable edit.
- Errors are logged to `%AppData%\BadVault\errors.log`. Startup failures show the error instead of vanishing.

---

## Keyboard cheat sheet

| Keys | Action |
| --- | --- |
| `Ctrl+P` / `Ctrl+Shift+P` | Quick open / command palette |
| `Ctrl+N` / `Ctrl+Shift+N` | New note / new file |
| `Ctrl+Shift+D` | Today's daily note |
| `Ctrl+Shift+O` | Open vault |
| `Ctrl+S` / `Ctrl+Shift+S` | Save / save all |
| `Ctrl+W` / `Ctrl+Shift+T` | Close tab / reopen closed tab |
| `Ctrl+E` | Markdown: edit → split → preview → write |
| `Ctrl+Shift+F` | Search vault |
| `Ctrl+Shift+E` / `Ctrl+Shift+M` | Explorer / music panel |
| `F11` / `Ctrl+Shift+F11` | Zen mode / Focus mode (`Esc` leaves Focus) |
| `Ctrl+B` / `Ctrl+Shift+B` | Left side / right side |
| `Ctrl+Alt+Space` | Play / pause what played last, music or video |
| `Ctrl+Alt+←/→` | Music previous / next |
| `Ctrl+Alt+D` | Draw a sketch into the note |
| `Ctrl+Alt+T` / `Ctrl+Alt+P` | Link this moment of the video / a picture of it, into the note |
| `Ctrl+,` | Settings |
| `F2` / `Del` (in tree) | Rename / delete |

---

## Project map (for whichever AI inherits this mess)

```
src/BadVault/
  App.xaml(.cs)              startup, global error handler
  Themes/                    Colors.xaml (the palette), Controls.xaml (every control style)
  Highlighting/*.xshd        syntax colours (embedded resources)
  Assets/preview.html        markdown preview page (CSS + JS bridge)
  Assets/write.*             Write mode page + bundle, BUILT from web/write (don't edit by hand)
  Themes/Builtin/*.json      the built-in themes (UI + syntax colours)
  Services/ThemeService.cs   applies a theme live; Theme.cs resolves/derives colours
  Diagnostics/SmokeTest.cs   --smoke-test mode used by CI (screenshots + report)
  Services/
    AppSettings.cs           everything persisted (%AppData%\BadVault\settings.json)
    VaultService.cs          note index, tags, links, search, file watcher
    MarkdownRenderer.cs      markdown → HTML (wiki links, tags, callouts, code colouring)
    LanguageService.cs       extension → language, highlighting registration
    AudioEngine.cs           NAudio: decoders → Audio/PlaybackChain (gapless, fades) → WASAPI
    Audio/PlayOrder.cs       What plays next: up next queue, list order, shuffle, repeat
    Audio/Equalizer.cs       10-band EQ and its presets; Audio/Loudness.cs: LUFS meter, levelling maths, limiter
    LoudnessLibrary.cs       Measured loudness per track (loudness.json), filled in by LoudnessScanner in the background
    Video/                   VideoEngine (Windows' player), VideoCanvas (its frames into WPF), VideoFormats
    MusicLibrary.cs          The songs in your music folders and their tags (music.json), updated by a background scan
    SongArranger.cs          The song list's order and its month / folder headings
    SongStats.cs             Ratings, play counts, last played (music-stats.json): back this up, with playlists/ and smart-collections.json
    Playlists.cs             .m3u8 reading and writing, and the playlists folder; SmartCollections.cs: rules
    TagWriter.cs             Safe tag writing and exact undo (tag-undo/); the only code that changes music files
    MediaControls.cs         Windows media controls (SMTC): media keys, volume overlay, artwork
  Editor/
    EditorController.cs      smart typing: pairs, Enter, completion, line commands
    Completion.cs            keywords, snippets, Roblox API words
    FoldingStrategies.cs     folding for each language
    Highlighters.cs          bracket match + occurrence highlight
    OutlineProvider.cs       outline panel symbols
  ViewModels/                MVVM (CommunityToolkit.Mvvm): Main, Document, Music, Video, CommandPalette, …
  Views/                     MainWindow, DocumentView (editor + WebView2), dialogs, palette, MiniPlayer
  Views/DocumentView.Write.cs  Write mode host: loads the note into the page, applies its edits as a TextPatch
  Views/Panels/              the side panels (one UserControl each; moved around, never re-created)
  Views/DockManager.cs       puts panels where Services/PanelLayout.cs says: left, right or a PanelWindow
  Controls/PanelHeader.cs    every panel's title row: ⋯ menu, drag to move
SampleVault/                 try-me vault
web/write/                   Write mode source (Milkdown). `npm ci && npm test && npm run build`, commit Assets/write.*
  src/editor.js              Milkdown with preserve-source; src/escaping.js, separators.js keep the Markdown as you wrote it
  test/corpus/*.md           round-trip corpus: unedited notes must come back byte-identical (CI runs this)
```

Rules of thumb: view models never touch AvalonEdit; `DocumentView` + `/Editor` own all editor plumbing.
Overlays are separate windows (palette, find/replace, dialogs) because WebView2 always draws on top of WPF content.

Dependencies: AvalonEdit, Markdig, Microsoft.Web.WebView2, TagLibSharp, CommunityToolkit.Mvvm.
