# How the Cubby shop is built

Eight UML diagrams. The code follows them: a change to classes, tables, order states or the checkout flow updates the
matching diagram in the same commit.
The sources are PlantUML files in [uml/](uml/), each starting with `!include _style.puml`. The pictures below are the
SVG exports; PNG exports are in [uml/png/](uml/png/).

To export them again after a change (needs Java, Graphviz and `plantuml.jar` in `docs/uml/`):

```
cd docs/uml && java -jar plantuml.jar -tsvg -o svg 0*.puml && java -jar plantuml.jar -tpng -o png 0*.puml
```

| | Diagram | What it shows |
| --- | --- | --- |
| 1 | [Use cases](#use-cases) | Who does what |
| 2 | [Classes](#classes) | The services and the shop's data |
| 3 | [Database](#database) | The SQLite tables |
| 4 | [Components](#components) | How the browser, the server and the payment services connect |
| 5 | [Checkout sequence](#checkout-sequence) | Placing an order and paying with bKash or Nagad |
| 6 | [Shopping activity](#shopping-activity) | A shopper's way from browsing to confirmation |
| 7 | [Order states](#order-states) | Every state an order can be in |
| 8 | [Security checks](#security-checks) | What every request passes |

## Use cases

A customer can do everything a guest can, and also see past orders. Admins run products, orders and refunds.

![Use cases](uml/svg/01-use-case.svg)

Source: [01-use-case.puml](uml/01-use-case.puml)

## Classes

ShopService holds every rule. Accounts, captcha and flood protection stand beside it. The server is C# on .NET.

![Classes](uml/svg/02-class.svg)

Source: [02-class.puml](uml/02-class.puml)

## Database

Each try at paying is its own row, so failed and repeated payments are never lost.

![Database](uml/svg/03-database.svg)

Source: [03-database.puml](uml/03-database.puml)

## Components

Every request passes flood protection first. The shop talks to bKash and Nagad directly, with no SSLCommerz in between.

![Components](uml/svg/04-component.svg)

Source: [04-component.puml](uml/04-component.puml)

## Checkout sequence

Stock is held first. The order is placed only when bKash or Nagad confirms the money arrived.

![Checkout sequence](uml/svg/05-sequence-checkout.svg)

Source: [05-sequence-checkout.puml](uml/05-sequence-checkout.puml)

## Shopping activity

A failed payment can be tried again for 30 minutes before the stock goes back.

![Shopping activity](uml/svg/06-activity-shopping.svg)

Source: [06-activity-shopping.puml](uml/06-activity-shopping.puml)

## Order states

Every change of state is recorded with its time.

![Order states](uml/svg/07-state-order.svg)

Source: [07-state-order.puml](uml/07-state-order.puml)

## Security checks

What every request passes before the shop does anything for it.

![Security checks](uml/svg/08-security.svg)

Source: [08-security.puml](uml/08-security.puml)
