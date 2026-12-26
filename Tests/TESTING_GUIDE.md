# Hướng dẫn Kiểm thử Backend — `Backend_Pactkeeper` (Report 5)

Tài liệu này giải thích **dễ hiểu từ tổng quan đến chi tiết** cách bộ kiểm thử tự động của `Backend_Pactkeeper` hoạt động, cách chạy lại toàn bộ bài test trên máy cá nhân hoặc CI, và cách kết quả test liên kết 1-1 với 3 tài liệu **Report 5** của nhóm **GFA26SE91 (Pactkeeper)**.

---

## 1. Bức tranh tổng thể — 3 tầng kiểm thử là gì?

Để người đọc (và Hội đồng bảo vệ) thấy rõ hệ thống được kiểm thử có phương pháp chứ không chỉ viết test rời rạc, bộ test Backend được chia thành **3 tầng (Test Levels)** theo đúng chuẩn **ISTQB & SEP490**:

| Tầng kiểm thử (Level) | Kiểm tra cái gì? | Chạy bằng cách nào? | Có đụng MongoDB thật không? |
| :--- | :--- | :--- | :--- |
| **1. Component (Unit Test)** | Kiểm tra **từng hàm nghiệp vụ đơn lẻ** (tính điểm Elo, chia bậc Rank, tỉ lệ Pity Gacha ở mốc 80, giới hạn 5 bản sao vũ khí, reset giới hạn Shop ngày/tuần, băm mật khẩu PBKDF2, đánh giá điều kiện Quest, tính điểm CSAT 1–5...). | `xUnit + Moq / InMemoryMongoRepository` trong thư mục `Unit/FN19..FN29`. | **Không** — chạy 100% trong RAM, siêu nhanh (< 1 giây). |
| **2. Integration (API Test)** | Kiểm tra **đường đi HTTP thật** qua đầy đủ ASP.NET Core (`Routing → JWT Auth → RBAC PermissionAuthorizationHandler → Controller → Service`): kiểm tra từ chối dữ liệu sai (`400`/`404`), chặn người chưa đăng nhập (`401`) hoặc sai quyền RBAC (`403`), và **chuyển trạng thái thực thể** (`TR-05`..`TR-10`, kể cả chuyển trạng thái bị cấm). | `ASP.NET Core TestServer` (`BackendTestServerFactory`) trong thư mục `Integration/`. | **Không** — dùng `InMemoryMongoRepository<T>`, an toàn tuyệt đối. |
| **3. System (E2E Workflow & NFR) + Live Swagger** | Kiểm tra **luồng nghiệp vụ trọn vẹn nhiều bước** (`WF-06`..`WF-08`, ví dụ: Nạp gói X2 → Quay Gacha → Mua Shop → Kiểm tra số dư Gem), đo **NFR** (Security RBAC matrix, Reliability Idempotency chống cộng trùng Gem, Performance độ trễ p95) và **bắn probe an toàn trực tiếp lên server thật** `https://srpg-backend.duckdns.org` (bao gồm kiểm tra phân quyền thật 3 vai trò Admin / Moderator / Technical Support). | `System/` (`xUnit TestServer`) + `run_live_swagger_tests.ps1` (HTTP thật lên Swagger live). | **Không ghi/sửa DB thật** — script Live Swagger chỉ gọi endpoint đọc công khai, kiểm tra chặn `401` ẩn danh và kiểm tra GET `200`/`403` theo từng role JWT. |

---

## 2. Bản đồ liên kết giữa Code ↔ Excel ↔ Report 5 Word

Mỗi dòng trong Report 5 đều có mã định danh khớp **1-1** với mã nguồn test thật:

