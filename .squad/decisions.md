# Squad Decisions

## Active Decisions

### Morpheus — Revamp Plan (Cart, Payments/RabbitMQ, Product add + images)
Date: 2026-10-31 · Requested by: Richardtshi23 · Status: PROPOSED (analysis only, no source changed)

#### 0. Repo layout
- Backend: `C:\Deployments\Frugool-Backend` (net8.0, ASP.NET Core, namespace `HolyWater.Server`, EF Core 9, Cloudinary, JWT, Swagger).
  Folders: `Controllers`, `Models` (entities + DTOs mixed), `Interfaces`, `services` (lower-case), `Migrations`, `wwwroot/images`.
- Client: **`C:\Deployments\Frugool-Angular`** (sibling repo, NOT inside backend). Angular 19, NgModules (`standalone:false`), reactive forms,
  RxJS, Karma/Jasmine. `src/app/{Services,products-admin,item,shopping-cart,checkout,list-of-items,carousel,navigation,interceptors}`.
  `environment.apiUrl = https://localhost:7148/api`. Client repo is separate git (last commit 9d38d8d) — client edits are committed there.
- Backend csproj `SpaRoot=..\holywater.client` / ProjectReference `..\holywater.client\holywater.client.esproj` points at a folder that does not exist
  (client is `Frugool-Angular`, with a `holywater.client.esproj` inside). Not in scope, but flag: build may warn/fail on that ref.
- `.squad/decisions.md` has no decisions yet.

#### 1. Cross-cutting problems found (affect all packages)
1. **DB provider mismatch**: `Program.cs` uses `UseSqlServer(...)`, `appsettings.json` has SQL Server conn string (a Postgres one is commented out),
   but the only migration `20260209173304_InitialPostgres` has Npgsql annotations and csproj references both providers. Smith must decide the target provider
   (recommend **PostgreSQL/Npgsql**, matches migration & Render deploy per commented string/comments) BEFORE any new migration is generated. One provider only.
2. **Secrets committed** in `appsettings.json` (JWT key, Cloudinary key/secret) and hard-coded Stitch `clientId/clientSecret` in `PaymentsController`. Move to user-secrets/env.
3. No `[Authorize]` anywhere on admin controllers (`ProductsAdminController`, `OrdersController` admin endpoints); `UserAccount` has no role claim check on them.
4. Models folder mixes entities and DTOs; no service layer for cart/payments/orders. `Console.WriteLine` used as logging.
5. Only `InitialPostgres` migration exists + `AppDbContextModelSnapshot.cs`. Several model fields (e.g., `Product.Image`) must be kept backward-compatible.

#### 2. Current state & problems per item — see full plan document for details (cart, payments, products sections)

#### 3. Target contracts (shared; owners must NOT diverge)
- Cart domain (Neo): Entities with full status lifecycle, abandoned-cart tracking, recovery tokens.
- Payments (Trinity): Payment + Outbox + Inbox tables; Order modifications (PaymentId, PaidAtUtc, OrderStatus constants).
- Product images (Owner C): ProductImage table, primary URL denormalization, max 8 secondaries, Cloudinary folder by product.
- DTOs in `Models/Dtos/` per feature; no IFormFile in response DTOs.

#### 4. Interfaces / DI registration contract
Each owner calls one extension-method in `Program.cs`: `AddCartFeature`, `AddPaymentsFeature`, `AddProductMediaFeature`.
- `ICartService`: GetOrCreateAsync, AddItemAsync, UpdateQtyAsync, RemoveItemAsync, ClearAsync, MergeAsync, GetByTokenAsync, MarkCheckedOutAsync, GetAbandonedAsync.
- `IPaymentService`, `IPaymentPublisher`, `IPaymentGateway`, `IOutboxDispatcher` (Trinity).

#### 5. Payments / RabbitMQ design (Trinity)
- Package: `RabbitMQ.Client` 6.x/7.x; config via user-secrets/env.
- Topology: durable direct exchange `payments`; queues `payments.requested`, `payments.results` + DLQs; retry via TTL queue (30s, 2m, 10m backoff).
- Fallback when RabbitMQ down: transactional outbox (DB primary) + MemoryCache (secondary); status polling; spool files; startup resilient to broker unavailability.
- Order creation in `PaymentService` (re-prices from Products); reads cart via `ICartService`.

