# Payment Ledger P3.1 — Payment Adjustment

Ngày: 01/12/2026. **PASS — SOURCE + LOCALDB SQL/HTTP. DỪNG TRƯỚC P3.2 VNPAY SANDBOX.**

## Chức năng hoàn thành

- Tái sử dụng receipt/audit, endpoint và form Phase 1/1.5; không tạo nghiệp vụ thu/hoàn tiền hoặc thay đổi giao dịch VNPAY.
- Thêm `PaymentAdjustmentPolicy` dùng chung cho GET hint và POST đã khóa. Chỉ receipt Confirmed, provider None, phương thức Cash/BankTransfer; đủ quyền/branch, Order Paid đã xác minh và chưa đóng tài chính mới được điều chỉnh. Booking Finished vẫn được phép theo quy tắc trước nếu Order chưa đóng; Cancelled/Unknown hoặc Order void/TimeOut bị chặn.
- Mốc 60 phút là **ConfirmedAtUtc gốc do server ghi** của receipt, inclusive ở đúng 60 phút. Không đổi timestamp gốc hoặc gia hạn khi chỉnh/replay. POST lấy một giá trị `now` duy nhất cho quyết định và audit, tránh kiểm tra trong hạn nhưng ghi audit bằng lần đọc đồng hồ sau đã quá hạn.
- Kiểm tra thêm ở cấp Order: MoMo Pending/PaymentReceived/NeedsReview; VNPAY Created/Pending/NeedsReview hoặc ReviewReason đều chặn. Có kiểm tra cả provider row bất nhất đang chờ dù summary manual có thể trông Paid. Không cho relabel VNPAY/MoMo thành manual.
- Audit append-only lưu trước/sau, tiền từ receipt, actor từ quyền phía server, UTC, lý do/evidence, revision và thời điểm xác nhận gốc. Không sửa receipt, amount, Paid, promotion, points hoặc tổng doanh thu. Breakdown phương thức được phân loại theo audit như thiết kế hiện có.
- Transaction Serializable, khóa Booking → Order, unique request/revision và kiểm tra expectedRevision giữ nguyên. Request lặp đúng payload trả cùng audit; payload khác hoặc revision cũ bị từ chối. Không settlement/Use/Earn lại khi adjust.
- UI sử dụng lại bảng receipt, phương thức hiện tại, hạn gốc, form xác nhận/lý do/evidence và lịch sử. Controller lấy eligibility từ policy service; không còn lặp logic hạn/guard trong controller. Thông báo riêng cho thiếu quyền, quá 60 phút, provider hold, payment/order locked và Paid chưa xác minh.

## File thay đổi

| File | Nội dung |
| --- | --- |
| `Services/PaymentAdjustmentPolicy.cs` | Mới: policy và quyết định hiển thị chung |
| `Services/PaymentLedgerSummary.cs` | Thêm AdjustmentOptions chỉ đọc theo receipt |
| `Services/OrderPaymentService.cs` | POST dùng policy/single clock; kiểm provider hold; GET tạo hint đã xác minh quyền, trạng thái và chi nhánh |
| `Areas/Admin/Controllers/PaymentLedgerController.cs` | Tái sử dụng quyết định từ service thay cho guard UI trùng lặp |
| `Tests/PaymentAdjustmentPhase31/PaymentAdjustmentPhase31.csproj` | Runner mới, dùng fixture hỗ trợ hiện có |
| `Tests/PaymentAdjustmentPhase31/Program.cs` | Fixture P3.1 mới + test SQL manual adjustment |
| `Tests/PaymentAdjustmentPhase31/ProviderChecks.cs` | Kiểm tra provider holds và race với IPN |
| `Tests/PaymentAdjustmentPhase31/HttpChecks.cs` | HTTP/Razor/AntiForgery/authorization trên fixture P3.1 |
| Báo cáo này, log/manifest P31 | Bằng chứng |

Không sửa View/CSS/JS vì giao diện Phase 1.5 đã có các thành phần cần thiết; chỉ thay nguồn quyết định/nhãn server. Không sửa mapping/entity/constraint, migration, proposal SQL hoặc cấu hình dùng chung. Workspace có thay đổi từ nhiệm vụ trước; không quy toàn bộ git diff cho P3.1.

## Fixture và schema

**Không có schema ứng dụng mới.** Dựng schema cần thiết từ EF model hiện tại trên database mới độc lập:

```text
(localdb)\MSSQLLocalDB
KD_PaymentAdjustment_P31_Test_4a15bbf4ccb64a788cc038682d845f86
```

Đã xác nhận instance `LOCALDB#6CBC9AEC`, master đúng và tên database chưa tồn tại trước CREATE. Runner hard-code LocalDB, validate tiền tố/GUID; không đọc appsettings/credential/connection string Production. Dữ liệu/credentials, account, Booking/Order, promotion và callback đều synthetic; không theo redirect URL provider.

Không mở hoặc thay đổi fixture Phase 1.5/Phase 2. Không Migrate/EnsureCreated/Seeder. Không xóa database, dữ liệu thử hoặc reset audit. Fixture và các log lỗi được giữ.

## Kết quả kiểm thử thực tế

