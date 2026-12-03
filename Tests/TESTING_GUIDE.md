# Pactkeeper Report 5 Testing Guide

This directory contains the executable automated test suites backing **Report 5** ([Report5_Test Documentation.docx](../../../Document/Report5_Test%20Documentation.docx), [Report5_Test Report.xlsx](../../../Document/Report5_Test%20Report.xlsx), and [Report5_Unit Test.xls](../../../Document/Report5_Unit%20Test.xls)).

---

## 1. Test Directory Structure

```text
Project/Backend_Pactkeeper/Tests/
├── GameInventoryApi.Tests/
│   ├── GameInventoryApi.Tests.csproj     # xUnit 2.9.3 + Moq 4.20.72 + Coverlet 6.0.4
│   ├── RankingServiceTests.cs            # FN01 (9 tests)
│   ├── GachaServiceTests.cs              # FN02 (10 tests — includes DF-15 hard pity 80 & history)
│   ├── ShopServiceTests.cs               # FN03 (9 tests — daily/overnight windows & quota reset)
│   ├── PurchaseOrderServiceTests.cs      # FN04 (7 tests — PayOS idempotency & cancellation guards)
│   ├── RewardEvaluationServiceTests.cs   # FN05 (7 tests — multi-type rules & SignalR notifications)
│   ├── PlayerProfileServiceTests.cs      # FN06 (9 tests — BR-04 class-weapon restriction & duplicates)
│   ├── BalanceAnalyticsServiceTests.cs   # FN07 (7 tests — >=60%/<=40% outliers & test_patch filter)
│   ├── AdminSecurityHelperTests.cs       # FN08a (10 tests — PBKDF2 & RBAC boundaries DF-14)
│   └── AuthServiceTests.cs               # FN08b (5 tests — staff login ACTIVE/LOCKED/BANNED states)
├── run_api_tests.ps1                     # 38 safe non-destructive live API integration checks
├── api_test_results.json                 # Latest output from run_api_tests.ps1
└── TESTING_GUIDE.md                      # This guide
```

---

## 2. Running Backend Unit Tests (`Report5_Unit Test.xls` — 73/73 Passed)

> **Important Note:** When the local Backend (`GameInventoryApi.exe`) is running in `Debug` mode on `http://localhost:5276`, always pass **`-c Release`** to `dotnet test` so MSBuild does not collide with the locked `bin\Debug\net9.0\GameInventoryApi.exe` binary.

### Run all 73 Unit Tests:
```powershell
cd "C:\FPT Education\Semester 9\SEP490\Project\Backend_Pactkeeper"
dotnet test .\Tests\GameInventoryApi.Tests\GameInventoryApi.Tests.csproj -c Release --verbosity normal
```

### Run with Coverlet Code Coverage (Cobertura XML & TRX report):
```powershell
dotnet test .\Tests\GameInventoryApi.Tests\GameInventoryApi.Tests.csproj -c Release `
  --collect:"XPlat Code Coverage" `
  --results-directory .\Tests\GameInventoryApi.Tests\TestResults `
  --logger "trx;LogFileName=results.trx"
```

### Run a single module or individual test case (e.g., during Defense 1.1 live verification):
```powershell
# Run FN02 (Gacha + DF-15 Pity regression) only
dotnet test .\Tests\GameInventoryApi.Tests\GameInventoryApi.Tests.csproj -c Release --filter "FullyQualifiedName~GachaServiceTests"

# Run a specific UTCID (e.g., FN02 UTCID03)
dotnet test .\Tests\GameInventoryApi.Tests\GameInventoryApi.Tests.csproj -c Release --filter "FullyQualifiedName~GachaServiceTests.UTCID03"
```

---

## 3. Running Live API Integration Tests (`Report5_Test Report.xlsx`)

The script `run_api_tests.ps1` runs **38 safe, non-destructive API checks** (public read-only catalogs, strict JWT `HTTP 401` guards across protected player/staff routes, invalid staff/Google OAuth login rejection, forged PayOS webhook `HTTP 400` rejection, Swagger availability, and average/p95 latency measurement) without mutating MongoDB data.

### Run against local Backend (`http://localhost:5276`):
```powershell
powershell -ExecutionPolicy Bypass -File "C:\FPT Education\Semester 9\SEP490\Project\Backend_Pactkeeper\Tests\run_api_tests.ps1" -BaseUrl "http://localhost:5276"
```

