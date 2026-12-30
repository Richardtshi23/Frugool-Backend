
## 2026-10-31 — Work Package A (cart domain)
- Backend: Cart/CartItem/CartEvent/CartStatus, ICartService/CartService, AbandonedCartService (BackgroundService, PeriodicTimer), LoggingCartRecoveryNotifier, CartController (api/cart), CartServiceCollectionExtensions.AddCartFeature, Cart config in appsettings. Migration AddCartDomain generated (also contains the other agents' Payments/Outbox/Inbox/ProductImages/Orders model changes present at generation time).
- TokenService now emits a Role claim (needed for [Authorize(Roles="Admin")]).
- Client (Frugool-Angular): cart.service.ts local-first + server sync, cart-admin.service.ts, admin-abandoned-carts component (route /adminAbandonedCarts). ng build OK.
- Tests: HolyWater.Server.Tests/CartTests.cs (10 tests, pass). Unrelated failing: ProductImageTests.Validator_RejectsBadFiles (other agent).

## 2026-10-31 Neo (products, second pass)
- Implemented Package C: ProductImage entity/config, IImageStorage (Cloudinary, limit 1600px, no crop), ImageValidator (jpeg/png/webp, 5MB, magic bytes, max 8 extras), IProductImageService, async ProductsAdminService (UpdateAsync fixed), controller routes, public product detail returns Images/GalleryImages. Angular: product-form + image-uploader components, fixed product-admin.service routes, item page uses real gallery.
- ProductImages table was created by AddCartDomain (whole-model migration); AddProductImages only holds the data-copy SQL of Product.Image -> primary row.

## 2026-10-31 Neo (session persistence fix)
- Root causes: refresh cookie attrs differed between login (Path=/, Secure=false, SameSite=None -> rejected by browsers), refresh and logout (Path=/api/auth, Strict); logout sent no cookie (withCredentials:false) so tokens never revoked; client kept token in memory only with no APP_INITIALIZER, so every reload lost the session; refresh rotation + non-single-flight interceptor (isRefreshing flag dropped concurrent 401s) caused revoked-token failures; CORS only allowed localhost:4200; /auth/me lacked [Authorize]/UseAuthentication.
- Fixes: shared SetRefreshCookie (Secure, SameSite=None, Path=/api/auth), rotate only if token >1h old, Cors:AllowedOrigins config, UseAuthentication, ClockSkew 1min; Angular single-flight refresh, APP_INITIALIZER restore, interceptor rewrite, no localStorage token. Admin role claim untouched. Tests: AuthSessionTests (2) + auth.service.spec (3). Note: dotnet build to bin is locked by a running HolyWater.Server (VS); verified via OutDir override.

## 2026-10-31 Conversion features
Implemented shipping, email (MailKit), recovery sequence, guest checkout, discounts, newsletter popup reward, stock, related/sort/reviews, sitemap/robots. Migration AddConversionFeatures. 64 tests pass.
