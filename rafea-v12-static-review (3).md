# Rafea v12 — Static Review and Execution Blockers

**Date:** 22 December 2026  
**Source:** uploaded `rafea-v12.zip`  
**Scope:** source/configuration review only. No application code was modified in this pass.

## Executive result

The requested first gate (`dotnet build` and `dotnet test`) could not run because this execution environment has no .NET SDK, runtime, MSBuild, or C# compiler. `dotnet --info`, `dotnet build Rafea.sln`, and `dotnet test Rafea.sln` each stop with `dotnet: command not found`. An attempt to obtain the SDK was blocked by unavailable DNS/network access. Since build/test is the first requested step, I did not make unverified C# or EF migration changes and did not claim the subsequent runtime/mobile steps passed.

## Checks actually executed

| Check | Result | Notes |
|---|---|---|
| ZIP integrity (`unzip -t`) | PASS | No compressed-data errors. |
| JSON parsing | PASS | 6 JSON files parsed. |
| Project/build XML parsing | PASS | 8 `.csproj` files parsed. |
| JavaScript syntax (`node --check`) | PASS | 7 `.js` files checked, 0 syntax failures. |
| .NET SDK discovery | BLOCKED | `dotnet` not installed or discoverable. |
| `dotnet build Rafea.sln` | NOT RUN | CLI unavailable (`dotnet: command not found`). |
| `dotnet test Rafea.sln` | NOT RUN | CLI unavailable (`dotnet: command not found`). |
| Android/iOS or real mobile browser test | NOT RUN | No device/emulator or built/published app in this environment. |

These syntax and archive checks are not a substitute for compiling the C# solution or running tests.

## Findings by requested step

### 1. Build and tests

**Status: BLOCKED — not passed.**

The environment does not contain `dotnet`, `msbuild`, `csc`, `mcs`, Mono, or a cached SDK. Network/DNS prevented downloading the SDK. No build/test output exists to fix against. The existing test suite contains tests for barcode parsing, sale idempotency, stock movements, returns, shift cash, and other business flows, but none could be executed here.

### 2. Mobile offline operation and sync

**Status: NOT RUNTIME-TESTED. Static review found concrete gaps.**

- The published service worker caches the app shell and selected catalog GET endpoints. The development `service-worker.js` is a stub and does not implement offline caching.
- `PosStateService.InitializeAsync` restores a locally stored session and catalog cache, then still calls the server for shift/held-sale refresh. Offline behavior of those screens was not tested.
- Offline sale persistence is through IndexedDB `outbox`. However, `EnqueueOutboxAsync` silently returns when the JS storage module is unavailable. The caller can still clear the cart or show an `OFFLINE` completed receipt. This creates a possible false-success/data-loss path if local persistence fails.
- The queue is periodically retried every 30 seconds; no explicit browser `online` event handler was found in the reviewed path.
- No mobile camera/barcode scan, offline sign-in, offline sale, or reconnection test was run.

### 3. Rejected invoices and retry UI

**Status: PARTIALLY PRESENT ON SERVER; MISSING IN CLIENT.**

- API route `POST /api/v1/sync/sales` exists and returns accepted and rejected invoice records (`SyncRejectedSaleDto` includes a code and Arabic reason).
- `RafeaApiClient.SyncSalesAsync` exists, but `PosStateService.TrySyncOutboxAsync` does not use it. It sends each sale through `CreateSaleAsync` instead.
- Non-network failures remain in IndexedDB, but the outbox record does not store a rejection status/reason and no rejected-invoices screen or manual retry control was found.

### 4. Offline item creation and scale barcodes

**Status: NOT IMPLEMENTED IN REVIEWED FLOWS; NOT TESTED.**

- `ItemsPage.SaveItemAsync` sends new item creation directly to `Api.CreateItemAsync`; there is no offline draft/outbox path for items.
- Quick item creation in `CashierPage.SaveQuickNewItem` also calls the API directly.
- Barcode lookup first calls the server. Its offline fallback matches an exact barcode already attached to a cached catalog item. It does not run the scale-barcode parser locally, so scale/weight labels are not demonstrated to work offline.
- The regular item form already has a visible barcode field and EAN-13 generator. The cashier quick-add form also has a barcode input. Visibility exists in source; UI rendering was not runtime-tested.

