# Cubby shop: guide for coding agents

An online shop for Bangladesh: catalogue, cart, checkout with bKash, Nagad or cash on delivery, order tracking,
accounts and an admin area. Prices are in taka. The landing page and the products are shown in live 3D. A lamp is
also the dark mode switch.
React, Vite and three.js in TypeScript in the browser. C# on .NET 10 (ASP.NET Core) with SQLite on the server.

## Commands

| Task | Command |
| --- | --- |
| Install | `npm install` (Node 22.13 or newer, and the .NET 10 SDK) |
| Develop, on http://localhost:5173 | `npm run dev` |
| Check types in the browser code | `npm run typecheck` |
| Test the server | `npm run test:server` |
| Test the browser code | `npm test` |
| Run some server tests | `npm run test:server -- --filter-method "*coupons*"` |
| Build and serve, on http://localhost:4000 | `npm run build && npm start` |
| Build for a real server, into `out/` | `npm run publish` |
| Build the one-file demo | `npm run build:demo` |

The first start creates `data/shop.db`, fills it with samples and prints the admin login once.
To start over, stop the server and delete `data/`. That erases all orders, so ask first.

## Where things live

```
server/          The shop server, in C#
  ShopApp.cs       Puts the parts together and maps addresses to them
  Program.cs       Starts it, and runs the upkeep each minute
  Settings.cs      Reads .env and the environment
  Setup.cs         Sample products and the first admin
  Shop/            ShopService.cs (every rule), Rules.cs (prices, delivery, districts, order moves), Types.cs (ShopSettings and the rest), Inputs.cs (checks input)
  Accounts/        Sign-in, sessions, password hashing, two-step codes
  Security/        FloodProtection.cs, Captcha.cs, Counters.cs (login guard), Headers.cs, SecurityLog.cs
  Payments/        IPaymentProvider, BkashProvider, NagadProvider, the pretend TestProvider
  Data/            Database.cs (tables, queries, transactions), Store.cs (products and orders), Json.cs
server-tests/    ShopTests (rules), ApiTests (HTTP), ProviderTests (bKash, Nagad, against stand-ins), SecurityTests (attacks)
core/            Shared by the browser and the demo, in TypeScript. No browser code in here.
  types.ts, config.ts, orderStatus.ts, schemas.ts   Types, prices and names that the pages use
  shopService.ts and the rest   The rules again, for the demo, which has no server
  seed.json        Sample products and coupon, for the server and the demo
client/public/products/  Sample pictures (see CREDITS.md)
client/public/models/    Sample 3D models, one `.glb` for each product
client/src/
  api/             ShopApi interface; http.ts calls the server, demo.ts runs core in the browser with demoOrders.ts
  pages/           One file per screen; the staff area is in pages/admin/
  components/      Layout and shared pieces, Captcha.tsx and Charts.tsx among them
  robotCheck.ts    Solves the captcha's puzzles
  three/           3D: landing.ts (home page), viewer.ts (product page), cards.ts (product cards), models.ts (shared)
  state/           Shop settings, cart, session, lamp, data loading
  styles.css       All styles; tokens at the top
tests/           Tests for core/ and robotCheck.ts
docs/uml/        The design, as PlantUML with SVG and PNG exports
```

A request goes: page, `ShopApi`, the security steps, a route in `ShopApp.cs`, a check in `Inputs.cs`, `ShopService`, `Store`.

**The rules exist twice.** `server/` is the real shop. `core/` repeats the rules for the demo. Change the server first, then
`core/` to match. A test compares the prices and districts of the two; nothing compares the rest.

## Rules to keep

1. **Business rules go in `ShopService`.** Routes only parse, call it and reply. Pages only show.
2. **Money is a whole number of poisha** (100 to the taka), in fields ending `Cents`. Format it only for display, with `FormatMoney`.
3. **Never trust a price, total, role or user id from the client.** `PriceCart` works from the stored catalogue.
4. **Many requests run at once.** Read an order, change it and save it inside one `store.Transaction`. `TakeStock` checks and
   subtracts in one step.
5. **Never call the payment provider inside a transaction.** Afterwards re-read the order, as it may have changed.
6. **Change status only through `ShopService`**, which records the event and returns stock on cancel.
7. **Each admin method starts with `RequireAdmin`**, and `/api/admin` checks it once more before reading any input. Hiding a link in the client is not protection.
8. **Expected failures throw `ShopException(status, message)`.** Its message is shown to shoppers, so write it for them.
9. **Order lines copy name and price at purchase.** Do not join back to products to show an old order.
10. **Write SQL as `$"... WHERE id = {id}"`, straight into a `Database` method.** Each hole becomes a parameter. Never build a
    query as a plain string first, since that would paste the value in.
11. **`requestKey`, password hashes, session tokens and provider keys never leave the server.** Return orders as `PublicOrder`.
12. **Never write a password, code, session token or provider key to a log.**

