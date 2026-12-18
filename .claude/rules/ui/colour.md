---
paths:
  - "**/*.razor"
  - "**/*.razor.cs"
  - "**/*.css"
  - "**/Theme/*.cs"
---

# Colour

Use Primary only if someone can act on the thing, or it shows where they are. Otherwise don't.

| Colour | Use for |
| --- | --- |
| `Primary` | Main action, links, active navigation, selection, focus, main chart line |
| `Secondary` | Neutral actions: Filter, Export, Cancel |
| `Tertiary` | Target price line and its label on charts, nothing else |
| `Success` | Price fell, below target |
| `Error` | Price rose, failed check, invalid field, destructive button |
| `Warning` | Checks paused, budget nearly used |
| `Info` | Something to review that isn't a problem |
| `Dark` | Neutral toasts only |

- Headings use `TextPrimary`, never `Primary`.
- Never use `Primary` for status, decoration, the app bar or large backgrounds.
- Get colours from `Color.*` parameters or `var(--mud-palette-*)`. Hex values belong only in `PounceTheme.cs`.
- Pages are `Background`; cards, tables and dialogs are `Surface`.
- Put tinted chips and alerts (`Variant.Text`) on `Surface`, not directly on `Background`. Success and Warning fail contrast there in light mode.
- Field borders use `LinesInputs`. `Divider` is too faint to mark a control.
- Cards use `Outlined="true"` and `Elevation="0"`. Only menus, dialogs and toasts have shadows.
- `PounceTheme.EyeGold` is fill-only in light mode. Never use it there for text or icons.
- Text needs 4.5:1; icons, borders and focus outlines need 3:1. Calculate it, don't judge by eye.
