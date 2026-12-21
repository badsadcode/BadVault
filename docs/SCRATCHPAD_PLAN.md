# Scratchpad: plan

Status: planned (2026-12-21), nothing built yet. Roadmap item 8 in `HANDOFF.md`.

A quick place to type something without making a note first: a phone number, a thought in the middle of something else,
a line from a video, a list for today. No name to think of, no folder to pick, nothing to save. Later, what's worth
keeping becomes a note with one click; the rest can just stay there, or go.

## The idea: scraps

Not one long page but **scraps**: small cards, newest on top.

- At the top there's always an empty box with the cursor in it. Type, and it's kept. `Ctrl+Enter` (or clicking away)
  finishes the scrap, and the box is empty again for the next one.
- Every scrap can be changed later, **pinned** (stays on top, never tidied away), copied, deleted, or turned into a note.
- One long page gets messy fast, and it's hard to say which part should become a note. With scraps that's one click on one
  card. (This is question 1 below: a single page is simpler, if Tom prefers that.)

What a scrap is: plain Markdown text, the time it was made, and whether it's pinned. Links, `#tags`, `[[note links]]` and
time links from the video player work in it, because it's the same Markdown as everywhere else.

## Where it lives

- **On screen:** a **Scratchpad** panel with its own icon (`scratchpad`), like Music and Video: on the left or right, or
  in its own window that can stay on top. `Ctrl+J` ("jot") opens it with the cursor in the empty box, from anywhere in
  BadVault, and `Esc` goes back to where you were.
- **On disk:** `scratchpad.json` in BadVault's own folder (next to `settings.json`), not in the vault. So it works
  before any vault is open, survives switching vaults, and doesn't fill the vault with half-thoughts.
  Written the safe way (`AtomicFile`) a moment after each change, with a copy in history like notes have, so nothing typed
  is ever lost, not even when BadVault crashes. (This is question 2: inside the vault instead, if Tom syncs the vault to a
  phone.)

## Slices (in order)

### 1. The pad
- The panel, the empty box on top, scraps below, newest first; pinned ones above the rest.
- Autosave, history, and the crash-safe draft for the box being typed in.
- On a scrap: pin/unpin, copy, delete (with *Undo* for a few seconds), edit in place.
- `Ctrl+J`, *View → Scratchpad*, the command palette. Search in the panel filters scraps as you type.
- The small Markdown editor that notes use (AvalonEdit with Markdown colours), not a plain text box, so lists, `[[links]]`
  completion and pasting pictures behave the same. *Size: M.*

### 2. From scrap to note
- **Make it a note:** a new note in the vault's `Inbox` folder (a setting), named after its first line, opened in a tab.
  The scrap goes (*Undo* brings it back).
- **Add to today's note:** appended under "📝 Notes" in the daily note (or at its end), with the time.
- **Add to the open note:** at its cursor, like the video's time links.
- Several scraps selected: one note with all of them, oldest first.
- Pictures pasted into a scrap are kept in BadVault's folder, and move into the vault's attachments when the scrap becomes
  a note. *Size: M.*

### 3. From anywhere
- **A key that works while BadVault is in the background** (Windows' `RegisterHotKey`): a small box pops up on top of
  whatever you're doing, you type, `Enter` keeps it as a scrap, `Esc` closes. BadVault comes forward only if you ask it
  to. Works while BadVault is minimized; not when it's closed (question 3 is about that).
- The key is chosen in *Settings → Scratchpad*; BadVault says so if another program already has it.
- Drop text, a link or a file on the panel: a scrap with it.
- Never while a game is in full screen: the box waits until you leave it. *Size: M.*

### 4. Scraps and the rest of BadVault (very BadVault)
- Time links and pictures from the video (`T`, `S`) go into a scrap when no note is open, instead of "open a note first".
- **Now playing** into a scrap or a note: the song and its place, `♫ Song – Artist (1:23)`.
- Scraps show up in the command palette (`~` searches them) and in *Search in vault*.
- Tidying: unpinned scraps older than 30 days fold into "Older", by month. Nothing is ever deleted by itself. *Size: S–M.*

## Not planned
Syncing, sharing, reminders and alarms, folders or categories for scraps (that's what notes are for), formatting beyond
Markdown.

## Questions for Tom

None of these hold up slice 1; the first answer is what happens unless Tom says otherwise.

1. **Scraps or one page?** Scraps (cards, each can become a note), or one long page like Notepad?
2. **Where on disk?** In BadVault's own folder (works without a vault, keeps the vault tidy), or a `Scratchpad.md` in the
   vault (seen by Obsidian and by anything that syncs the vault to a phone)?
3. **From anywhere, also when BadVault is closed?** That needs BadVault to stay in the tray (next to the clock) after its
   window is closed. Default: no, only while BadVault runs.
4. **Which key from anywhere?** It can't be `Ctrl+Alt` with a letter that gives a Polish character with AltGr (a, c, e, l,
   n, o, s, x, z). Proposal: `Win+Alt+J`, changeable in Settings.
