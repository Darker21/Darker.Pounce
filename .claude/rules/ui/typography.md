---
paths:
  - "**/*.razor"
  - "**/*.razor.cs"
  - "**/*.css"
  - "**/Theme/*.cs"
---

# Typography

Nunito in 400, 600, 700 and 800 only. Sizes and weights come from `PounceTheme.cs`; never set them in a component.

| `Typo` | Use for |
| --- | --- |
| `h1` | Page title, exactly one per page |
| `h2` | Page section, large alert heading |
| `h3` | Card heading |
| `h4` | Heading inside a card |
| `subtitle1` | Key line under a heading |
| `subtitle2` | Labels above values |
| `body1` | Default text |
| `body2` | Supporting text |
| `caption` | Chart labels, timestamps. Smallest size allowed (14px) |

- Don't use `h5`, `h6`, `overline` or `button` yourself.
- `Typo` sets the look, `HtmlTag` sets the meaning: `<MudText Typo="Typo.h3" HtmlTag="h2">`. Never skip a heading level to get a size.
- Use `MudText`, not raw `<h1>` or `<p>`.
- Bold inside body text: `pounce-strong`, only for the one thing that matters, such as the best price.
- Put prices in `pounce-price`.
- No italics, all capitals, or underlining anything except links.
- Fields use `subtitle1`, table headers `subtitle2`, cells `body2`. Changing those in the theme changes the components.
