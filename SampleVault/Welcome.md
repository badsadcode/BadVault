---
tags: [start-here]
---
# Welcome to Grimoire

A vault is just a folder. Notes are plain `.md` files, so nothing is locked in. #grimoire

> [!tip] First moves
> Press **Ctrl+P** to jump anywhere, **Ctrl+Shift+P** for every command,
> and **Ctrl+E** to cycle *edit → split → preview*.

## Linking ideas
- Link notes with double brackets: [[Bad Ideas Backlog]]
- Links to notes that don't exist yet are dimmed, like [[The Next Big Thing]]. Click to create it.
- Ctrl+click a link in the editor to follow it. Backlinks show in the right panel.
- Tag anything with #tags, even nested ones like #roblox/scripting

## Tasks
- [x] Open the sample vault
- [ ] Click this checkbox in the preview (it edits the source!)
- [ ] Press **Ctrl+Shift+D** for today's daily note

## Code blocks get real highlighting
```lua
local function greet(name)
    return `Hello, {name}!`  -- Luau string interpolation
end
```

```csharp
public record Idea(string Name, int Badness) => Badness > 9000;
```

| Shortcut | What it does |
| --- | --- |
| `Ctrl+/` | Toggle comment |
| `Alt+↑/↓` | Move line |
| `Ctrl+D` | Duplicate line |

> [!warning]
> Side effects may include an alarming number of half-finished projects.