#### 6. Work packages (non-overlapping file ownership)
- **Package 0 (Smith + Morpheus)**: Provider fix, baseline snapshot, test scaffold [blocks everything].
- **Package A (Neo)**: Cart domain + abandoned-cart tracking → migration #1 AddCartDomain.
- **Package B (Trinity, parallel after step 0)**: Payments code/RabbitMQ/outbox/client checkout.
- **Package C (Neo, pass 2, parallel after step 0)**: Product images code & client components.
- **Package S (Smith)**: Tests + DB/migration review (no production code).

#### 7. Order of work & dependencies
1. Step 0: Smith provider fix + baseline [blocks everything].
2. Step 1: Neo A cart domain → migration #1 [Smith reviews].
3. Step 2 (parallel): Trinity B payments | Neo C product images.
4. Step 3: Migration #2 Trinity AddPaymentsOutbox [Smith reviews].
5. Step 4: Migration #3 Neo/C AddProductImages [Smith reviews].
6. Step 5: Integration + final tests.

#### 8. Acceptance criteria
- Cart: guest/user carts persisted, Abandoned status after N minutes, recovery links, checkout sets CheckedOut.
- Payments: Order + Payment + Outbox in one txn; with RabbitMQ down, 202 returned and messages delivered after restart, no duplicates.
- Products: admin form (main + 8 secondary images); edit without re-upload works; GET returns Images; page shows real gallery.
- Migrations apply cleanly; tests green; client builds/tests green.

#### 9. Risks / open questions for user
1. Confirm target DB (Postgres vs SQL Server).
2. Email sender for recovery emails (SMTP/SendGrid)?
3. Single instance vs scaled out?
4. Rotate leaked secrets (JWT key, Cloudinary, Stitch) in git history.
5. Admin role model: UserAccount needs confirmed Role before [Authorize(Roles="Admin")].

---

### Neo: Cart domain decisions (2026-10-31)
- Cart identity: JWT NameIdentifier → UserId, else `X-Cart-Session` header (8-64 chars, [A-Za-z0-9-]). Header optional for logged-in users.
- Carts are server-authoritative for price/name snapshots; quantity capped at Product.Qty; out-of-stock rejected (400).
- Merge (`POST api/cart/sync`): guest cart items (server) are combined with client lines using max() (client localStorage mirrors the guest cart), then summed into the user's cart and the guest cart is deleted. With no guest cart, lines only raise quantities (never sum) so repeat syncs don't double count.
- Abandonment sweep considers Active and Recovered carts with items; Abandoned older than Cart:ExpireAfterDays → Expired. Customer activity on Abandoned/Expired cart → Recovered. CartEvent has a `Cart` navigation (additive to the contract).
- Admin endpoints require role "Admin"; TokenService now adds ClaimTypes.Role (user.Role, default "User"). Admin users need `Role = "Admin"` in tblUserAccount, otherwise admin cart endpoints return 403.
- Recovery emails go through ICartRecoveryNotifier (logging stub); capped by Cart:MaxRecoveryEmails.
- Migration `AddCartDomain` was generated with the whole current model, so it ALSO creates Payments, OutboxMessages, InboxMessages, ProductImages and adds Orders.PaymentId/PaidAtUtc, PaymentMethod nullable. Trinity/Owner C: do not re-generate those; only add migrations for later model changes. ProductImages data-copy SQL (tblProducts.Image → primary row) is NOT in it yet. CartItems.ProductId is added as NOT NULL default 0 + FK; safe only because the old CartItem table is empty.
- Trinity hook: `ICartService.MarkCheckedOutAsync(cartId, orderId)`, `GetCartAsync(cartId)`; client `CartService.getCartId()`/`setCartEmail(email)` (checkout.component untouched).

---

### Smith: SQL Server baseline
- Target provider is SQL Server (single instance). Migrations reset to one baseline `InitialSqlServer`; Postgres migration/snapshot deleted.
- Existing deployed Postgres DBs are not carried over. For an existing SQL Server DB created outside migrations, mark baseline applied manually.
- Follow-up: remove Npgsql packages; set HasPrecision on OrderItem/Orders decimals; Cart/CartItem still unmapped (Step for cart).
- Tests live in HolyWater.Server.Tests (xUnit, EF InMemory); run `dotnet test HolyWater.Server.sln`.

---

### Trinity — Payments (Package B) decisions
Date: 2026-10-31 · Requested by: Richardtshi23

