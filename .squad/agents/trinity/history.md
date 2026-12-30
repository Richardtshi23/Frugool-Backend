
## 2026-10-31 - Package B payments
Implemented RabbitMQ payments (outbox, consumer, Stitch gateway, webhook verifier, file spool, health), tests in HolyWater.Server.Tests/PaymentsTests.cs, Angular payments/checkout/payment-return. Migration already covered by AddCartDomain; see decisions/inbox/trinity-payments.md.

## 2026-10-31 Mobile items list pushed down
- Cause: stacked vertical spacing before the grid on mobile: app.component 10vh spacer (redundant, navbar is position:sticky in-flow), host padding 2rem, banner subtitle + 4 wrapping pill buttons, shop-container 2rem margin.
- Fix: mobile-only media queries (<=768/480px) in app, banner, list-of-items CSS; desktop untouched. ng build passes (CSS budget warnings only).
- Learning: avoid vh spacers under sticky headers; make filter/category rows horizontally scrollable on mobile.

## 2026-10-31 Conversion client build (Trinity)
- Angular 19 NgModules: new components must be declared in app.module.ts; use inject() for FormBuilder in field initialisers (ctor param order -> TS2729).
- Cart totals: CartService.totals$ prefers the server summary when subtotal matches local, else falls back to /shipping/quote.
- Popup eligibility lives in PopupService (blockers via setBlocked, route blocklist, subscribed/has-ordered flags in localStorage). Server draws discount; client never randomises.
- `ng test` is not configured (angular.json test target lacks tsConfig); specs were not run. `ng build` passes (budget warnings only).

- Frugool-Angular: carousel now has loading skeleton/empty state + min-height (never collapses); 'Explore Our Collections' lives in banner component, used by list-of-items; mobile scrolls to #products-section once after first load.