### 5. EF Core migrations and data preservation

**Status: NOT IMPLEMENTED.**

- No migrations directory and no model snapshot were found.
- `SeedDataLoader.EnsureSeededAsync` calls `db.Database.EnsureCreatedAsync()`.
- There is no migration upgrade path in the repository. A data-safe migration cannot be responsibly generated/applied without the SDK/tooling and a representative database backup/schema to validate against.

### 6. .NET 10 upgrade

**Status: NOT STARTED.**

- All 8 project files target `net8.0`.
- `Dockerfile` uses `mcr.microsoft.com/dotnet/sdk:8.0` and `aspnet:8.0`, and references `net8.0` publish output.
- No framework/package/Docker upgrade was applied because it could not be built or tested here.

### 7. Tenant and branch isolation

**Status: CONFIRMED HIGH-PRIORITY SECURITY GAP.**

`src/Rafea.Api/Auth/HttpTenantContext.cs` hardcodes:

- `TenantId => RafeaConstants.DemoTenantId`
- `BranchId => RafeaConstants.MainBranchId`

The reviewed token claims include user/name/role/device/permissions but do not establish tenant and branch claims. Changing only the context getters would not be sufficient; login/bootstrap, token issuance, branch authorization, EF query filters, write validation, and tenant onboarding must be updated together and tested with at least two tenants and two branches. No multi-tenant isolation test was found in the existing test inventory.

### 8. Mobile screens, inventory, shifts, returns

**Status: STATIC REVIEW ONLY; no functional tests executed.**

The reviewed service code contains these risks requiring targeted regression tests and likely fixes:

- `RecordWastageAsync` subtracts the requested quantity without checking that it is less than or equal to current stock. It can produce negative stock.
- `CreateReturnAsync` calculates previously returned quantities and validates the remaining returnable quantity, but the read/check/write is not protected by an explicit transaction/locking strategy. Concurrent return requests could race past the check.
- `OpenShiftAsync` checks for an open shift and computes `ShiftNumber` using count-plus-one before saving; concurrent requests may race unless enforced by database constraints/transaction strategy.
- The current POS initialization still makes online shift/held-count requests after catalog fallback, so offline mobile navigation around those pages needs testing and likely local state handling.

These are static code-review findings, not proof of a production incident. They should be covered by concurrency and boundary tests before changing production data logic.

### 9. Settings colors, customer spend, barcode display

**Status: MIXED.**

- **Theme colors:** the preset handler (`SettingsPage.ApplyPreset`) only changes the CSS variable via JavaScript. It does not update the draft settings value and does not persist the selected preset. Therefore the preset may look applied for the current page but not survive reload/login.
- **Customer total spend:** `CustomersPage` currently displays balance, credit limit, points and phone. No total purchase/spend amount or customer-spend button was found in the reviewed page/DTO path.
- **Barcode on item creation:** the normal item form already renders a barcode input and generate button. Source evidence confirms the field exists; it has not been tested in an actual browser/device session.

## Why I stopped before editing

The task explicitly orders build/test first and requires a tested result after each step. Making framework-wide, migration, offline queue, and tenant-security changes without a compiler or running database would risk delivering a source tree that does not compile or that damages existing data. No code changes were made in this pass, and the uploaded v12 source remains unchanged.

## Required environment to continue safely

Use a build agent or workstation with the .NET 10 SDK, NuGet network access, and a disposable PostgreSQL/SQLite test database plus a backup copy of the real database. First run:

```bash
dotnet --info
dotnet restore Rafea.sln
dotnet build Rafea.sln -c Release --no-restore
dotnet test Rafea.sln -c Release --no-build
```

Then proceed in the requested order: .NET 10 compatibility fixes; tests; durable offline outbox and rejection UI; offline item/scale barcode handling; migration generation and SQL review against a restored backup; tenant/branch isolation tests; inventory/shift/return boundary and concurrency tests; and mobile device/emulator acceptance tests. Do not run migrations on the production database before reviewing the generated SQL and confirming a restorable backup.