- **Durability**: `POST api/payments` writes Order(Pending) + Payment(Queued) + OutboxMessage(`payments.requested`) in one DB transaction; always returns 202 (`Queued=true`). Client polls `GET api/payments/{id}/status` for `RedirectUrl`.
- **Outbox**: `OutboxDispatcherService` (every `Payments:OutboxPollSeconds`) → `OutboxDispatcher` publishes with confirms; on failure Attempts++, backoff 5s·2^n capped 15 min, stops the batch (broker likely down). Delivered after broker returns, at-least-once; consumer is idempotent (payment state check + `InboxMessages` `processed:<eventId>`).
- **Broker**: RabbitMQ.Client 6.8.1; durable direct exchange `payments`, queues `payments.requested|results` with `.dlq` (via `payments.dlx`) and `.retry` (30 s TTL delay queue). Manual acks, prefetch 10, attempt count in `x-attempt` header; > `Payments:MaxAttempts` → DLQ. Auto-recovery off; the consumer loop/publisher reconnect themselves; app starts fine without RabbitMQ.
- **Polly**: publisher pipeline = retry(2) + circuit breaker (Polly.Core); Stitch HttpClient via `IHttpClientFactory` + standard resilience handler (only GETs retried; POSTs retried through the queue so link creation is not duplicated).
- **Fallbacks**: `IMemoryCache` holds the Stitch token and payment status (status served from cache if DB blips). Webhook that cannot be persisted → `App_Data/payment-spool/*.json`, replayed by the dispatcher loop. Single-instance assumption (swap to Redis if scaled out).
- **Webhook**: Svix HMAC verification (`Stitch:WebhookSecret`, 5-min tolerance), dedupe by `svix-id` in `InboxMessages`, 200 fast; 401 on bad signature. Route kept.
- **Secrets**: removed from code. `Stitch:ClientId/ClientSecret/WebhookSecret`, `RabbitMq:Password` are empty placeholders in appsettings → use user-secrets/env. **The previously hard-coded Stitch test credentials are in git history: rotate them.** Token/raw responses are never logged.
- Server computes amount from DB prices (Σ price×qty). **Shipping (R63.99 shown in UI) is not yet charged** — same as before; needs a product decision.
- `initiate-stitch-payment` kept as `[Obsolete]` shim (now returns 202 `CreatePaymentResponse`, not a bare url); new client no longer uses it.
- Admin endpoints use `[Authorize(Roles="Admin")]`; the JWT has no role claim yet (open item in plan §9.5) so they are effectively locked until roles exist.
- `IPaymentCompletedHandler` (default no-op) is the seam for `ICartService.MarkCheckedOutAsync` — wire in step 5 integration. Stock is decremented on success.
- **Migration**: NOT generated separately. `AddCartDomain` (generated from the whole model) already contains Payments/OutboxMessages/InboxMessages and the Orders columns; my `AddPaymentsOutbox` came out empty and was removed. `dotnet ef migrations has-pending-model-changes` → none.
- Options namespace is `HolyWater.Server.PaymentSettings` (a `HolyWater.Server.Options` namespace shadowed `Options.Create` in other files).
- Health: `/health` (EF = Unhealthy if DB down; RabbitMQ = Degraded only).
- Local RabbitMQ: `docker run -d --name frugool-rabbitmq -p 5672:5672 -p 15672:15672 rabbitmq:3-management` (or `docker compose -f docker-compose.rabbitmq.yml up -d`); UI http://localhost:15672 guest/guest (set `RabbitMq:****** via user-secrets).
- Client: `payments.service.ts` (createPayment/pollUntilReady/pay), checkout error/disabled state, new `payment-return` route/component (reads stored payment id, polls, clears cart on success).

---

### Neo: product images
- Product.Image stays the denormalised primary URL; kept in sync by ProductImageService.
- Exactly one primary per product (filtered unique index); max 8 secondary; JPEG/PNG/WebP <= 5MB; uploads limited to 1600px, no crop; thumbs via Cloudinary URL transform.
- Routes kept: AddProduct-with-image, updateProduct-with-image(?id= and {id}/), getProductById(?id= and /{id}/); added {id}/images endpoints (GET/POST, PUT primary/order, DELETE).
- Admin endpoints are NOT yet [Authorize]d: JWT carries no role claim, so Roles=Admin would lock out admins. Needs a role claim first.
- AddProductImages migration is data-only (table made by AddCartDomain).
- Client: replacing the main image deletes the old main; gallery order only reorders existing images (new uploads append).