**43 assertion SQL PASS + 15 assertion HTTP/Razor PASS = 58 assertion tập trung.**

| Nhóm | Kết quả |
| --- | --- |
| Cash ↔ BankTransfer | PASS; audit đúng actor/amount/before-after/revision; financial snapshot gốc và tổng doanh thu không đổi |
| Hạn | PASS đúng 60 phút, quá một tick bị chặn, replay không reset hạn; GET/POST thông báo nhất quán |
| Validation/quyền | PASS reason/evidence trắng, thiếu adjust permission, Customer và sai branch bị chặn; POST không tin amount/actor/time client |
| Trạng thái | PASS Finished hợp lệ; Cancelled/TimeOut/Void, partial chưa Paid, disputed/refunded/reconciled/closed bị chặn |
| Provider | PASS receipt VNPAY Pending/Success không chỉnh; MoMo Pending/NeedsReview và id receipt không thuộc ledger bị chặn; VNPAY unresolved ở cấp Order khóa manual correction |
| Concurrency/idempotency | PASS hai revision writer chỉ một audit; hai request cùng key trả cùng audit ID; payload đổi bị từ chối |
| IPN race | PASS genuine synthetic IPN muộn sau failure rồi Cash-paid chạy đồng thời correction: hoặc correction hoàn tất trước, hoặc bị chặn; at most one audit, provider giữ review, receipt gốc/Paid header và đúng một Earn được bảo toàn |
| Audit | PASS UPDATE qua EF async và DELETE qua sync SaveChanges bị chặn; không tuyên bố có trigger SQL-level immutability |
| UI/HTTP | PASS form current adjustment, không input amount/actor, AntiForgery, GET không mutate, reason validation, quyền/branch server có token hợp lệ; thiếu quyền/hết hạn ẩn form và có thông báo rõ; stale POST expiry trả 409 |
| Release build | **PASS, 0 warning / 0 error**, 7,52 giây; output riêng `bin/PaymentAdjustmentP31Release/` |
| Diff | `git diff --check` phạm vi thay đổi: PASS |

Lệnh đã chạy:

```text
dotnet run --project Tests/PaymentAdjustmentPhase31/PaymentAdjustmentPhase31.csproj -c Release --no-restore -p:OutputPath=bin/PaymentAdjustmentP31/ -- --resume-owned-fixture
dotnet run --project Tests/PaymentAdjustmentPhase31/PaymentAdjustmentPhase31.csproj -c Release --no-restore -p:OutputPath=bin/PaymentAdjustmentP31/ -- --http-only
dotnet build KD_Restaurant.sln -c Release --no-restore -p:OutputPath=bin/PaymentAdjustmentP31Release/ --nologo -v minimal
```

Runner lượt đầu không argument đã tạo đúng DB mới sau preflight. `--resume-owned-fixture` chỉ tiếp tục database P3.1 do chính lượt này tạo và kiểm marker tài khoản giả; không xóa/ghi đè schema đã có. HTTP-only chỉ chạy 15 ca bổ sung, không chạy lại nhóm SQL đã PASS. Không chạy full regression hoặc bộ 96 ledger checks.

Bằng chứng:

- `docs/PaymentAdjustmentP31Checks.log`: 43 SQL assertions PASS.
- `docs/PaymentAdjustmentP31Http.log`: 15 HTTP/Razor assertions PASS.
- `docs/PaymentAdjustmentP31Build.log`: build solution Release.
- `docs/runtime/PaymentAdjustmentP31Fixture.json`, `PaymentAdjustmentP31FixtureHttp.json`: target và kết quả.
- `docs/PaymentAdjustmentP31Checks_fixture_failure.log`: lưu lỗi setup trước khi khắc phục.

## Lỗi đã sửa và phần chưa kiểm chứng

- Runner ban đầu lỗi tên biến local trùng khi compile, sửa trong test runner; chưa chạy DB ở lần compile fail.
- Fixture ban đầu thiếu reverse dependency `tblOrder_detail` → MenuItem, khiến cost-snapshot hook truy vấn tblMenuItem chưa có. Bổ sung đúng dependency closure trên **cùng fixture P3.1 mới**, chỉ CREATE các bảng còn thiếu; không xóa DB, không nới guard hoặc bỏ assertion. Lượt chạy sau toàn bộ 43 ca SQL PASS.
- Không còn lỗi chưa xử lý trong các ca đã chạy. HTTP/Razor không phải nghiệm thu trực quan bằng browser desktop/mobile; layout/CSS responsive hiện có được giữ, không đánh dấu browser visual PASS.

## Xác nhận an toàn / điểm dừng

Không truy cập hoặc thay đổi `KHACDUC204\SQLEXPRESS / KD_Restaurant`; không truy cập fixture Phase 1.5/Phase 2 đã nghiệm thu. Không bật feature Production, đổi config/SMTP/Worker, gọi Sandbox/VNPAY/MoMo/ngân hàng hoặc gửi email thật; không publish/deploy/restart process đang phục vụ. Không tạo refund hoặc sửa provider receipt bằng chức năng adjustment.

**P3.1 COMPLETE trong phạm vi source + SQL/HTTP fixture mới. Dừng, chờ phê duyệt riêng P3.2 VNPAY Sandbox.**