## Payments

The shop talks to bKash and Nagad directly. No aggregator such as SSLCommerz is used, by the owner's choice.

1. `PlaceOrder` reserves stock. Cash orders become `placed`; online orders wait as `awaiting_payment`.
2. `StartPayment` saves an attempt, asks the provider for a payment page and sends the shopper there.
3. The provider sends the shopper back to `/api/payments/:token/return`. **That address can be forged.** It is only a
   hint; `Confirm` asks the provider, and only a "paid" with the exact amount places the order.
4. `SettleUnpaid` runs each minute. It finds payments whose shopper never came back, and cancels orders unpaid after
   `Config.PaymentWindowMinutes`.
5. Money that arrives twice, or after a cancel, is sent back.
6. `Settle` works on an order one request at a time, so a doubled return cannot confirm a payment twice.

Keep in mind:

- Shoppers type PINs and codes only on the provider's page. Never add fields for them here.
- bKash takes the money when we call `execute`. Call it only when the shopper returned with success, never for a
  cancelled order. If its answer is lost, query; do not execute again.
- bKash limits how often a shop may sign in, so its token is kept in `provider_tokens`.
- Nagad has no refund call here. Those refunds show as "refund due" in the admin until staff mark them done.
- With no keys in `.env`, development uses a pretend provider. In production a provider without keys is not offered.
- The request formats came from open-source client libraries, not the official documents, and have not run against the
  real sandboxes. Check them with sandbox keys before going live.

**Add a provider, such as cards:** add it to `PaymentMethod` in `Types.cs` and `Method` in `Inputs.cs`, implement
`IPaymentProvider` in `server/Payments/`, connect it in `Providers.cs`, add it to `ONLINE_METHODS` in `core/types.ts`, name it in
`METHOD_NAMES`, and test it in `ProviderTests.cs`. Cards were left out for now: they need a licensed
gateway, and card numbers must never reach this server.

## Dashboard and control panel

- **What staff may change is in `ShopSettings`** (name, open or closed, notice, contact, delivery prices, limits, ways to pay).
  It is one JSON row, so a new setting needs a default in `Types.cs` and `core/config.ts`, a check in `SettingsInput` and
  `settingsInput`, and a field in `pages/admin/Settings.tsx`. It needs no new column. Everyone can read it at `/api/shop`, so never put a secret in it.
- On the server, read settings with `store.Settings()` when you need them. In pages, use `useShop()`. Never keep a copy.
- Closing the shop or switching off a way to pay stops new orders and payments only. Payments already started still finish.
- **Sales** are orders that were not cancelled and are not waiting for payment. Days are days in Bangladesh, whatever the server's clock.
- **Dashboard numbers are real.** Never fill an empty chart with invented ones. Only the demo has samples, and it says so.
- Charts use one colour, `--chart`, and write their numbers out. Give a new chart a table or labels, and check both modes.
- **Adding staff asks for the password of whoever adds them, and always makes a new account.** Never turn a customer into staff: anyone
  can register with an email that is not theirs. Nobody can remove themselves, so one staff member always remains.
- All staff may do everything. There are no smaller roles yet.

## Security

Diagram 08 shows the order of the checks. `SecurityTests.cs` attacks a running server; add an attack there for each new defence.

- **Order of the steps in `ShopApp.cs` matters:** real address, blocked addresses, headers, errors, limits, forgery and admin
  checks, then the route.
- **Limits are in `Limits`, in `FloodProtection.cs`.** Many phones in Bangladesh share one address, so do not make them tight. Give
  each new route that costs money, stock or processor time one of the named limits.
- **This does not stop a large DDoS attack**, and must not be described as if it does. That needs a service in front, such as
  Cloudflare. See the README.
- **The shopper's address comes from `FloodProtection.ClientOf`.** Never read `X-Forwarded-For` yourself: anyone can send it.
- **Captcha:** the server decides when one is needed and answers `need: "captcha"`. An answer works once, for one purpose, for
  five minutes. The shop's own check makes bots work; it does not prove that someone is human. Say so plainly.
- **The content policy allows no inline script or style** except the two in `client/index.html`, whose fingerprints are read at
  start. Restart the server after a build that changes them. In React, `style={{ }}` is fine. A new outside service needs a line in `Headers.cs`.
- Passwords are hashed a few at a time, so a flood of sign-ins cannot take the whole processor. During such a flood, a real
  sign-in may be asked to try again; shopping goes on.
- Failed sign-ins must look and take the same whether the account exists or not.
- Write staff changes to `SecurityLog`, through `Note` in `ShopApp.cs`.
- Limits, captchas and counters are in memory, so run one server process.

## Look and wording

- **Two colours, boxes in twos.** The interface uses only two colours at a time, `deep` (black) and `bright` (red), on a plain ground.
  Other colour comes from the products and swatches. Do not add a third interface colour, not even for status or errors.