### Morpheus — Conversion roadmap audit
Date: 2026-10-31 · Status: AUDIT (analysis only, findings document)

Read-only audit findings (no source modified). E-commerce health check: typical e-com 1–3% conversion; recovery goal targets abandoned carts (∼70% of carts, recovery emails win back ∼5–10%).

#### Findings summary
- Honesty issues: stock urgency hardcoded ("Selling Fast"), no variant/size model, qty uncapped by stock; shipping cost shown but not charged.
- SEO/preview: no title/meta/OG/JSON-LD; SPA without SSR; no sitemap/robots.
- Guest checkout path unclear; only Stitch gateway; no transactional emails; `ICartRecoveryNotifier` only logs.
- Image perf: no lazy loading/srcset; search/sort/filters missing; no analytics.
- Positives: reviews exist, cart persistence + recovery tokens, Cloudinary gallery, outbox/webhooks.

#### Quick wins (1–2 days each)
1. Shipping mismatch: charge or remove consistently; add free-shipping threshold bar.
2. Honest stock: "Only N left" when qty ≤ 5; "Out of stock" disables CTA; cap qty to stock; remove fake urgency.
3. SEO basics: real title, meta description, OG tags, per-route Title/Meta service, robots.txt, favicon/theme.
4. Image perf: loading="lazy", width/height, decoding=async, Cloudinary transforms + srcset.
5. Trust & delivery: estimate, returns summary, payment badges on PDP/cart/checkout.
6. Accessibility: alt text, button labels, focus, keyboard nav, color contrast, form labels/aria-live.
7. Analytics events: GA4/Meta pixel integration (view_item, add_to_cart, begin_checkout, purchase).
8. Sort/filter: price, newest, rating, in-stock via query params.

#### Medium (3–8 days)
- Transactional email service (SMTP/SendGrid behind `IEmailSender`).
- Real abandoned-cart recovery: 3-step sequence, consent, recovery link, track in `CartEvent`.
- Guest checkout: nullable `Orders.UserId`, email capture first, optional account creation post-purchase.
- Discount codes: entity, validate endpoint, apply on payment.
- Reviews upgrade: verified-buyer badge, photos, rating histogram, JSON-LD.
- Related/cross-sell: same category, frequently-bought-together, in-cart upsell.
- Structured data + sitemap: Product/Offer/Breadcrumb JSON-LD; dynamic sitemap.xml.
- Newsletter popup: exit-intent/footer with incentive (10% off), `Subscriber` table, consent (POPIA).
- Order tracking: guest lookup by reference+email, status timeline, courier tracking field.
- Wishlist: `WishlistItem` table, heart icon, move-to-cart, guest via localStorage.
- Payment options: EFT/Payflex/Ozow/Apple Pay; show real BNPL if integrated.

#### Larger (2+ weeks)
- Variants/sizes (`ProductVariant`: option, SKU, stock, price).
- SSR/prerender (Angular Universal).
- Shipping engine: zones/weights, live courier rates, tracking webhooks.
- Search upgrade: typo-tolerant/autocomplete (Meilisearch), faceted filters.
- Personalisation, A/B testing, loyalty/referrals, SMS/WhatsApp recovery.

#### Top 5 recommended next
1. Fix shipping mismatch (quick win 1).
2. Transactional email + order confirmation (Medium 1).
3. Real cart recovery sequence (Medium 2).
4. Guest checkout + email capture (Medium 3).
5. Analytics + SEO + honest stock (Quick wins 7, 3, 2).

---

### Neo — Conversion API contract (final)
Date: 2026-10-31 · Base: `https://localhost:7148/api`. JSON camelCase. Money: ZAR (2 dp). Guest: `X-Cart-Session` header (8–64 chars, [A-Za-z0-9-]); JWT for logged-in. Errors: 400/404 `{ "message":"..." }`, 429 rate limit.

