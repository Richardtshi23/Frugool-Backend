
## 2026-10-31 Step 0
- Target DB: SQL Server, single instance. Replaced InitialPostgres with InitialSqlServer (dotnet ef migrations add InitialSqlServer -o Migrations; no DB needed).
- Test project HolyWater.Server.Tests (xUnit + EF InMemory 9.0.10); server csproj excludes HolyWater.Server.Tests\** from compile.
- EF warns decimals w/o precision: OrderItem.Subtotal/UnitPrice, Orders.TotalAmount (fix in a later migration).
- Npgsql packages still referenced in csproj; unused, can be removed.

## 2026-12-30 Drift check
- model vs snapshot: 'dotnet ef migrations add' produced EMPTY migration (no code-side drift); removed it. If columns are missing in a live DB, it is un-applied migrations (run 'dotnet ef database update'); InitialPostgres->InitialSqlServer history reset means old DBs need recreation. Still pending: decimal precision on OrderItem.Subtotal/UnitPrice, Orders.TotalAmount (warning only).
