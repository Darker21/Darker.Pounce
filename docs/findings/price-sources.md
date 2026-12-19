# Price source test findings

Tested on 18 December 2026 with the code in [`spikes/price-sources`](../../spikes/price-sources). Prices are from that afternoon.

## Recommendation

**Update, 19 December 2026:** Awin was dropped because it doesn't suit a private price tracker. Version one uses Canopy and manual entry. The rest of this page is as it was written.

1. **Canopy, for Amazon UK**, once it has answered two questions in writing: how it gets Amazon's data, and whether customers may store prices. Its data was good, but nothing on its site says Amazon licenses it, and the design only allows Amazon prices from a licensed source.
2. **Awin product feeds, for other UK shops.** This is the best lead rather than a tested choice. Apply now, and fall back to eBay if Awin or the shops say no.

**Don't use SerpApi.** Half of its searches returned mostly unrelated products.

Manual entry is already in version one, so milestone 3 could start with Canopy and manual entry while Awin is decided.

**Milestone 1's "Done when" is only partly met.** Seven of the 10 products got a right or very likely match with a price, but only from Amazon. No tested source reliably covers shops such as Currys, Scan or Argos.

## Results

"Right" means I checked the title against the product. Canopy shows its lowest new offer. SerpApi shows the lowest believable new price for a right match, from the better of its attempts.

| Product | Canopy match | Price | Delivery | Stock | SerpApi match | Price | Delivery | Stock |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| AMD Ryzen 7 9800X3D | Right | £302.26 | Free | On offer | Right, after one failed search | £302.26, Amazon | Free | Not given |
| MSI B850 Tomahawk Max WiFi | Right | £239.99 | Free | On offer | Right | £239.99, Amazon | Free | Not given |
| Patriot Viper Venom RGB 32GB, 6000 CL30 | Very likely; no part number shown | £507.98 | Free | On offer | None at this speed | | | |
| Kingston FURY Beast RGB 32GB, 6000 CL30 | Right, same part number | £774.74 | Free on first order | On offer, arrives January | Unclear; titles leave out size or speed | | | |
| TeamGroup Delta RGB 32GB, 6000 CL30 | Very likely; no part number shown | £632.04 | Free on first order | On offer | Unclear; a different part number | £589.26, grooves-inc | Free | Not given |
| ASUS TUF RTX 5070 Ti OC | **Wrong**: white edition | £1,499.99 | Free on first order | On offer | None in two searches | | | |
| Lynx XXL Black 250ml, pack of 3 | Right | £8.91 | Free on first order | On offer | None in two searches | | | |
| Ninja Air Fryer MAX PRO AF180UK | Right | £149.98 | Free | On offer | Right, with different shops each time | £159.99, John Lewis | Not recorded | Not given |
| Sony WH-1000XM6, black | Unclear; colour not shown | £298.00 | Free | On offer | Right model; colour not shown | £298.00, Sony | Free | Not given |
| Finish Ultimate Plus All in One, 50 or more | **Wrong**: Infinity Shine, 73 tablets | £10.99 | Free on first order | On offer | Right, but my filter missed it | £10.00 for 62, Waitrose | Not recorded | Not given |

For Finish, the likely right listing was in Canopy's results at £17.00 for 62 tablets. For ASUS, the black card wasn't in the results at all. Where both sources showed Amazon's price, they agreed.

eBay wasn't tested. Live access needs an approved application.

## What failed

**SerpApi was unreliable.** In 8 of 16 searches, at most one of 40 results was the right kind of product: a search for the 9800X3D returned old Intel Xeons. Repeating a search sometimes fixed it and sometimes didn't. It also returned overseas shops, a storage upgrade named after the motherboard, and used items to filter out. Big UK shops rarely appeared.

**Automatic matching isn't safe.** Simple rules on titles chose two wrong products out of 10 on Canopy, and missed right ones on SerpApi because of small differences such as "9800X 3D" and "62s". The design's rule that a person confirms each match once is essential.

**Canopy's delivery cost can mislead.** It reports £0 when the text says delivery is only free "on your first order". Counting that as free would show Lynx as £8.91 when a returning customer may pay more. Read the text as well as the number, and mark the cost as unknown in that case.

**Stock is only implied.** An offer means someone will sell it, but some offers arrive weeks later. Canopy has a separate stock request, which I didn't test and which would cost another request.

## Cost

| Source | Used in this test | 10 products checked daily |
| --- | --- | --- |
| Canopy | 21 of 100 free requests | About 300 a month. On pay as you go, 200 are paid at $0.01: **about $2** |
| SerpApi | 16 of 250 free searches | About 300 a month, over the free plan. The next plan is **$25** for 1,000 |

Canopy's free Hobby plan stops at 100 requests with no charges, which is enough for about three products a day. Nothing was charged for this test.

## Terms

| Source | Storing price history | Other points |
| --- | --- | --- |
| [Canopy](https://www.canopyapi.co/terms-of-service) | Not mentioned | Doesn't say how it gets Amazon's data. Its site criticises Amazon's own 24-hour limit on keeping data |
| [SerpApi](https://serpapi.com/legal) | Nothing specific, but bans copying "any portion of the Service" without permission | Scrapes Google. Its legal cover excludes the Free, Starter and Developer plans |
| [eBay](https://developer.ebay.com/join/api-license-agreement) | Doubtful. A [2018 copy](https://developer.ebay.com/cms/files/api_license_2018-10-26.pdf) limits displayed listings to 6 hours old and requires copies to be deleted when no longer needed | The current licence blocked automated reading, so it needs a person to read it |
| Awin | Not found | [Free to join](https://www.awin.com/gb/faqs), with manual checks. I couldn't confirm whether a private app is eligible |

## Other sources

- **eBay Browse:** [live access](https://developer.ebay.com/api-docs/buy/static/buy-requirements.html) needs a Partner Network account, an application answered within 10 business days, and contracts. Each listing is one seller's offer, so a watch would also need a way to find a replacement when it ends.
- **Awin feeds:** their [format](https://help.awin.com/developers/docs/enhanced-feeds-publisher-faq) includes price, stock, delivery and barcode. Barcodes would make matching far safer than titles. Each shop must approve you, and I couldn't confirm which ones offer feeds.
- **Keepa:** reported at [about €49 a month plus VAT](https://imisofts.com/blog/keepa-api/), well over budget.
- **Amazon Creators API:** needs [10 qualifying sales in the last 30 days](https://affiliate-program.amazon.com/creatorsapi/docs/en-us/introduction).

## Suggested design changes

- Store a barcode or part number on each listing where the source gives one.
- Let delivery be "unknown", and don't send a target price alert that depends on an unknown cost without saying so.
- Raise Canopy's request limit above 100 a month, and let the money limit control it.
- Say what happens when a confirmed listing disappears.

## Questions to send Canopy

1. How do you collect Amazon's data, and do you have Amazon's permission?
2. May I store the prices you return and show their history in a private app?
3. Can I set a hard monthly spending limit on pay as you go?

## Running it again

From `spikes/price-sources`:

```powershell
dotnet run -- demo      # made-up responses, no keys
dotnet run -- canopy    # real requests, saved so a rerun is free
```