#### 1. Shipping (single source)
- Config: `Shipping:FlatRate` (63.99), `Shipping:FreeThreshold` (1000, UI banner says R1000 but client hard-codes 599 — stop hard-coding, read from API).
- `GET /shipping/quote?subtotal=450.00` → `{ "subtotal", "shipping", "isFree", "flatRate", "freeShippingThreshold", "amountUntilFreeShipping", "currency":"ZAR" }`
- CartDto gains: `subtotal`, `shipping`, `discountCode`, `discountAmount`, `grandTotal`, `freeShippingThreshold`, `amountUntilFreeShipping`, `isFreeShipping`. Old `total` = subtotal (items only).

#### 2. Discounts
- `POST /discounts/validate` `{ "code", "email", "subtotal" }` → `{ "valid", "message", "code", "type":"Percent|Fixed", "value", "discountAmount", "expiresAtUtc" }` (always HTTP 200).
- `POST /cart/discount` `{ "code", "email" }` → CartDto. `DELETE /cart/discount` → CartDto.
- Server re-prices on payment; client totals never trusted.
- **Admin** CRUD: `GET/POST /admin/discounts`, `GET/PUT/DELETE /admin/discounts/{id}`.

#### 3. Payment / guest checkout
- `POST /payments` (anonymous OK; email required; adds optional `discountCode`) → 202 + `orderNumber`, `subtotal`, `shipping`, `discountAmount`, `total`.
- Stock: 400 `{ "message":"'Lamp' only has 3 left." }` if qty > stock.
- Order confirmation email sent server-side on success.

#### 4. Order tracking (guest)
- `GET /orders/track?orderNumber=FG-XXXXXXXX&email=a@b.com` → 404 if mismatch (no enumeration), else `{ "orderNumber", "status":"Paid|Pending|Fulfilled", "orderDate", "paidAtUtc", "subtotal", "shipping", "discountAmount", "total", "shippingCity", "items" }`.
- Rate-limited.

#### 5. Newsletter / popup reward (server-side random)
- `POST /newsletter/subscribe` `{ "email", "segment", "source":"popup|footer|checkout", "consent":true }` → `{ "subscribed", "alreadySubscribed", "reward":{ "code", "percent", "expiresAtUtc", "firstOrderOnly", "isExisting" } }`.
- Draw: 10% (70%), 15% (25%), 25% (5%). Reveal after response; never client-side.
- Same email again → same reward with `isExisting:true` (no re-roll). Single-use, 7d, first-order-only, emailed.
- Rate-limited.
- `GET /newsletter/unsubscribe?token=...` → 200 `{ "unsubscribed":true }`. No marketing/recovery emails to unsubscribed.

#### 6. Abandoned cart recovery
- Email link: `{ClientBaseUrl}/shopping-cart?recover={token}` → client calls `GET /cart/recover/{token}` to load.
- Unsubscribe link: `{ClientBaseUrl}/unsubscribe?token=...`.
- Email only goes out if `POST /cart/email` captured email first.

#### 7. Products
- ProductDto / ProductListItemDto / ProductDetailDto gain: `lowStock` (bool, qty ≤ 5 and > 0), `averageRating`, `reviewCount`.
- UI: "Only N left" iff lowStock; "Out of stock" iff !inStock || qty==0; remove hard-coded banner.
- `GET /products/list?category=&sort=newest|price_asc|price_desc|rating&inStock=true&minPrice=&maxPrice=&page=1&pageSize=24&q=` → `{ "items", "page", "pageSize", "totalCount" }`.
- `GET /products/{id}/related?take=4` → ProductDto[] (same category, no self, in-stock first).
- Add/PUT qty capped to stock; out of stock → 400.

#### 8. Reviews
- `GET /reviews/get-reviews?productId=1` → approved only: `[{ id, name, comment, rating, createdAt, isVerifiedBuyer }]`.
- `GET /reviews/summary?productId=1` → `{ "average", "count", "histogram":{"1":0,"2":0,...,"5":7} }`.
- `POST /reviews/add-review` `{ productId, name, comment, rating(1-5), email? }` → 202 `{ "message", "isVerifiedBuyer" }`.
- **Admin**: `GET /reviews/admin/pending`, `POST /reviews/admin/{id}/approve`, `DELETE /reviews/admin/{id}`.

#### 9. SEO
- `GET /sitemap.xml` and `GET /robots.txt` served by API host (root, not /api). Config `Site:ClientBaseUrl` for `<loc>`.
- If Angular host differs, proxy or copy to client.