```text
Backend_Pactkeeper/Tests/
├── Unit/FN19..FN33_*.cs     ──►  Report5_Unit Test.xlsx
│     (UTCID01..UTCID11)            • 15 sheet FN-19..FN-33 theo chuẩn ma trận tổ hợp tham số (Condition / Confirm)
│                                   • Dòng "TC ID (if counted)" nối sang TC-134..TC-240
│
├── Integration/*.cs         ──►  Report5_Test Cases.xlsx
├── System/*.cs                     • Sheet Commitment: 22 mục Backend (F-10..F-18, WF-06..08, TR-05..11, NFR-02..04)
├── run_backend_tests.ps1           • Sheet Test Cases: 99 test cases Backend (TC-134..TC-214, TC-223..TC-240)
└── run_live_swagger_tests.ps1      • Sheet Test Runs: RUN-03 (195 xUnit) & RUN-04 (94 Live Swagger probes)
                                    • Sheet Test Statistics: tự động tính % đạt ngưỡng Hội đồng 1.1 (41/41 = 100%)
                                             │
                                             ▼
                                  Report5_Software Test Documentation.docx
                                    • Mục 1: Môi trường & lệnh chạy lại
                                    • Mục 2: Bảng test case đại diện (khớp mã TC-xxx)
                                    • Mục 3: Bảng kết quả tổng hợp Unity + Backend (RUN-01..RUN-04)
                                    • Mục 4–7: Defect Summary, NFR, Validation & Ma trận truy vết
```

> **Lưu ý quan trọng:** Toàn bộ phần kiểm thử **Unity (`F-01..F-09`, `WF-01..WF-05`, `TR-01..TR-04`, `NFR-01`, `TC-001..TC-133`, `TC-215..TC-222`, `FN-01..FN-18`)** do thành viên **Le Nguyen Tuan Khoa** thực hiện được **giữ nguyên 100%**, không chỉnh sửa. Phần Backend được nối tiếp sạch sẽ (`F-10..F-18`, `WF-06..WF-08`, `TR-05..TR-11`, `NFR-02..NFR-04`, `TC-134..TC-214` & `TC-223..TC-240`, `FN-19..FN-33`).

---

## 3. Cấu trúc thư mục `Tests/`

- `Tests/GameInventoryApi.Tests/Infrastructure/`
  - `InMemoryMongoRepository.cs`: Kho lưu trữ giả lập trong RAM cài đặt đúng interface `IMongoRepository<T>`, giúp mọi test chạy độc lập, tự dọn sạch sau mỗi test.
  - `BackendTestServerFactory.cs`: Khởi tạo ASP.NET Core `TestServer` thật với toàn bộ Controller, JWT Bearer, hệ thống phân quyền RBAC (`PermissionPolicyProvider` + `PermissionAuthorizationHandler`) và dữ liệu catalog chuẩn.
