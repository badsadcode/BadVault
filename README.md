# 📚 Grimoire

**Notes, code and a soundtrack in one window.**
A WPF knowledge vault + code editor (C#, Lua, Luau, HTML and friends) with a built-in music player.
Made at **Bad Ideas Works**, where bad ideas receive suspiciously serious engineering.

---

## Running it

Requirements: **Windows 10/11**, the **.NET 10 SDK**, and the **WebView2 runtime** (ships with Windows 11 and current Windows 10; only the Markdown preview needs it).

```bash
dotnet run --project src/Grimoire
```

Or open `Grimoire.sln` in Visual Studio / Rider and press F5.
To make a standalone build: `dotnet publish src/Grimoire -c Release -r win-x64 --self-contained false -o publish`

First time? **File → Open vault…** and pick the included `SampleVault` folder. It shows off most features.

You can also pass a path: `Grimoire.exe C:\Notes` opens a folder as the vault, `Grimoire.exe script.lua` opens a file.

---

## What it does

### 🗂 Vault
- Any folder is a vault. Notes are plain `.md` files, nothing proprietary.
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
- Edit / **Split (live preview)** / Preview modes (`Ctrl+E`), with scroll sync.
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

### 🎵 Music player
- Add folders (remembered between runs) or files, or just drag audio onto the window.
- mp3, wav, wma, m4a/aac, flac (anything Windows Media Foundation can decode).
- Album art and tags via TagLib, shuffle, repeat off/all/one, seek, volume/mute, filter.
- Mini player with animated equalizer in the status bar; media keys work while the app is focused.

### ⚡ Quality of life
- **Command palette** `Ctrl+P` (files), `Ctrl+Shift+P` (commands). Prefixes: `>` commands, `#` tags, `@` symbols in file, `:` line, `!` music.
- Tabs keep their own undo, scroll, folding and preview. Middle-click closes. `Ctrl+Tab` cycles. `Ctrl+Shift+T` reopens.
- Auto-save (configurable), session restore (vault, tabs, window, panel sizes, volume).
- Zen mode (`F11`), collapsible sidebar (`Ctrl+B`) and right panel (`Ctrl+Shift+B`).
- Custom dark chrome, Windows 11 rounded corners, per-monitor DPI.
- Errors are logged to `%AppData%\Grimoire\errors.log` instead of crashing.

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
| `Ctrl+E` | Markdown: edit → split → preview |
| `Ctrl+Shift+F` | Search vault |
| `Ctrl+Shift+E` / `Ctrl+Shift+M` | Explorer / music panel |
| `Ctrl+B` / `Ctrl+Shift+B` / `F11` | Sidebar / right panel / zen |
| `Ctrl+Alt+Space`, `Ctrl+Alt+←/→` | Music play-pause / previous / next |
| `Ctrl+,` | Settings |
| `F2` / `Del` (in tree) | Rename / delete |

---

## Project map (for whichever AI inherits this mess)

```
src/Grimoire/
  App.xaml(.cs)              startup, global error handler
  Themes/                    Colors.xaml (the palette), Controls.xaml (every control style)
  Highlighting/*.xshd        syntax colours (embedded resources)
  Assets/preview.html        markdown preview page (CSS + JS bridge)
  Services/
    AppSettings.cs           everything persisted (%AppData%\Grimoire\settings.json)
    VaultService.cs          note index, tags, links, search, file watcher
    MarkdownRenderer.cs      markdown → HTML (wiki links, tags, callouts, code colouring)
    LanguageService.cs       extension → language, highlighting registration
    AudioEngine.cs           MediaPlayer wrapper
  Editor/
    EditorController.cs      smart typing: pairs, Enter, completion, line commands
    Completion.cs            keywords, snippets, Roblox API words
    FoldingStrategies.cs     folding for each language
    Highlighters.cs          bracket match + occurrence highlight
    OutlineProvider.cs       outline panel symbols
  ViewModels/                MVVM (CommunityToolkit.Mvvm): Main, Document, Music, CommandPalette, …
  Views/                     MainWindow, DocumentView (editor + WebView2), dialogs, palette
SampleVault/                 try-me vault
```

Rules of thumb: view models never touch AvalonEdit; `DocumentView` + `/Editor` own all editor plumbing.
Overlays are separate windows (palette, find/replace, dialogs) because WebView2 always draws on top of WPF content.

Dependencies: AvalonEdit, Markdig, Microsoft.Web.WebView2, TagLibSharp, CommunityToolkit.Mvvm.
