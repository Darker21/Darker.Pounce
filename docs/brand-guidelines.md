<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../src/Pounce.Web/wwwroot/brand/logo/pounce-logo-dark.svg">
  <img alt="Pounce" src="../src/Pounce.Web/wwwroot/brand/logo/pounce-logo-light.svg" height="72">
</picture>

# Pounce brand guidelines

How Pounce looks, reads and behaves, for people and for Claude Code. The exact values live in [`PounceTheme.cs`](../src/Pounce.Web/Theme/PounceTheme.cs) and [`pounce.css`](../src/Pounce.Web/wwwroot/css/pounce.css). If this document and the theme ever disagree, fix whichever is wrong in the same change.

The [sample screens](screens) show the rules in use. Their products and prices are made up for illustration.

**The short version**

1. Primary means "you can act on this" or "you are here". It is never decoration.
2. One filled Primary button per view.
3. Status is always an icon and words as well as a colour.
4. Nothing smaller than 14px, and never a fixed hex value in a component.
5. Every destructive action shows an Undo toast, even after a confirmation.

## 1. Logo and companion

| Asset | Use it for | Folder in `wwwroot/brand` |
| --- | --- | --- |
| Logo: the full word | App bar, sign-in page, emails | `logo` |
| Icon: the P | App icon, avatar, anywhere the word won't fit | `icon` |
| Small icon: the P without its pupil | Anything under 32px, such as a 16px favicon | `icon-small` |
| Companion: the cat on the price line | Moments inside the app (see below) | `companion` |
| Loader: the companion with spinning eyes | Waits (see section 6) | `loader` |

- Use the `light` file on light backgrounds and the `dark` file on dark ones. Use `black` or `white` only where colour isn't possible, such as a Discord webhook avatar or print.
- Show the logo at least 32px tall. Below that, use the icon.
- Leave clear space around the logo equal to the width of the P's stem.
- Don't recolour, stretch, rotate, outline or add effects, and don't retype the word in Nunito. The lettering is drawn.

**The companion is not the logo.** Use it once on a page at most, and only for:

- a product reaching its target price ("Time to pounce")
- empty lists and first-time setup
- "page not found" and other full-page errors

Don't put it in navigation, tables, forms, confirmations or budget warnings. On a tinted panel, sit it on its own `Background`-coloured tile, because the dark version is only 2.54:1 against the green tint.

## 2. Colour

### What each colour is for

| Theme colour | Light | Dark | Use it for | Never for |
| --- | --- | --- | --- | --- |
| `Primary` | `#0B6477` | `#5FC3D6` | The main action, links, the current page, selected items, keyboard focus, the main line on a chart | Headings, decoration, large background areas, status |
| `Secondary` | `#4A5F69` | `#A9BCC6` | Neutral actions: Filter, Export, Cancel | The main action |
| `Tertiary` | `#7A5C00` | `#FFC531` | The target price line and its label on charts | Buttons, warnings |
| `Success` | `#2B7A2E` | `#7BD17F` | Price fell, below target | Buttons |
| `Error` | `#B81A3F` | `#FF8A9B` | Price rose, a check failed, invalid fields, destructive buttons | Emphasis |
| `Warning` | `#AD4E00` | `#FFA04D` | Checks paused, budget nearly used | Ordinary information |
| `Info` | `#2F5FC4` | `#93AEFF` | Something to review that isn't a problem, such as a shop to match | Links |
| `Dark` | `#10242B` | `#E8F0F2` | Neutral toasts only | Everything else |

### When to use Primary

Ask: **can someone act on it, or does it show where they are?** If neither, it isn't Primary.

| Use Primary | Don't use Primary |
| --- | --- |
| "Add products", the one main action on the page | Every button on the page |
| Links and the active navigation item | A page title or card heading: use `TextPrimary` |
| The selected row, tab or checkbox | Icons that are only there to illustrate |
| The keyboard focus outline | "Below target": that's a status, so use `Success` |
| The price line on a chart | A coloured app bar or page banner |

### Surfaces and text

| Layer | Theme colour |
| --- | --- |
| Page | `Background` |
| Cards, tables, dialogs, fields | `Surface` |
| Navigation | `DrawerBackground` |
| Main text, including all headings | `TextPrimary` |
| Supporting text, labels, resting icons | `TextSecondary`, `ActionDefault` |
| Field borders | `LinesInputs` (3:1 or better) |
| Lines between rows and around cards | `Divider` (faint, so never the only thing showing that a control exists) |

- Separate cards with a `Divider` border rather than a shadow. Keep shadows for things that float: menus, dialogs and toasts.
- Corners are 10px, from the theme. Chips are fully rounded.
- **Tinted status backgrounds go on `Surface`, not straight on `Background`.** In light mode, Success text on its tint is 4.55:1 over a white card but only 4.20:1 over the page grey, which fails. Warning does the same.
- Logo gold (`PounceTheme.EyeGold`) is fill-only in light mode. It is about 1.6:1 on white, so never use it there for text or icons.

## 3. Buttons

Pick the highest level the action deserves, then move down. **Primary comes before Secondary, and within a colour Filled comes before Outlined, and Outlined before Text.**