- `Tests/GameInventoryApi.Tests/Unit/`
  - `FN19_AdminSecurityHelperTests.cs` — Băm/xác thực mật khẩu PBKDF2, lọc & giới hạn quyền RBAC theo role (`BR-01, BR-02, BR-27`).
  - `FN20_AuthServiceTests.cs` — Đăng nhập kèm lịch sử/audit, chặn tài khoản bị Ban/Lock, đổi mật khẩu ≥ 8 ký tự (`BR-01, BR-19, BR-27`).
  - `FN21_PlayerProfileServiceTests.cs` — Trang bị vũ khí đúng class, chuyển trinket, trần 5 bản sao & quy đổi Gem trùng lặp (`BR-03, BR-04, BR-06, BR-22`).
  - `FN22_GachaServiceTests.cs` — Trừ Gem 1x/10x, hard pity mốc 80, chặn banner tắt/hết hạn, luồng tutorial `NeedGacha` (`BR-20, BR-21, BR-22`).
  - `FN23_ShopServiceTests.cs` — Mua vật phẩm, giới hạn Daily/Weekly/Lifetime và khung giờ mở Shop (`BR-23`).
  - `FN24_PurchaseOrderServiceTests.cs` — Tạo snapshot đơn nạp, xác nhận idempotent 1 lần duy nhất, chặn hủy đơn đã xác nhận (`BR-24, BR-25`).
  - `FN25_RankingServiceTests.cs` — 7 bậc Rank (0–600+), công thức Elo `K=32` kẹp biên `[15..35]` / `[12..28]`, bảng xếp hạng (`BR-16, BR-17`).
  - `FN26_RewardEvaluationServiceTests.cs` — Đánh giá điều kiện Quest (`bool`/`string`/số), cộng dồn tiến độ và gửi thông báo hoàn thành (`BR-26`).
  - `FN27_GameEventServiceTests.cs` — Múi giờ Việt Nam `UTC+7`, nhận thưởng Login 7 ngày, mốc cấp Ascension và thưởng X2 nạp đầu (`BR-30`).
  - `FN28_SupportTicketServiceTests.cs` — Tạo ticket mã `PKT-*`, chuyển trạng thái xử lý và đánh giá CSAT `1..5` sao (`UC-08`).
  - `FN29_BalanceAnalyticsServiceTests.cs` — Tính WinRate/PickRate, lọc cửa sổ sau bản cập nhật (`SinceLastUpdate`), tạo snapshot & so sánh phiên bản (`UC-07`).
  - `FN30_AdminSecurityServiceTests.cs` — Quản trị tài khoản nhân sự (`Admin`, `Moderator`, `Technical Support`): tạo tài khoản băm PBKDF2, gán vai trò, chặn tự hạ quyền/tự khóa/tự xóa/xóa Admin cuối cùng, ghi audit log & tách biệt phạm vi quyền (`UC-09, BR-01, BR-02, BR-27`).
  - `FN31_StoryProgressServiceTests.cs` — Tiến trình cốt truyện Chapter 0 (12 màn puzzle + 3 scene Dialogue) & Chapter 1 (5 trận), cấp 1,600 Starter Gems động đúng scene Dialogue đầu tiên, hoàn tất onboarding & chặn chọn màn/chương khóa (`UC-04`).
  - `FN32_GoogleAuthSessionAndMailboxTests.cs` — Đăng nhập Player bằng Google Auth (`POST /api/Auth/google`), Single Active Session (`TokenVersion` chống đá nhầm phiên khi logout trễ, chỉ kick Player giữ Staff), và hộp thư đền bù bảo trì (`MarkAsRead` không tự cộng Gem, `Claim` idempotent 1 lần).
  - `FN29b_BalanceMaintenanceWorkflowTests.cs` (`FN-33`) — Bản nháp cân bằng theo giai đoạn (`TEMPO_SPEED_SP` vs `HIGH_RISK_HP`), vòng đời bảo trì (`SCHEDULED → DRAINING → MAINTENANCE_ACTIVE → COMPLETED`), Mode B giữ thống kê meta, chặn login/matchmaking, nhắc 24h/15m và tự mở theo `ScheduledEndUtc` (`UC-07`).
- `Tests/GameInventoryApi.Tests/Integration/`
  - `AuthAndRbacApiTests.cs`, `EconomyAndPaymentApiTests.cs`, `LiveOpsAndSupportApiTests.cs` — Kiểm tra API từ chối input sai (`400`/`404`) và chặn thiếu quyền (`401`/`403`).
  - `StateTransitionApiTests.cs` — Kiểm tra 6 vòng đời chuyển trạng thái (`TR-05`..`TR-10`), bao gồm cả chuyển trạng thái bị cấm.
- `Tests/GameInventoryApi.Tests/System/`
  - `BackendWorkflowE2ETests.cs` — Các luồng Use Case chính/thay thế của `F-10..F-17` và 3 luồng E2E đầu-cuối (`WF-06`..`WF-08`).
  - `BackendNfrTests.cs` — Đo ma trận bảo mật (`NFR-02`), hiệu năng độ trễ p95 (`NFR-03`) và tính idempotency (`NFR-04`).
- `Tests/run_backend_tests.ps1` — Chạy toàn bộ bộ test xUnit chỉ bằng 1 lệnh, xuất file kết quả `Tests/TestResults/backend_results.trx` và code coverage.
- `Tests/run_live_swagger_tests.ps1` — Kiểm chứng **30 probe cơ bản** (công khai + OAuth + chặn `401` ẩn danh gồm Maintenance/Drafts/Story) hoặc **94 probe đầy đủ** (kiểm tra ma trận `200`/`403` toàn bộ phân hệ staff cho `admin`, `moderator`, `techsupport` khi truyền mật khẩu qua biến môi trường/tham số) + 20 lần đo độ trễ p95 trên server thật `https://srpg-backend.duckdns.org`, xuất `Tests/live_swagger_results.json`.

