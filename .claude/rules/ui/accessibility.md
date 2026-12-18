---
paths:
  - "**/*.razor"
  - "**/*.razor.cs"
  - "**/*.css"
  - "**/Theme/*.cs"
---

# Accessibility

Required: WCAG 2.2 AA, in light and dark mode.

- Never use colour alone. Status has an icon and words; price changes have an arrow and a sign.
- Never remove focus outlines. MudBlazor strips them and `pounce.css` restores them, so load it after `MudBlazor.min.css`.
- Everything works by keyboard in reading order. No click handlers on `div`, `span` or table rows without a real button or link inside.
- Targets are 44 by 44px, never under 24 by 24px.
- Every field has a visible `Label`. Never use a placeholder as the label.
- Errors go next to the field and say how to fix it. Keep what the person typed.
- One `h1` per page, no skipped levels, and a unique `<PageTitle>`.
- `index.html` has `lang="en-GB"`. The router uses `<FocusOnNavigate Selector="h1" />`.
- `MudLink` in or near text uses `Underline="Underline.Always"`. MudBlazor only underlines on hover.
- Dialog titles and tooltips are extra help. Never put essential information only in a tooltip.
- Meaningful images have `alt` text; decorative ones have `alt=""`.
- Charts have a one-sentence text summary and their figures available as text.
- Pages work at 320px wide and 200% zoom. Only tables and charts may scroll sideways.
- Dragging always has a button alternative. Movement respects `prefers-reduced-motion`.
