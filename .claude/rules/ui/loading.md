---
paths:
  - "**/*.razor"
  - "**/*.razor.cs"
  - "**/*.css"
---

# Loading

This replaces the loading line in `feedback.md` wherever the two differ.

| Wait | Show |
| --- | --- |
| Under a second | Nothing |
| Content whose layout is known, such as the watch list | `MudSkeleton` in the shape of the content |
| App start, or a wait of a second or more with no known layout, such as searching shops | `<PounceLoader Label="Searching 3 shops" />` |
| Inside a button or a space under 64px wide | Small, indeterminate `MudProgressCircular` |

- `PounceLoader` is the companion cat: its eyes spin to dollar signs and its tail flicks.
- Always give it a label that says what is happening.
- It counts as the companion's one appearance on the page, so never show it next to another companion.
- Never recolour it, change its timing or edit its SVG.
