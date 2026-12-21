# BadVault icons: what we need

**Status: the whole set arrived and is in the app (139 icons, 4 of the 7 pictures).** This page stays as the brief for new
or improved ones. To add or change an icon: put the SVG in `assets/icons/`, run `python tools/build_icons.py`
(it makes the icon font, the names in `Icons.cs` and Write mode's copies), commit the results.

- Could be better: `links` (two overlapping shapes that read as a knot at 18 px; the Links panel uses `web-link` for now).
- Waiting for a decision: `app-16`, `app-24` and `app-32` show a vault wheel, the larger app icon shows a "B".
- Waiting for their feature: most of section D.

BadVault draws its icons with Windows' own icon font (78 different symbols today). That works, but several symbols do
double or triple duty, the code languages share one symbol, and it looks slightly different on Windows 10 and 11.
Our own set fixes all three. **Icons can arrive in any order and any amount**: each one replaces its font symbol, the
rest stay as they are.

## The files

| | Interface icons (sections A to D) | Pictures (section E) |
|---|---|---|
| Format | **SVG** | SVG, or PNG with a transparent background |
| Canvas | `viewBox="0 0 24 24"`, drawing inside the middle 20 × 20 | see the table |
| Line | 2 units wide, round ends and corners | free |
| Colour | **one colour only**, pure black; BadVault recolours it for each of its themes | full colour |
| Not allowed | gradients, shadows, text, embedded bitmaps, a background | text |
| Name | as in the tables, e.g. `smart-collection.svg` | as in the table |
| Folder | `assets/icons/` in the repo, or just send a zip | `assets/pictures/` |

- **The size that matters is 14 to 16 pixels.** That's how small most are shown. One idea per icon, at least 2 units
  between lines, no fine detail. If it can't be recognised at 16 px, simplify it.
- They are shown light on dark *and* dark on light, so the shape alone has to carry it.
- "Filled" versions have the same outline as their partner, only solid.
- **No SVG?** A PNG also works: 512 × 512, black on transparent, one icon per file. It gets a little softer when small.
- Drawn from scratch, or with a licence that allows it: the repo is the product. No logos of languages or brands.

## A. First: these are missing or misleading today (21)

| File | Where | Today's problem / idea |
|---|---|---|
| `playlist` | Music: playlists | a generic list; lines with a note |
| `smart-collection` | Music: collections that fill themselves | shares the lightning bolt with "surprise me"; a list with a spark |
| `surprise` | Mini player: play a random song | a lightning bolt; a die or a gift |
| `random-note` | Open a random note | shares the shuffle arrows; a page with a die |
| `up-next` | Music: up next | no icon at all; a list with an arrow into it |
| `music-folder` | Add a music folder | same as "new folder"; a folder with a note |
| `equalizer` | Equalizer and loudness | three sliders |
| `template` | Insert a template | same as "new file"; a page with dashed parts |
| `focus-mode` | Focus mode | glasses; a page between two brackets, or a candle |
| `zen-mode` | Zen mode | same as "full screen"; something calm |
| `goal` | Focus goal | a flag or target |
| `history` | Earlier versions of a note | shares the clock with "recent vaults"; a page with a clock |
| `vault` | Open / recent vaults | a plain folder; **the BadVault door**, simplified from the app icon |
| `callout` | Write mode: tip and warning boxes | a box with "i" |
| `wiki-link` | Link to another note | same as a web link; two pages joined |
| `lang-lua` | File icon | Lua, Luau, C#, JavaScript and XML all show the same brackets. A moon |
| `lang-luau` | File icon | a tilted square with a moon or dot |
| `lang-csharp` | File icon | a hexagon with # |
| `lang-javascript` | File icon | a square with a curly brace |
| `lang-xml` | File icon | angle brackets `< / >` |
| `tag-edit` | Music: edit song tags (being built now) | a tag with a pencil |

## B. The rest of today's set (for one consistent style)

**Files and notes:** `note` `file` `folder` `folder-open` `new-note` `new-file` `new-folder` `open-file` `save`
`rename` `delete` `reveal` (show in Explorer) `copy` `cut` `paste` `copy-path` `image` `lang-markdown` `lang-html`
`lang-css` `lang-json`

**Getting around:** `search` `find-replace` `command` (palette) `go-to-line` `daily-note` `timestamp` `outline` `links`
`tag` `explorer` `heading` `code-class` `code-function` `code-method` `comment`

**Window and panels:** `settings` `theme` (palette) `sidebar-left` `sidebar-right` `move-left` `move-right` `pop-out`
`dock-back` `preview` (eye) `edit` (pencil) `split` `more` (three dots) `close` `add` `check` `undo` `redo` `refresh`
`collapse-all` `chevron-down` `chevron-right` `chevron-up` `back` `typewriter`

**Music:** `music` `play` `pause` `previous` `next` `shuffle` `repeat` `repeat-one` `volume-off` `volume-low`
`volume-medium` `volume-high` `star` `star-filled` `sort` `import` `export`

*Minimise, maximise and restore stay as Windows draws them: people expect those.*

## C. Write mode's toolbar (it has simple ones now)

`bullet-list` `numbered-list` `checklist` `quote` `code-block` `inline-code` `web-link` `insert-image` `table` `divider`
`row-above` `row-below` `column-left` `column-right` `row-delete` `column-delete` `table-delete`

## D. Coming later

| For | Files |
|---|---|
| Tag editor, slice 6 | `artwork` `artwork-add` `artwork-remove` `undo-changes` |
| Music organizer, slice 7 | `organize` (files into folders) `rename-pattern` `conflict` |
| More music views | `album` `artist` `genre` `calendar-month` |
| Video player | `video` `fullscreen` `fullscreen-exit` `subtitles` `speed` |
| Sketchpad (draw a sketch; `scratchpad` may serve as its icon) | `sketch` `pen` `highlighter` `eraser` `eraser-rub` `lasso` `line` `arrow` `box` `circle` `text-label` `grid` `clear` `colour` `pen-width` |
| A note with its own soundtrack | `note-music` |
| Messages | `info` `warning` `error` `success` |

Only the first two rows are scheduled. The others are on the roadmap or ideas, and may change.

## E. Pictures (full colour, may have character)

The app icon exists and is good (512 px, plus a Windows icon from 16 to 256 px). Nice to have:

| File | Size | Where |
|---|---|---|
| `app-16`, `app-24`, `app-32` | exact pixels | the app icon redrawn simpler, so it stays crisp in the taskbar |
| `empty-vault` | 480 × 320 | the start screen before any vault is open |
| `empty-music` | 480 × 320 | "No music yet" |
| `empty-playlist` | 480 × 320 | an empty playlist |
| `no-artwork` | 600 × 600 | songs without a cover, behind the player; calm, dark, no text |

They must work on a dark and a light background. BadVault's own colours: violet `#A78BFA`, sky blue `#7DD3FC`,
background `#12151D`, text `#D8DEEA`.

## If you only do a few

1. `playlist` `smart-collection` `up-next` `surprise` `equalizer` `music-folder`: the music player gains the most.
2. The five `lang-` icons: they're seen all day in the file tree.
3. `vault` and `focus-mode`: the app's own personality.

**Good test:** send two or three first. I'll put them in the app and send back a screenshot at real size, before you
draw the rest.
