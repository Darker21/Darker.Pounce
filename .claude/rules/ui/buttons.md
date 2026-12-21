---
paths:
  - "**/*.razor"
  - "**/*.razor.cs"
  - "**/*.css"
  - "**/Theme/*.cs"
---

# Buttons

Order: Primary before Secondary, then Filled before Outlined before Text.

| Level | Parameters | Use for |
| --- | --- | --- |
| 1 | `Variant.Filled`, `Color.Primary` | The one main action. Maximum one per page or dialog |
| 2 | `Variant.Outlined`, `Color.Primary` | A real alternative to the main action |
| 3 | `Variant.Outlined`, `Color.Secondary` | Tools: Filter, Export |
| 4 | `Variant.Text`, `Color.Secondary` | Cancel, Show more |
| Destructive, on a page | `Variant.Outlined`, `Color.Error` | Opens the confirmation |
| Destructive, in the dialog | `Variant.Filled`, `Color.Error` | Goes through with it |

- Never use `Filled` with `Secondary`, or `Success`, `Warning`, `Info` or `Tertiary` on a button.
- Always set `Variant` and `Color`. MudBlazor defaults to `Text` and `Default`.
- Leave `Size` at `Medium` (44px tall). Set `DropShadow="false"`.
- In dialogs, put Cancel first and the main action last.
- Navigation is a link (`MudLink` or `Href`). Actions are buttons.
- Labels start with a verb and name the result: "Delete watch", not "OK".
- `MudIconButton` needs an `aria-label` and a `MudTooltip`.
- To pause a button that has focus, set `aria-disabled="true"` and ignore clicks instead of `Disabled`, which drops keyboard focus to the top of the page. `pounce.css` greys it out.

```razor
<MudButton Variant="Variant.Text" Color="Color.Secondary" DropShadow="false" OnClick="Cancel">Cancel</MudButton>
<MudButton Variant="Variant.Filled" Color="Color.Primary" DropShadow="false" OnClick="SaveAsync">Save target</MudButton>
```