---

## 4. Hướng dẫn chạy kiểm thử (Từng bước)

### Yêu cầu môi trường
- Windows 10/11 với **.NET 9 SDK** (hoặc mới hơn; kiểm tra bằng `dotnet --version`).
- Không cần cài hay chạy MongoDB local khi chạy `run_backend_tests.ps1`.
- Có thể chạy **ngay cả khi `GameInventoryApi.exe` (Debug) đang mở**, vì script tự dùng `-c Release -p:UseAppHost=false` để tránh xung đột khóa file.

### Bước 1: Chạy toàn bộ bộ kiểm thử tự động Backend (`RUN-03`)
Mở PowerShell tại thư mục `Backend_Pactkeeper` và chạy:

```powershell
powershell -ExecutionPolicy Bypass -File ".\Tests\run_backend_tests.ps1"
```

**Kết quả mong đợi:**
- Màn hình hiển thị từng test case `[Passed]` và dòng tổng kết `Total | Passed | Failed: 0 | Skipped: 0`.
- File bằng chứng được tự động lưu tại:
  - `Tests/TestResults/backend_results.trx` (kết quả chi tiết từng test & thời gian chạy theo ms).
  - `Tests/TestResults/<guid>/coverage.cobertura.xml` (độ bao phủ code Cobertura XML).

### Bước 2: Chạy lọc riêng từng nhóm (khi cần demo hoặc debug nhanh)

```powershell
# Chỉ chạy 11 file Unit Test (Component - FN-19..FN-29)
powershell -ExecutionPolicy Bypass -File ".\Tests\run_backend_tests.ps1" -Filter "FullyQualifiedName~Unit."

# Chỉ chạy API Integration & State Transition Tests
powershell -ExecutionPolicy Bypass -File ".\Tests\run_backend_tests.ps1" -Filter "FullyQualifiedName~Integration."

# Chỉ chạy System E2E Workflows & NFR Tests
powershell -ExecutionPolicy Bypass -File ".\Tests\run_backend_tests.ps1" -Filter "FullyQualifiedName~SystemTests."

# Chỉ chạy 1 module cụ thể, ví dụ Gacha (FN-22)
powershell -ExecutionPolicy Bypass -File ".\Tests\run_backend_tests.ps1" -Filter "FullyQualifiedName~FN22_GachaServiceTests"
```

### Bước 3: Chạy kiểm chứng trực tiếp lên Live Swagger (`RUN-04`)

**Chế độ 1 — Ẩn danh (24 probes công khai + chặn 401):**
```powershell
powershell -ExecutionPolicy Bypass -File ".\Tests\run_live_swagger_tests.ps1"
```

**Chế độ 2 — Đầy đủ đa vai trò RBAC (78 probes: Admin / Moderator / Technical Support, không lưu mật khẩu trong mã nguồn):**
```powershell
# Truyền mật khẩu qua tham số dòng lệnh (hoặc đặt biến môi trường PK_ADMIN_PASS, PK_MOD_PASS, PK_TECH_PASS)
powershell -ExecutionPolicy Bypass -File ".\Tests\run_live_swagger_tests.ps1" `
  -AdminPassword "<ADMIN_PASS>" `
  -ModeratorPassword "<MOD_PASS>" `
  -TechPassword "<TECH_PASS>"
```

**Kết quả mong đợi:**
- Chế độ 1: `24/24 Passed` trên `https://srpg-backend.duckdns.org` (Swagger JSON 200, System config/version 200, TopUpPack/Active Banner 200, toàn bộ endpoint bảo vệ trả `401` khi gọi ẩn danh, login sai mật khẩu/Google token rác trả `401`).
- Chế độ 2 (`RUN-04` chính thức, `2026-12-26`): `92/94 Passed` trên toàn bộ ma trận **Admin**, **Moderator** và **Technical Support** (bao gồm Maintenance status/history, Balance active draft, Story admin summary, OAuth exchange-code/callback). 2 probe lỗi (`LS-45`, `LS-62` trên `GET /api/admin/security/me/permissions`) xác nhận lỗi **Minor `DEF-BE-04`** vẫn đang Open trên VPS.
- 20 probe liên tiếp đo `p50`, `p95`, `max` đối chiếu ngưỡng `NFR-03 (p95 ≤ 1000 ms)` (đo thực tế `p50 = 103.3 ms`, `p95 = 111.9 ms`, `max = 160.0 ms`).
- File bằng chứng JSON lưu tại `Tests/live_swagger_results.json` (đã thêm vào `.gitignore`).