| Level | MudBlazor | Use it for | How many |
| --- | --- | --- | --- |
| 1 | `Variant.Filled`, `Color.Primary` | The one thing this page or dialog is for: Add products, Save | One per view |
| 2 | `Variant.Outlined`, `Color.Primary` | A real alternative to the main action: I bought it | One or two |
| 3 | `Variant.Outlined`, `Color.Secondary` | Useful tools: Filter, Export | As needed |
| 4 | `Variant.Text`, `Color.Secondary` | Backing out or low-stakes: Cancel, Show more | As needed |

**Destructive actions** sit outside the ladder:

| Where | MudBlazor |
| --- | --- |
| On a page, starting the action | `Variant.Outlined`, `Color.Error` |
| In the confirmation dialog, going through with it | `Variant.Filled`, `Color.Error` |

- A view with nothing important to do doesn't need a level 1 button.
- An open dialog counts as its own view, so it can have its own filled button.
- Don't use `Filled` with `Secondary`. It competes with level 1.
- Never use `Success`, `Warning`, `Info` or `Tertiary` for buttons. Those colours mean status or data.
- In dialogs, Cancel comes first and the main action last, on the right.
- Use the default `Size.Medium`, which is 44px tall with our theme. `Small` is too short to tap comfortably, and `Large` actually has smaller text.
- Set `DropShadow="false"`.
- If it goes to another page, use a link (`MudLink`, or `Href` on a button). If it does something, use a button.
- Start labels with a verb and say what happens: "Delete watch", not "OK" or "Yes".
- Icons go before the label. An icon on its own needs an `aria-label` and a tooltip, and is only for familiar actions such as edit, delete or close.

## 4. Typography

The app uses **Nunito** in four weights. Load only these:

| Weight | Use it for |
| --- | --- |
| 800 | Headings, the active navigation item |
| 700 | Buttons, labels, table headers, chips, product names, best price |
| 600 | Text typed into fields, key lines in alerts, navigation |
| 400 | Everything else |

### Which `Typo` to use

| `Typo` | Size and weight | Use it for |
| --- | --- | --- |
| `h1` | 32px, 800 | The page title. Exactly one per page |
| `h2` | 22px, 800 | A section of the page, the heading of a large alert |
| `h3` | 20px, 800 | A card heading |
| `h4` | 18px, 800 | A heading inside a card. If you need another level, simplify the page |
| `subtitle1` | 17px, 600 | The key line under a heading: "£291.60 at Amazon, £3.40 below your target." |
| `subtitle2` | 15px, 700 | Labels above values and fields |
| `body1` | 16px, 400 | Default text |
| `body2` | 15px, 400 | Supporting text, such as the shop under a product name |
| `caption` | 14px, 400 | Chart labels and timestamps. The smallest size allowed |
| `button` | 16px, 700 | Applied by `MudButton`. Don't set it yourself |
| `h5`, `h6`, `overline` | | Don't use. MudBlazor uses `h6` for dialog titles, so the theme still styles it |

Some MudBlazor components borrow these styles: fields use `subtitle1`, table headers use `subtitle2` and table cells use `body2`. Changing one changes the component too.

- **Choose `Typo` for the look and `HtmlTag` for the meaning.** If a section heading should look like a card heading, write `<MudText Typo="Typo.h3" HtmlTag="h2">`.
- Use sentence case everywhere, including buttons. No all-capitals text.
- Use bold for the one thing that matters in a row. If everything is bold, nothing is.
- No italics for emphasis. Underline links only.
- Don't set font sizes, weights or line heights in components. If the scale is missing something, change the theme.
- Keep long text to about 70 characters a line.
- Put prices in the `pounce-price` class so the digits line up and never wrap.

## 5. Accessibility

Pounce meets **WCAG 2.2 level AA** in light and dark mode. A page that doesn't isn't finished.

**Seeing it**
- Text needs 4.5:1 contrast. Icons, field borders, focus outlines and meaningful chart lines need 3:1.
- Never rely on colour alone. A price drop has an arrow and a minus sign as well as green.
- Pages still work at 200% zoom and at 320px wide. Only tables and charts may scroll sideways, inside their own box.

**Operating it**
- Everything works with a keyboard alone, in a sensible order.
- Never remove the focus outline. MudBlazor removes it by default and `pounce.css` puts it back.
- Aim for 44 by 44px targets. 24 by 24px is the absolute minimum.
- If something can be dragged, offer buttons that do the same job.
- Respect reduced motion, and never use movement as the only signal.

**Understanding it**
- Every field has a visible label. A placeholder is not a label.
- Errors sit next to the field, say what's wrong and say how to fix it. Keep what the person typed.
- Headings go in order without skipping levels.
- Each page has its own `<PageTitle>`, and the page language is `en-GB`.
- Meaningful images have alternative text. Decorative ones, usually including the companion, have `alt=""`.
- Charts have a one-sentence summary for screen readers, and the figures are available as text.
- Toasts with an action stay open while they have keyboard focus, so nobody is timed out.
- Price changes and toasts are announced politely. Only interrupt for errors.

