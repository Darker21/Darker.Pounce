---
paths:
  - "**/*.razor"
  - "**/*.razor.cs"
  - "**/*.css"
  - "**/Theme/*.cs"
---

# Status, prices, toasts and logo

## Status chips
`Variant.Text`, default size, always with `Icon`: Below target `Success`, 1 shop to match `Info`, Checks delayed and Checks paused `Warning`, No longer found and Check failed `Error`. Use Checks delayed when the reason isn't known. Waiting and Expired are `Variant.Outlined` with `Color.Default`.

## Prices
- Format as `£1,280.00`, always two decimal places.
- A fall is `Success` with ↓ and −. A rise is `Error` with ↑ and +.
- With no number, write "No change" or "Unknown". Never £0.00 or a bare dash.

## Toasts
Every destructive action gets an Undo toast, even after a confirmation. Always use the shared one, which shows for 10 seconds and stays open while the mouse or keyboard focus is on it:

```csharp
UndoToast.Show(Snackbar, this, "Watch deleted", () => UndoDeleteAsync(watchId)); // the server accepts the undo for 60 seconds
```

When a button disappears because it was used, such as Delete or Undo, move keyboard focus somewhere sensible. If the server refuses an undo as too late, tell the person.

Never put anything in a toast that the person needs to keep. Use `MudAlert`.

## Loading, empty and error
- Use `MudSkeleton` in the shape of the content, not a full-page spinner.
- Empty lists say what will appear and offer the action that fills them.
- Errors say what went wrong and what to do next. Never show exception text.

## Logo and companion
- Files are in `wwwroot/brand`. Use the `light` or `dark` version to match the mode.
- The logo is at least 32px tall. Use `icon` when the word won't fit and `icon-small` under 32px.
- Never recolour, stretch or redraw any of them, or type the logo as text.
- The companion cat is only for a target being reached, empty lists, first-time setup and full-page errors. Once per page at most, on its own `Background`-coloured tile when the panel is tinted.
