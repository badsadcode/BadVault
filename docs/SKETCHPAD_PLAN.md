# Sketchpad: plan

Status: all four slices built (2026-12-24). Roadmap item 8 in `HANDOFF.md`.

A small place to draw a quick sketch: a layout idea, an arrow on a screenshot, a level map, a doodle. Saved as a picture,
or straight into a note at the cursor. Mouse, pen or touch.

## How it works

- **WPF's own `InkCanvas`** does the drawing: smooth lines, pen pressure, the pen's eraser end, touch, and erasing whole
  lines or parts of them. Nothing to download.
- **A sketch is a PNG** that any program can show, with BadVault's lines kept inside it (a text chunk in the PNG holding
  the strokes in Windows' own ink format). So it stays one file, and opening it in BadVault again gives back every line to
  move, recolour or erase, not just pixels.
- **Into a note** it goes like a pasted picture: saved in the attachments folder as `Sketch 2026-12-21 14.30.png`, with
  `![[Sketch 2026-12-21 14.30.png]]` at the cursor (in Edit, Split, Preview and Write).

## Slices (in order)

### 1. Draw and save ✅
- A **Sketchpad window**: the paper in the middle, tools along the top. It opens from *Edit → Insert sketch*, Write's
  toolbar, the command palette and `Ctrl+Shift+K`; it remembers its size and place.
- Tools: **pen** (three widths), **highlighter**, **eraser** (whole lines, or by rubbing), **select** (lasso: move,
  resize, delete). Eight colours that look right on paper, plus a custom one.
- Undo and redo (`Ctrl+Z`, `Ctrl+Y`), *Clear*, the paper's size (fits the window, or a fixed 16:9 / square / A4-ish).
- **Done** puts it into the note that was in front, at its cursor. **Save as picture…** anywhere else. Closing with
  something drawn asks first.
- The PNG keeps the strokes inside; it's cropped to what was drawn plus a margin, so a small doodle isn't a huge picture.
  *Size: M.*

**Built as planned, with:** `Ctrl+Alt+D` (not `Ctrl+Shift+K`: the editor deletes lines with that). Tools are words until
Tom's icons come. Paper and see-through sit in the bottom bar. Every change is a draft too (`sketch-draft.isf`), so a crash
loses nothing: the next Sketchpad starts with it. Keys in the window: P, H, E, R, L for the tools, 1–3 widths, `Ctrl+A`
picks everything, `Ctrl+Enter` puts it in the note, `Ctrl+S` saves as, `Esc` closes (asking first when something's drawn).
A new colour with lines picked recolours them, as one undo step.

### 2. Edit again, draw on pictures ✅
- **Open a sketch again**: double-click it in the preview, *Edit sketch* on it in the Explorer's menu, or from Write.
  Every line comes back; saving writes the same file, and the note shows the new one.
- **Draw on any picture**: a screenshot, a photo, a picture of a video moment (`S` in the video player). The picture is the
  paper; the lines stay editable on top. The original isn't changed: it saves as `photo (sketch).png` and the note's link
  points there (question 3).
- Paste a picture (`Ctrl+V`) as the paper, or drop one on the window. *Size: M.*

**Built as planned, with:** the picture that was drawn on goes along inside the PNG, its file untouched (so such a sketch is
about as big as both together); else its lines would be in the picture *and* on it when it's opened again. Only the link that
was double-clicked gets the copy, found again by an anchor when the note changed meanwhile. Phone photos are turned the way
they say. A crash draft remembers its file and picture. A drawing bigger than the window is shown smaller. Other pictures
still open in Windows' viewer from the Explorer; our sketches open in the Sketchpad. `.svg` can't be drawn on.

### 3. Shapes and words ✅
- **Lines and arrows** (hold `Shift` for straight), **boxes**, **circles**, and **text** labels; all of them movable later.
- "Hold still to straighten": a wobbly line held at its end for a moment becomes straight, a wobbly circle round.
- A grid or dots on the paper (not saved into the picture), snapping shapes to it. *Size: M.*

**Built as planned, with:** boxes are straightened by holding still too. Undo after straightening gives the hand's line back.
Shapes are ordinary pen lines, so everything works on them. Keys: S line, A arrow, B box, C circle, T text, G grid. The three
width buttons are also the three text sizes. A text is changed with the text tool, taken away whole by the eraser, and can't be
rubbed out in part. The shape buttons draw their own little pictures, so `line`, `arrow`, `box`, `circle` and `text-label` aren't
needed as icons any more.

### 4. Very BadVault ✅
- **Sketch panel**: the pad docks like Music and Video, for doodling next to a note or a video.
- A sketch's colours follow the theme while drawing, and are saved for paper (dark lines on white) unless *Transparent*
  is chosen.
- Ideas for later, not promised: sketches with layers, a sketch per daily note, drawing over a paused video in full
  screen. *Size: S–M.*

**Built as planned, with:** one pad for the window and the panel (`Views/Sketchpad.cs`), so there's never two crash drafts. What's
opened goes to the panel when that's in sight, else to the window. In the panel, saving gives a new sheet; the main button
follows the note in front. In a narrow panel the paper's options and the other ways to save are behind *More…*. Dark paper is
a filter over the screen (`Assets/DarkPaper.hlsl`): nothing in the sketch changes, and it has a switch. Pictures and
see-through paper are always shown as they are.

## Not planned
A painting program (brushes, filters, pixel editing), drawing together with others, vector export (SVG), animation.

## Questions for Tom

None of these hold up slice 1; the first answer is what happens unless Tom says otherwise.

1. **Its own window, or a panel from the start?** Default: its own window (room to draw), the panel in slice 4.
2. **White paper or see-through?** See-through sketches vanish on a dark theme (black lines on black). Default: white paper,
   *Transparent* as a choice.
3. **Drawing on a picture:** keep the original and save a copy (default), or draw onto the picture itself?
4. **A pen tablet or a touch screen?** Pressure and the pen's eraser come free with `InkCanvas`; if there's a device, I'll
   test them on it.

## Icons it will need (for Tom's set)
`sketch` (the feature itself; the unused `scratchpad` icon may already do), `pen`, `highlighter`, `eraser`,
`eraser-rub`, `lasso`, `grid`, `clear`, `colour`, `pen-width`.
Until then, slice 1 uses what's there or plain shapes.
