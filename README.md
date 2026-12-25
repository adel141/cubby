# Cubby shop

An online shop for Bangladesh: catalogue, cart, checkout with bKash, Nagad or cash on delivery, order tracking,
accounts and an admin area. The landing page and the products are in 3D: scroll to walk through the rooms, and drag a
product to turn it. The Dark mode switch at the top, or a click on a
lamp, changes between light and dark.

The server is C# on .NET 10 (ASP.NET Core). The pages are React.

## Run it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Node.js](https://nodejs.org) 22.13 or newer. Both
work on Windows, macOS and Linux.

```
npm install
npm run dev
```

Open http://localhost:5173. The first start prints an admin email and password in the terminal, once.
To choose your own, copy `.env.example` to `.env` and set `ADMIN_PASSWORD` before the first start.

To try it without the development tools, run `npm run build`, then `npm start`, and open http://localhost:4000.
This runs the shop as it would run online, so bKash and Nagad are offered only once their keys are in `.env`.

A `data/` folder from the earlier Node.js version does not work with this one. Move it away to start fresh.

## Try it

- Discount code `BOX10` takes 10% off orders of ৳3,000 and over.
- Delivery is ৳70 in Dhaka, ৳130 elsewhere, and free from ৳5,000.
- bKash and Nagad open a pretend payment page until you add keys.
- Sign in as the admin and open Admin. **Dashboard** shows sales, orders, best sellers, low stock and refunds to send.
  Orders, Products and Customers have search. The **control panel** has shop settings, coupons, staff and security.

## The one-file demo

`npm run build:demo` puts the whole shop in one file, `demo/index.html`, with the sample pictures and models in folders
beside it. It needs no server: the shop's rules run in the page, with made-up orders and pretend payments. There are no
real accounts, so its sign-in offers the sample customer and the sample admin. Changes last until the page is reloaded.

Opened straight from a folder, it shows pictures instead of 3D, as browsers do not load models from files on disk. Put
the `demo` folder on any web host to see the 3D.

## Make it yours

- Name, notice, delivery prices, limits, ways to pay: Admin, Shop settings. No code needed.
- Products, pictures and 3D models (`.glb` files): the admin area, or `core/seed.json` before the first start
- Colours and type: the top of `client/src/styles.css`. The 3D rooms use the same colours, and the
  loading page has its own copy in `client/index.html`

## Connect bKash and Nagad

Put these in `.env`, then restart the server.

| | bKash | Nagad |
| --- | --- | --- |
| Ask for | Sandbox keys for Tokenized Checkout, then a merchant account with it | A merchant account with online payment (API) |
| You receive | App key, app secret, username, password | Merchant ID, and Nagad's public key |
| You also need | | A key pair: you give Nagad your public key and keep the private one |
| Tell them | Your website address | Your website address and server IP, which Nagad must allow |

1. Set `PUBLIC_URL` to your shop's `https://` address.
2. Start with sandbox keys and `PAYMENTS_LIVE=false`. Try paying, declining, closing the page, and cancelling after payment.
   On bKash's sandbox page, bKash's [demo page](https://merchantdemo.sandbox.bka.sh/tokenized-checkout/version/v2) gives a
   test wallet: 01770618575, code 123456, PIN 12121.
3. Put in the live keys, set `PAYMENTS_LIVE=true`, and make one small real purchase and refund.

bKash's requests follow its Tokenized Checkout v2 documents at [developer.bka.sh](https://developer.bka.sh). bKash gives
live addresses as `https://(service).pay.bka.sh`, so the shop uses `https://tokenized.pay.bka.sh/v2/`: check that with
bKash when they send the live keys. Nagad's requests come from open-source client libraries. Both have been tested
against stand-in servers only, so do not skip step 2.
Refund Nagad payments in Nagad's merchant panel, then press "Mark refunded" in the admin.

## Put it online

```
npm run publish
dotnet out/Cubby.dll
```

Run the second line from this folder, on the server, with a `.env` beside it. Outside development the shop never offers
pretend payments. Put HTTPS in front of it and set `PUBLIC_URL` to your `https://` address.

## Security

What the shop does by itself:

| Against | What it does |
| --- | --- |
| Floods of requests (DoS, small DDoS) | Limits for each address, on everything and tighter on sign-in, orders and payments. An address that keeps going is shut out for ten minutes. Slow and oversized requests are cut off. |
| Bots | "I am not a robot" on new accounts, orders, and sign-in after three wrong passwords |
| Password guessing | Slow password hashing, a stop after eight wrong tries from one address, and no easy passwords |
| Stolen staff passwords | Two-step sign-in with a phone app, turned on at Admin, Security. Staff are signed out after 12 hours. |
| Injected code and fake forms | A strict content policy, no database query built from text, and a check that changes come from the shop's own pages |
| Not knowing | A security log at Admin, Security: staff sign-ins and changes, blocked addresses, stopped guessing |

What you must do before going live:

1. **Put Cloudflare, or a similar service, in front.** No program can stop a large DDoS attack on its own, because the attack
   fills the server's internet line first. Cloudflare's free plan includes DDoS protection. Then set `TRUSTED_PROXIES` to
   its addresses, and let your firewall accept web traffic only from them, so nobody can go around it.
2. **Turn on two-step sign-in** for the admin account.
3. **Consider Turnstile keys** (see `.env.example`). The shop's own robot check makes each try cost a bot some work. Turnstile
   looks for bots itself, and is stronger.
4. Keep .NET and the packages up to date, and back up `data/`.

Lost the phone with the codes? On the server, run `dotnet out/Cubby.dll two-step-off admin@your-shop.example`.

## Before selling for real

Replace the sample products and pictures, and add order emails or SMS and password reset.
Cards are not included. Also not built yet: smaller staff roles, live-tested bKash and Nagad, VAT rules, and Turnstile
tried with real keys.

## Design

UML diagrams are in [docs/UML.md](docs/UML.md). The order the shop was built in is in [docs/MILESTONES.md](docs/MILESTONES.md).

## Pictures and 3D models

The sample pictures and models are credited in [CREDITS.md](CREDITS.md) and on the shop's `/credits` page.