#### Config keys (ops)
- `Smtp:Host/Port/User/Password/FromAddress/FromName/UseSsl` (empty Host ⇒ emails logged, not sent).
- `Site:ClientBaseUrl`, `Shipping:FlatRate`, `Shipping:FreeThreshold`, `Recovery:Steps` (min: 60/1440/4320), `Popup:*`.

#### Addendum
- Order confirmation email links to `/track-order?orderNumber=&email=` (client side).
- CartDto also returns `isFreeShipping`.
- Migration `AddConversionFeatures` generated.

---

### Neo: Cart domain implementation (conversion)
Date: 2026-10-31

- Cart identity: JWT NameIdentifier → UserId; else `X-Cart-Session` header.
- Server-authoritative prices/names; qty capped at Product.Qty; out-of-stock → 400.
- Merge (`POST api/cart/sync`): guest (server) + client lines → max() per product, sum into user cart, delete guest. No guest cart → raise qty only (no double-count on repeat).
- Abandonment: Active/Recovered carts with items older than `Cart:ExpireAfterDays` → Expired. Activity on Abandoned/Expired → Recovered.
- Admin endpoints require `[Authorize(Roles="Admin")]`; TokenService adds Role claim.
- `ICartRecoveryNotifier` (logging stub); email cap `Cart:MaxRecoveryEmails`.
- Migration `AddCartDomain` includes full model (also Payments/Outbox/Inbox/ProductImages, Orders.PaymentId/PaidAtUtc, PaymentMethod nullable). Trinity/Owner C: do NOT re-generate; add only future model-only migrations. ProductImages data-copy NOT in migration yet.
- Trinity hook: `ICartService.MarkCheckedOutAsync(cartId, orderId)`, `GetCartAsync(cartId)`. Client: `getCartId()`, `setCartEmail(email)`.
- Tests: 64 pass (run from fresh copy, VS locks bin/).

---

### Neo: Session persistence fix
Date: 2026-10-31

**Decision**: Access token in memory; session restored on app start via APP_INITIALIZER POST /api/auth/refresh with HttpOnly refresh cookie.

- Refresh cookie: HttpOnly, Secure, SameSite=None, Path=/api/auth, 14d persistent, same in login/refresh/logout. Legacy Path=/ cookie deleted on login/logout.
- Refresh tokens rotate only when older than 1h (concurrent tabs/requests don't revoke each other).
- Client refresh single-flight (shareReplay); interceptor skips /auth/*, redirects to /login only if was signed in.
- CORS: set `Cors:AllowedOrigins` (env `Cors__AllowedOrigins__0`) to production Angular origin — REQUIRED in prod. localhost:4200 stays allowed.
- ClockSkew: 30s → 1min. Access token: 15 min unchanged. Auth:AdminEmails role logic unchanged.
- Caveat: Safari/iOS ITP blocks cross-site cookies; if SPA and API on different registrable domains, serve both under one domain or proxy /api for mobile reliability.

---

### Trinity: Conversion client implementation
Date: 2026-10-31

- Analytics: `AnalyticsService` → `window.dataLayer`; no-op unless `environment.analytics.enabled`; optional gtag via measurementId.
- SEO: client-side `SeoService` + JSON-LD Product (JS-rendered). SSR NOT enabled (needs server/hosting changes); sitemap.xml/robots.txt served by API, proxy/copy to client.
- Popup code stored in localStorage `PENDING_CODE_KEY`; cart/checkout auto-apply via `POST /cart/discount`.
- Routes added: `/cart?recover=`, `/track-order`, `/unsubscribe?token=`.
- Flags: hero "1,200+ Happy Customers" + BNPL text with no integration — left as-is, needs business decision.
- Removed: fake PayPal/Apple Pay buttons, fake "Selling Fast" banner.
- Blocked on Neo: all new endpoints (newsletter, discounts, shipping/quote, orders/track, products/list, related, reviews/summary, payments w/ discountCode/orderNumber) must be live; client has fallbacks only for products/list.

---

### Trinity: Mobile list layout
Date: 2026-10-31 · Files: Frugool-Angular/src/app

Fix: mobile-only media queries. ≤768px: hide nav spacer (.nav-spacer), compact banner (no subtitle, single scrollable category row). ≤480px: tighten list-of-items spacing. (app.component.html/.css, banner.component.css, list-of-items.component.css; no auth files touched.)

---

## Governance

- All meaningful changes require team consensus
- Document architectural decisions here
- Keep history focused on work, decisions focused on direction