---

## 5. Giải thích nhanh thuật ngữ kiểm thử (Hỗ trợ trả lời Hội đồng 1.1)

| Thuật ngữ trong Report 5 | Giải thích ngắn gọn, dễ hiểu | Ví dụ cụ thể trong `Backend_Pactkeeper` |
| :--- | :--- | :--- |
| **Normal (`N`)** | Giá trị đầu vào hợp lệ, phổ biến ở giữa miền cho phép. | Điểm Rank `150` → bậc `Master`; Quay Gacha 1x với `160` Gem; Đánh giá ticket ở trạng thái `WAITING_RATING`. |
| **Boundary (`B`)** | Giá trị nằm đúng **mép ngưỡng** (dưới biên 1 đơn vị, đúng biên, vượt biên 1 đơn vị) — nơi dễ sai `>` thành `>=`. | Điểm Rank `99` (`Beginner`) vs `100` (`Master`); `599` vs `600` (`Union`); Pity mốc `79 -> 80`; Vũ khí bản sao thứ `5` (giữ) vs thứ `6` (đổi Gem); Mật khẩu `7` ký tự (từ chối) vs `8` ký tự (chấp nhận); CSAT `1` và `5` sao. |
| **Abnormal (`A`)** | Giá trị bất hợp lệ / sai quy tắc / thiếu quyền mà hệ thống **phải từ chối an toàn**, không crash. | Điểm Rank `-50`; Số lượng mua Shop `0`; CSAT `0` hoặc `6` sao; Sai mật khẩu; Banner đã hết hạn; Người chơi gọi API của Admin (`403`). |
| **Equivalence Partitioning** | Chia miền đầu vào thành các nhóm có hành vi giống nhau, mỗi nhóm chọn 1 đại diện để tránh viết test thừa. | Nhóm role hợp lệ (`Admin`, `Moderator`, `Technical Support`) vs nhóm role không có quyền (`Player`, ẩn danh). |
| **Boundary Value Analysis** | Kỹ thuật chọn đúng các điểm biên của ngưỡng số/thời gian để kiểm tra. | Kiểm tra `159` Gem (thiếu 1 Gem) vs `160` Gem (đủ); `16:59:59 UTC` vs `17:00:00 UTC` (qua ngày mới `UTC+7`). |
| **State Transition** | Kiểm tra vòng đời trạng thái của thực thể: **chuyển hợp lệ phải thành công** và **chuyển bị cấm phải bị chặn**. | `PurchaseOrder`: `Pending → Confirmed` (hợp lệ), nhưng `Confirmed → Cancelled` (bị cấm, trả `400`). `SupportTicket`: đang `OPEN` thì cấm đánh giá CSAT. |
| **Use Case Testing** | Kiểm tra theo kịch bản người dùng thực tế gồm luồng chính (Main Path) và luồng thay thế (Alternative Flow). | Luồng chính `WF-07`: Tạo đơn nạp → Xác nhận nhận X2 → Quay Gacha → Mua Shop → Kiểm tra số dư Gem. |
| **Idempotency** | Gọi lặp lại cùng 1 thao tác nhiều lần (do lag mạng hoặc PayOS gửi lại webhook) chỉ có tác dụng **đúng 1 lần**. | Gọi `POST /api/Payment/sync/{orderCode}?status=PAID` 3 lần liên tiếp chỉ cộng 500 Gem đúng 1 lần (`TC-208`). |
| **p95 Latency** | 95% số request phản hồi nhanh hơn hoặc bằng mốc thời gian này (tốt hơn trung bình vì không bị 1 lần lag nhẹ làm lệch). | 20 lần gọi `/api/System/version` trên server thật đều đạt `p95 ~ 100 ms` (vượt xa ngưỡng `≤ 1000 ms`). |
