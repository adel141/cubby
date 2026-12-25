# Milestones

The shop is built in nine milestones. Each one ends in a commit that builds and passes its tests, and is pushed
before the next one starts. The design is in [UML.md](UML.md).

| | Milestone | Status |
| --- | --- | --- |
| 1 | [Groundwork: design, docs, assets and tools](#1-groundwork) | Done |
| 2 | [Shop rules shared with the demo (`core/`)](#2-shop-rules-shared-with-the-demo) | Done |
| 3 | [Server: catalogue, prices and orders](#3-server-catalogue-prices-and-orders) | Done |
| 4 | [Accounts and security](#4-accounts-and-security) | Done |
| 5 | [Payments with bKash and Nagad](#5-payments-with-bkash-and-nagad) | Done |
| 6 | [Shop pages](#6-shop-pages) | Done |
| 7 | [3D views and the lamp](#7-3d-views-and-the-lamp) | Done |
| 8 | [Admin area](#8-admin-area) | Done |
| 9 | [One-file demo and release checks](#9-one-file-demo-and-release-checks) | Done |

## 1. Groundwork

- The eight UML diagrams as PlantUML sources in `docs/uml/`, with SVG and PNG exports, and `docs/UML.md`.
- `README.md`, `CREDITS.md` and this plan.
- Sample pictures and 3D models in `client/public/`.
- `package.json` with every command in the agent guide, TypeScript and Vite settings, `.env.example`.

Check: `java -jar plantuml.jar -checkonly 0*.puml` in `docs/uml/` passes.

## 2. Shop rules shared with the demo

`core/`: types, prices, delivery, districts, order states, input checks with zod, the sample products and coupon in
`seed.json`, and the shop rules in TypeScript for the demo, which has no server. The `ShopApi` contract in
`client/src/api/types.ts`, which the server adapter and the demo both fulfil. Diagrams 02, 06 and 07.

Check: `npm run typecheck` and `npm test`.

## 3. Server: catalogue, prices and orders

The C# server on .NET 10 with SQLite: `Database` (tables from diagram 03, SQL holes as parameters), `Store`,
`ShopService` for the catalogue, quotes, cash orders, tracking and cancelling, admin product, order, coupon and
settings rules, the dashboard and customers. Routes in `ShopApp.cs`, input checks in `Inputs.cs`, samples in
`Setup.cs`.

Check: `npm run test:server` (ShopTests), including the test that compares prices and districts with `core/`.

## 4. Accounts and security

Sign-in, sessions, slow password hashing a few at a time, two-step codes, staff, and the first admin. Flood
protection, the robot check, the login guard, security headers with the content policy, forgery and admin checks in
the order of diagram 08, and the security log.

Check: `npm run test:server` (ApiTests, SecurityTests).

## 5. Payments with bKash and Nagad

`IPaymentProvider` with bKash Tokenized Checkout, Nagad, and the pretend provider for development. Starting a
payment, the return address that is only a hint, settling one order at a time, `SettleUnpaid` each minute, refunds,
and "refund due" for Nagad. Diagram 05.

Check: `npm run test:server` (ProviderTests against stand-ins).

bKash and Nagad have run only against those stand-ins, not their real sandboxes. Try them with sandbox keys before
going live, as the README says.

## 6. Shop pages

React pages in red and black with the loading page and the lamp switch: home, shop with search and filters,
product, cart, checkout with the robot check, order tracking and cancelling, the pretend payment page, accounts and
credits. The HTTP adapter for `ShopApi`.

Check: `npm run typecheck`, `npm test`, and a walk through the shop at 390px and 720px.

The pictures came first: since milestone 7 they show while a model loads, and stay for browsers without WebGL.

## 7. 3D views and the lamp

three.js loaded only when needed: the five landing rooms that the camera walks through, the product viewer, the
shared renderer for product cards, colour variants, and lamps that switch with dark mode.

Check: the pages work with and without WebGL, and with reduced motion, at 390px and 720px. Frames are drawn only
while something changes, and views free their renderers when they close.

## 8. Admin area

Dashboard with real numbers and charts with tables, orders with search and moves, products with pictures and 3D
models, customers, shop settings, coupons, staff and security.

Check: `npm run typecheck` and a walk through every admin page.

Built before milestone 7, which then put the turning model in the product editor.

## 9. One-file demo and release checks

The demo adapter that runs `core/` in the browser with sample orders, `npm run build:demo`, `npm run publish`, and the
full set of checks from the agent guide.

The demo keeps its pages in memory, so it also works opened straight from a folder. Its sign-in offers the two sample
accounts, its footer says it is a demo, and its admin area says the orders are made-up samples. The build leaves the
demo out of the real shop, and the server calls out of the demo.

Check: `npm run test:server`, `npm run typecheck`, `npm test`, `npm run build`, `npm run build:demo`.