## 6. Status, prices and feedback

### Status chips

`Variant.Text`, medium size, always with an icon:

| Status | Colour | Icon idea |
| --- | --- | --- |
| Below target | `Success` | Tick |
| Waiting | `Default`, with `Variant.Outlined` | Clock |
| Expired | `Default`, with `Variant.Outlined` | Crossed-out calendar |
| 1 shop to match | `Info` | Link |
| Checks paused | `Warning` | Triangle |
| Checks delayed, when the reason isn't known | `Warning` | Triangle |
| Check failed | `Error` | Cross |
| No longer found | `Error` | Cross |

"Waiting" is normal, so it stays neutral. Don't turn it yellow.

### Prices

- Write `£1,280.00`: pound sign, thousands separator, always two decimal places.
- Show changes with an arrow, a sign and a colour: ↓ −£21.40 in `Success`, ↑ +£30.00 in `Error`. A falling price is good news here.
- Use words when there's no number: "No change", "Unknown". Don't show £0.00 or a bare dash.
- For multipacks say what the price covers: "£2.97 each".

### Toasts and undo

- **Every destructive action shows a toast with Undo, even if the person already confirmed it.** It stays for 10 seconds, or longer while a mouse, finger or keyboard focus is on it. The server accepts the undo for 60 seconds, and a late undo says so plainly.
- MudBlazor doesn't hold a toast open for keyboard focus, so the app has to add that.
- Say what happened: "Watch deleted", not "Success".
- Use the neutral toast (`Severity.Normal`) for undo. Keep the coloured ones for real results and failures.
- Don't put anything in a toast that the person needs to keep. Use `MudAlert` on the page.

### Loading

| Wait | Show |
| --- | --- |
| Under a second | Nothing |
| Content whose layout is known, such as the watch list | `MudSkeleton` in the shape of the content |
| The app starting, or a wait of a second or more with no known layout, such as searching shops | The companion loader, `<PounceLoader Label="Searching 3 shops" />` |
| Inside a button or a space under 64px wide | `MudProgressCircular`, small and indeterminate |

- The loader is the companion cat. Its eyes spin like slot reels and land on dollar signs, then spin back, while its tail flicks. One loop takes 3.2 seconds.
- Always give it a label that says what is happening. The cat alone says nothing to a screen reader, or to someone with reduced motion turned on, who sees it sitting still.
- It counts as the companion's one appearance on a page, so never show it beside another companion.
- 96px wide by default, 64px at the smallest. Never recolour it or change its timing.
- The start screen in `index.html` and `PounceLoader` both show `wwwroot/brand/loader/pounce-loader.svg` as an image. Its colours are inside the file, because an image can't use the theme. If `Primary` changes, change them too.

### Empty and error

- An empty list says what will appear and offers the action that fills it.
- A failure says what went wrong and what to do next. Keep technical details in the logs.

## 7. Words

Pounce is **alert, brief and on your side**. It sounds like a friend who spotted a deal, not a shop trying to sell you something.

- The cat jokes stay in good-news moments: "Time to pounce" when a target is hit. Errors, money limits and deletions are plain.
- Use British English and contractions, and say "you".
- No exclamation marks, no false urgency ("Hurry!") and no blame ("You entered an invalid price").
- Always use the same words:

| Say | Not |
| --- | --- |
| Watch, watch list | Tracker, alert list, wish list |
| Target price | Threshold, desired price |
| Shop | Retailer, provider, store |
| Check | Scan, scrape, poll |
| Budget | Cost cap, quota |

| Instead of | Write |
| --- | --- |
| Success! | Watch added |
| An error occurred | We couldn't check Scan. We'll try again tomorrow. |
| Are you sure? | Delete this watch? You'll stop getting alerts for it. |
| Invalid input | Enter a price above £0 |

## 8. Setup

In `wwwroot/index.html`, set `<html lang="en-GB">` and load the styles in this order:

```html
<link rel="icon" href="favicon.svg" type="image/svg+xml">
<link rel="icon" href="favicon.ico" sizes="48x48">
<link rel="apple-touch-icon" href="apple-touch-icon.png">
<link rel="manifest" href="manifest.json">
<link href="https://fonts.googleapis.com/css2?family=Nunito:wght@400;600;700;800&display=swap" rel="stylesheet">
<link href="_content/MudBlazor/MudBlazor.min.css" rel="stylesheet">
<link href="css/pounce.css" rel="stylesheet">
<link href="css/pounce-loader.css" rel="stylesheet">
```

In the main layout, use the theme and follow the device's light or dark setting until the person chooses:

```razor
<MudThemeProvider @ref="_themeProvider" Theme="PounceTheme.Instance" @bind-IsDarkMode="_isDarkMode" />
```

MudBlazor follows later changes to the device's setting but doesn't read it at the start, so also set `_isDarkMode` from `GetSystemDarkModeAsync()` after the first render.

## 9. Changing these guidelines

1. Change the value in `PounceTheme.cs`.
2. Recheck contrast in light and dark, including button hover and the 12% tint.
3. Update this document and the matching file in `.claude/rules/ui`.
