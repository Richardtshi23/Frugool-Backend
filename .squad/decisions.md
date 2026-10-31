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

## Governance

- All meaningful changes require team consensus
- Document architectural decisions here
- Keep history focused on work, decisions focused on direction