- **Red and black, in light and dark mode.** The owner chose these. Light mode is white with red and black boxes; dark
  mode is near-black with red and charcoal boxes. All of it follows from the six colours at the top of `styles.css`,
  named `-on` (light) and `-off` (dark), and the 3D rooms read the same ones. Never write a colour directly in a page.
- **The lamp is the dark mode switch.** `state/lamp.ts` holds one on/off. A script in `client/index.html` reads the last
  choice before anything is drawn; a first visit follows the device.
- **The loading page is in `client/index.html`**, with its own styles, so it shows before any script arrives. Its colours
  are copies, so change them with `styles.css`. `splash.ts` moves its bar and takes it away: the home page when its 3D
  view is ready or has failed, other pages at once.
- Build with solid boxes. Give a box the class `deep` or `bright`; it sets the text, line and button colours inside it, so
  buttons take the other colour. Lay boxes out in pairs, and alternate the colours so boxes side by side differ.
- **Every corner is square.** No `border-radius` anywhere, swatches and radio buttons included.
- **A box lies on top of a second box** in the other colour, which shows at the right and bottom. That is the `--under`
  box shadow in `styles.css`; add new kinds of box to its selector list.
- Pictures are square with a see-through background, 800px, `.webp`, and sit on `.tile`, which stays light in dark mode.
  The first picture is the plain front view. Give each colour its own pictures.
- Boxes are flat: no gradients and no blurred shadows.
- Controls are at least 44px tall, labelled, and usable by keyboard. Check 390px and 720px widths.
- Write plain sentences in British spelling. Buttons say what they do. No invented reviews, ratings or urgency.

## 3D

- **Every 3D view has a picture under it.** The picture shows while the model loads and stays when the browser has no
  WebGL. Never make a page depend on 3D: names, prices and buttons are ordinary HTML.
- **three.js loads only when a 3D view needs it**, through `import()`. Do not import it from a page or component.
- The landing page is five rooms in a row. The camera walks along them as the page scrolls. Products, places and box
  stacks are in the `ROOMS` list in `landing.ts`; the words are in `pages/Home.tsx`. Keep both in the same order.
- All cards share one hidden renderer, because browsers allow only a few. Do not give a card its own.
- Draw only when something changes, and stop when a view is off screen. With reduced motion, nothing moves by itself.
- Free models, textures and renderers in `dispose()` when a view closes.
- A model is one `.glb` of about 1 MB or less, standing upright and facing the viewer. If it has colour variants
  (`KHR_materials_variants`), name each exactly like the product's colour, and picking a colour repaints it.
- **Lamps switch with the shop.** `state/lamp.ts` holds one on/off for everything: the Dark mode switch, the landing page
  lamps, and the button on a lamp's product page. A model is a lamp when a material's name starts with `Glow`; that
  part shines with its own emissive colour when the lamp is on. Clicking a lamp on the landing page switches it.
- Models cannot use Draco or KTX2 compression, as no decoder is included. WebP textures are fine.
- `products/hero-wide-on.webp`, `hero-tall-on.webp` and the two `-off` ones are captures of the first room. Take them
  again if it changes.

## Common changes

**Add a field to products:** `Types.cs`, `Inputs.cs`, `Database.cs`, both read and write in `Store.cs`, then
`core/types.ts`, `core/schemas.ts`, `core/seed.json`, `ProductEditor.tsx`, and diagrams 02 and 03. Raise `Version` in `Database.cs` and
add the `ALTER TABLE` step there. The server refuses a database of another version.

**Add an API call:** `ShopService`, a route in `ShopApp.cs`, `ShopApi` in `api/types.ts`, then both `http.ts` and `demo.ts`. Add tests.

**Change product pictures or the 3D model:** upload them in the admin product page. Samples are named in `core/seed.json`.

## UML

The diagrams in `docs/uml/` are the design. When a change alters classes, tables, order states or the checkout flow,
update the matching `.puml` in the same change and export it again (needs Java, Graphviz and `plantuml.jar`):

```
cd docs/uml && java -jar plantuml.jar -tsvg -o svg 0*.puml && java -jar plantuml.jar -tpng -o png 0*.puml
```

## Before you finish

- Run `npm run test:server`, `npm run typecheck` and `npm test`. All must pass. Say so plainly if one does not.
- A new rule needs a test in `ShopTests.cs`, and one in `shop.test.ts` if the demo has it too.
- For a screen change, open it and go through the flow, not only the tests.
- Ask before adding a dependency, deleting data, or changing anything live.
- Never commit `.env` or `data/`.

## Not built yet

Smaller staff roles, card payments, live-tested bKash and Nagad, order emails or SMS, password reset, VAT rules, Turnstile tried with real keys. Do not present any of these as working.