### Run against deployed production Backend (VPS Swagger):
```powershell
powershell -ExecutionPolicy Bypass -File "C:\FPT Education\Semester 9\SEP490\Project\Backend_Pactkeeper\Tests\run_api_tests.ps1" -BaseUrl "https://srpg-backend.duckdns.org"
```

### Additional manual RBAC verification via Swagger UI:
1. Open [http://localhost:5276/swagger/index.html](http://localhost:5276/swagger/index.html) or [https://srpg-backend.duckdns.org/swagger/index.html](https://srpg-backend.duckdns.org/swagger/index.html).
2. Execute `POST /api/Auth/login` using a Staff test account (Admin / Moderator / Technical Support) and copy the returned `token`.
3. Click **Authorize** in the top-right corner of Swagger UI and enter `Bearer <token>`.
4. Verify role-based access enforcement:
   - **Admin:** Permitted on `GET /api/admin/accounts`, `GET /api/admin/roles`, `GET /api/admin/audit-logs`, `GET /api/Analytics/balance`, and `GET /api/admin/system-config/game-ports`.
   - **Moderator:** Permitted on `GET /api/Player/all` and `GET /api/Analytics/balance`, but blocked (`403 Forbidden`) on `GET /api/admin/accounts` and `GET /api/admin/roles`.
   - **Technical Support:** Permitted on `GET /api/admin/server-health`, `GET /api/admin/diagnostics/summary`, and `GET /api/Support/admin/players`, but blocked (`403 Forbidden`) on `GET /api/admin/accounts`.

---

## 4. Running Static Lint & Build Gates (Backend, Admin, SDK, Landing)

```powershell
# 1. Backend Release Build (expected: 0 Warnings, 0 Errors)
dotnet build "C:\FPT Education\Semester 9\SEP490\Project\Backend_Pactkeeper\GameInventoryApi.csproj" -c Release

# 2. Admin Portal (oxlint + TypeScript + Vite build)
cd "C:\FPT Education\Semester 9\SEP490\Project\Admin_Pactkeeper"
npm run lint
npm run build

# 3. SDK Player Web Portal (oxlint + TypeScript + Vite build)
cd "C:\FPT Education\Semester 9\SEP490\Project\SDK_Pactkeeper"
npm run lint
npm run build

# 4. Landing Page (TypeScript + Vite build)
cd "C:\FPT Education\Semester 9\SEP490\Project\Landing_Pactkeeper"
npm run build
```

---

## 5. Merging Unity Test Cases (For the Unity Team Member)

Dedicated blank placeholders matching the exact template formatting are reserved for Unity testing:

1. **`Report5_Unit Test.xls` -> Sheet `FN09_Unity_TBD`**:
   - Populate `Function Name`, `Lines of code`, `UTCID01..UTCID15`, `Condition` / `Confirm` rows (`O` markers), `Type (N/A/B)`, `Passed/Failed (P/F)`, and `Executed Date`.
   - The `Statistics` sheet is already linked via formulas to `'FN09_Unity_TBD'!A7..O7` and will aggregate automatically.
2. **`Report5_Test Report.xlsx` -> Sheet `7_Unity_Client`**:
   - Enter Unity test cases starting from ID **`ST-45`** in column `A12+` (keep the `ST-` prefix so `=COUNTIF(A12:A1000,"ST-*")` counts accurately).
   - Record Round 1 (column `F`) and Round 2 (column `I`) statuses using `Passed`, `Failed`, `Pending`, or `N/A`.
   - The `Test Statistics` sheet is already linked via formulas to `'7_Unity_Client'!B7:E7` and `B4`.
3. **`Report5_Test Documentation.docx` -> Sections `II.1`, `II.4`, `II.5`**:
   - After merging the Unity test cases, update the two Unity rows (`Unity Unit Tests (FN09_Unity_TBD)` and `Unity Client System Tests (7_Unity_Client)`) in Table `5.1 Test Execution Summary`.
