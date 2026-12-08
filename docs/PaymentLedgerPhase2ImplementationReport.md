# Payment Ledger Phase 2 — VNPAY source implementation

Ngày báo cáo: 01/12/2026 (Asia/Bangkok). Công việc bắt đầu ngày 30/11/2026.

**SOURCE IMPLEMENTED / SQL SETTLEMENT VERIFICATION BLOCKED — NOT PRODUCTION READY.**

Không tuyên bố Phase 2 COMPLETE. Protocol, model, controller, UI và tích hợp ledger đã build/test offline; transaction thành công/rollback/concurrency chưa được kiểm chứng trên SQL Server vì schema provider chưa được duyệt triển khai trong fixture.

## Phạm vi và nguồn giao thức

Áp dụng PAY 2.1.0 theo [tài liệu PAY chính thức](https://sandbox.vnpayment.vn/apis/docs/thanh-toan-pay/pay.html), [phân biệt Return/IPN](https://sandbox.vnpayment.vn/apis/docs/faqs/) và [bảng mã](https://sandbox.vnpayment.vn/apis/docs/bang-ma-loi/). Bản HTML công khai tải để đối chiếu: `docs/runtime/VnpayOfficialPayReference.html`.

Sắp xếp ordinal các tham số `vnp_`, bỏ SecureHash/SecureHashType khỏi dữ liệu ký, form URL encoding UTF-8, HMAC-SHA512 và so sánh constant-time. Amount gửi dạng số nguyên VND ×100; ngày giao thức là UTC+7, dữ liệu nội bộ UTC. Không dùng điều kiện OR để xác nhận thành công: yêu cầu cả ResponseCode và TransactionStatus bằng 00. Dữ liệu IPN không luôn có CurrCode; nếu có phải VND, nếu không dùng currency VND đã snapshot của request và kiểm tra merchant/reference/amount. Không tự bịa trường currency bắt buộc trong callback khác contract.

Không có TmnCode/HashSecret Sandbox thật được cung cấp cho nhiệm vụ này; chỉ dùng credential synthetic trong test, không gọi cổng thanh toán. Adapter không có HttpClient, chỉ tạo URL và kiểm chữ ký.

## 2A — Entity, mapping, cấu hình

`VnpayPayment` liên kết 1-1 với `OrderPayment` bằng unique OrderPaymentId và FK ghép (OrderPaymentId, IdOrder) → (Id, IdOrder), NO ACTION. Actor là CustomerUserId đã xác minh. Lưu TxnRef, TmnCode, môi trường, OrderInfo, Amount/Currency, state, created/expire UTC, transaction number, response/status, IPN timestamp, confirmation timestamp, review reason và rowversion. Không lưu secret, chữ ký, raw query hoặc dữ liệu thẻ.

`VnpayIpnEvent` là audit append-only cho IPN đã xác minh: fingerprint SHA256 của payload canonical, amount minor, transaction number, result codes, received UTC, outcome. Unique (VnpayPaymentId, Fingerprint). Không ghi raw signature/secret.

Provider states: Created, Pending, Succeeded, Failed, Expired, NeedsReview. Ledger vẫn sử dụng enum Phase 1: Pending giữ nghĩa vụ; Confirmed sau xác minh/settlement; Failed chỉ khi kết quả thất bại đủ căn cứ; NeedsReview/ReceivedUnallocated giữ nghĩa vụ và không Paid. ExpireDate qua hạn cục bộ không tự giải phóng lượt hoặc chuyển Failed; cần kết quả cổng thanh toán đã ký. Các mã đảo/hoàn tiền/chưa hoàn tất hoặc chưa nhận diện được giữ review, không tự refund.

`VnpayOptions` mặc định Enabled=false, Environment=Sandbox, hai nhóm Sandbox/Production riêng, TimeoutMinutes=15. Không sửa appsettings hoặc biến môi trường. Adapter hiện chủ động từ chối Production, chỉ cho endpoint Sandbox chính thức; Return/IPN phải HTTPS cấu hình cố định, không lấy từ Host header/request. IPN URL được đăng ký với VNPAY, không thêm thành tham số thanh toán không có trong contract.

## 2B — Tạo thanh toán, Return, IPN

- `/Vnpay?orderId=...`: Customer active, role trong claim khớp DB, Order/Booking cùng customer và thuộc chính user; không hỗ trợ guest.
- POST `/Vnpay/Start`: AntiForgery, request key; không nhận amount hoặc trạng thái từ client. Serializable transaction và lock Booking → Order; xác minh snapshot/branch/status, không Paid/closed, không bất kỳ MoMo attempt/demo/point history cũ.
- Customer thanh toán toàn bộ P; không bắt đầu sau Cash/Bank partial, không tự split. Pending/review giữ H và chặn yêu cầu mới. Request key lặp đúng Order/actor Pending còn hạn tái sử dụng transaction reference; không tạo receipt thứ hai.
- Reserve/freeze promotion trước khi tạo receipt Pending; snapshot tiền vào OrderPayment, metadata provider cùng transaction. URL chỉ trả sau commit. Không seed/backfill lịch sử.
- `/Vnpay/Return`: chỉ verify chữ ký để hiển thị thông tin chưa kết luận Paid; không gọi handler IPN, không cập nhật Order/ledger/points.
- GET `/Vnpay/Ipn`: anonymous server-to-server có kiểm chữ ký; reject duplicate query key, hash malformed, merchant/reference/amount/code sai định dạng. Chữ ký sai trả 97, transaction không biết trả 01, sai amount trả 04 và giữ review nếu có transaction xác định được. JSON RspCode/Message theo contract PAY.
- IPN đúng TxnRef được xử lý dưới cùng lock Order/Booking. Duplicate fingerprint trả 02 không settlement lại; transaction number unique theo environment/merchant. Callback sau success không downgrade receipt; xung đột được thêm event và đánh ReviewReason, verified reader không coi chứng từ xung đột là Paid hợp lệ.
- Success sau failure/expire, order đóng/đã thanh toán, snapshot lệch, transaction number trùng, paydate sai hoặc evidence không đủ chuyển review, không mở lại Order, không tự refund hoặc giả kết quả đối soát.

## 2C — Settlement, reader và UI

Receipt tài chính gốc vẫn bất biến; chỉ Status/ConfirmedAtUtc được chuyển trong scope internal `VnpayTransitionPaymentId` khi method/provider đúng VNPAY. Writer manual/legacy không được mở scope từ request. Provider metadata chỉ được service thay đổi; audit không update/delete. Cash↔Bank adjustment vẫn không cho VNPAY.

Summary/financial evidence/read display xác minh metadata provider đi kèm, không nhận VNPAY receipt đơn lẻ hoặc fallback header. Pending/NeedsReview không thành thu nhập. Statistics tách ledger khỏi legacy, chứng minh provider state và tổng tiền theo Order, method VNPAY riêng; không nhân doanh thu/COGS theo callback.

IPN success ghi received evidence và savepoint trước settlement. Sau đó Confirmed chỉ khi aggregate đủ P, H=0. Gọi core `MarkOrderPaidAsync` hiện có trong scope ledger để promotion/Use/Earn giữ nguyên công thức và idempotency. Nếu domain guard thất bại, rollback về savepoint, clear tracking, giữ received metadata/event, ghi ReceivedUnallocated/NeedsReview; không giữ lại điểm/quota/header đã viết dở. Yêu cầu savepoints và từ chối MARS; không giả định savepoint tồn tại khi driver không hỗ trợ.

Điểm được kiểm tra trước request và recheck dưới card lock khi settlement; không tiêu điểm lúc tạo Pending. Nếu số dư đã được Order khác dùng trước IPN thì giữ tiền ở NeedsReview, không overdraw điểm. Chưa thêm cơ chế reservation điểm mới. Promotion giữ Reserved khi còn Pending/review, chỉ Redeemed khi settlement đủ.

UI khách hàng tận dụng layout hiện tại, link từ Order thuộc Booking khi cả hai flag bật, trang total/status/history, form xác nhận toàn bộ số tiền server, loading và khóa double submit. Không có input amount, không gọi ngân hàng. Return hướng dẫn xem Booking/Order và không trả tiền lại khi kết quả chưa rõ.

## File thêm/sửa

Tạo:

- `Options/VnpayOptions.cs`
- `Models/VnpayPayment.cs` (bao gồm VnpayIpnEvent)
- `Models/KDContext.Vnpay.cs`
- `Services/VnpayProtocol.cs` (IVnpayGateway + adapter)
- `Services/VnpayStore.cs`
- `Services/VnpayPaymentService.cs`
- `Controllers/VnpayController.cs`
- `Views/Vnpay/Index.cshtml`, `Views/Vnpay/Return.cshtml`
- `wwwroot/assets/js/vnpay-payment.js`
- `Tests/VnpayPhase2Checks/VnpayPhase2Checks.csproj`, `Program.cs`, `VnpayHttpChecks.cs`
- `docs/sql/KD_Restaurant_VnpayPhase2_LocalDb_Proposal.sql`
- Báo cáo này và log Phase2, bản tham chiếu công khai.

Sửa:

- `Models/KDContext.cs`, `Models/KDContext.PaymentLedger.cs`, `Models/KDContext.PaymentLedgerProtection.cs`
- `Services/PaymentLedgerSummary.cs`, `Services/OrderPaymentService.cs`, `Services/BookingFinancialEvidence.cs`, `Services/OrderMoneyDisplay.cs`
- `Services/RestaurantStatisticsService.cs`, `Services/IStatisticsPaymentSchema.cs` (offline translation contract cho test)
- `ViewModels/PaymentLedgerPageViewModel.cs`, `Views/Shared/_BookingOrders.cshtml`
- `Program.cs`: đăng ký DI/options, không bật flag/start ứng dụng.

Không sửa MoMo adapter/callback, schema cũ, migration/history/ModelSnapshot, config SMTP/Worker/Production. Workspace có thay đổi cũ từ nhiều nhiệm vụ; không quy toàn bộ git diff cho Phase2.

## 2D — Kết quả đã thực hiện

| Kiểm tra | Kết quả | Bằng chứng |
| --- | --- | --- |
| Build solution Release, output `bin/PaymentLedgerPhase2FinalBuild/` | PASS, 0 warning / 0 error, 8,79 giây | `docs/PaymentLedgerPhase2Build.log` |
| Protocol/model/InMemory preview + HTTP/Razor | **56 PASS** | `docs/PaymentLedgerPhase2Checks.log` |
| Regression Statistics default, InMemory + SQL translation offline | **122 PASS** | `docs/PaymentLedgerPhase2Statistics.log` |
| JS syntax `node --check` | PASS | Không thực hiện browser/provider redirect |
| Fixture preflight SELECT-only | ONLINE, ledger có, **hai bảng VNPAY chưa có** | `docs/PaymentLedgerPhase2FixturePreflight.log` |
| DDL proposal generation | Sinh từ EF model, không mở connection/không chạy | `docs/PaymentLedgerPhase2ProposalGeneration.log` |

56 checks gồm independent RFC4231 vector; independent FormUrlEncodedContent signer; encoding/sort/amount ×100/UTC+7; signature/tampering/duplicate values/merchant/numeric errors; both success codes; failure/expiry parsing; Production/disabled/endpoint guard; owner/account/Staff/anonymous; HTTP CSRF/GET mutation/forged Order; unknown IPN; Return không ghi; Pending/review aggregate; provider proof mismatch; unique keys/FK; SQL translation; manual và provider status không được ordinary writer sửa.

Test không dùng credential thật hoặc tạo provider HTTP request. Test host ephemeral chỉ loopback, InMemory; SQL translation dùng server `never-open.invalid` nhưng không mở kết nối. Không chạy lại 96 ledger checks, full regression hoặc Chrome suite.

**Chưa chạy / không được đánh PASS:** tạo request commit trên SQL; IPN success commit thực; callback duplicate/concurrent trên SQL; wrong amount/Order trên transaction đã tồn tại; late IPN khi Cash đã paid; failure/expiry persistence; savepoint rollback points/promotion; settlement/use/earn/quota/revenue một lần và deadlock/idempotency race. Unit aggregate/signature/HTTP không chứng minh các nội dung này.

## Schema đề xuất và blocker

Preflight chỉ đọc tới đúng `(localdb)\MSSQLLocalDB / KD_LedgerPhase1_Test_f6804b8b13ab47b996671509a19a7b26`, instance được trả về `LOCALDB#E3C6027B`, ONLINE; không có `tblVnpayPayment`/`tblVnpayIpnEvent`. Không CREATE/ALTER/INSERT/UPDATE/DELETE trong bước preflight.

Script **chưa thực thi**: `docs/sql/KD_Restaurant_VnpayPhase2_LocalDb_Proposal.sql`.

- Chỉ target LocalDB/tên fixture chính xác; từ chối instance NULL/sai, DB offline, transaction đã mở hoặc object đã có.
- Đề xuất tạo **2 bảng**, **2 PK**, **3 FK NO ACTION**, **4 CHECK**, **7 index** (4 unique secondary index).
- Một transaction TRY/CATCH/XACT_ABORT, không GO giữa transaction; xác minh hậu tạo và rollback khi lỗi.
- Không sửa OrderPayment/tài khoản/bảng nghiệp vụ cũ, không backfill, không migration history. Không có script Production và không đổi default/schema cũ.
- FK không ghi ON DELETE trong SQL sinh từ EF có nghĩa mặc định NO ACTION; model dùng DeleteBehavior.NoAction.
- SHA-256: `715B0DFE392B805A1465BC3CBDCA675E9375A9DF1B5E889D94985B90135C7C39`.

**Blocker bắt buộc:** cần phê duyệt riêng schema fixture này trước khi thực thi và bổ sung/chạy các test SQL còn thiếu. Không tự thay đổi fixture đang phục vụ nghiệm thu Phase 1.5, không khởi động lại host của người dùng. Không dùng InMemory giả transaction để tuyên bố callback concurrency/settlement đã an toàn.

Giới hạn nguồn hiện tại cần review tiếp qua SQL tests:

1. Snapshot promotion bị khóa khi Order có ledger history; lần retry mới có promotion sau failure bị chặn an toàn và yêu cầu nhà hàng kiểm tra, chưa có API requote/mở khóa mới.
2. Callback không biết TxnRef không thể gán NeedsReview vào Order suy đoán; trả 01 và không ghi vào Order khác. Cần đối soát merchant ngoài phạm vi nếu cổng có tiền thật nhưng không tìm thấy transaction.
3. Cùng transaction number đến đồng thời trên hai Order được unique constraint bảo vệ; lỗi DB trả 99 để cổng retry, cần SQL concurrency tests xác minh diễn tiến review sau retry.
4. Metadata inspector kiểm tra column/key/index/FK/trust; không thay thế đối chiếu đầy đủ SQL definition của CHECK trước deployment.
5. Không tự giải phóng Pending chỉ theo đồng hồ, không refund/reconcile tự động hoặc EventType3. Người dùng không thể thu thủ công đè khoản Pending/review.

## Cấu hình Sandbox cần cung cấp sau khi duyệt schema/test

Không gửi secret trong chat hoặc commit Git. Cấu hình riêng môi trường cô lập bằng secret store/process settings:

- `Vnpay:Enabled` và `PaymentLedger:Enabled` (chưa bật ở môi trường thật).
- `Vnpay:Environment=Sandbox`.
- `Vnpay:Sandbox:PaymentUrl=https://sandbox.vnpayment.vn/paymentv2/vpcpay.html`.
- TmnCode/HashSecret Sandbox được VNPAY cấp.
- ReturnUrl HTTPS công khai đến `/Vnpay/Return`, IPN URL HTTPS công khai đến `/Vnpay/Ipn`, đăng ký đúng merchant; không dùng URL tunnel do client tự cung cấp.
- TimeoutMinutes 5–30; connection string đúng fixture, MARS=false, quyền metadata đủ.

Production vẫn bị adapter từ chối, cần giai đoạn review riêng; chưa có Sandbox network/browser acceptance thật.

**Xác nhận:** không truy cập `KHACDUC204\SQLEXPRESS / KD_Restaurant`; không DDL/DML dữ liệu thật; không chạy migration/Seeder; không publish/deploy/restart host hiện có; không sửa cấu hình Production hoặc bật Ledger/VNPAY thật; không gửi email/gọi VNPAY/MoMo/ngân hàng. DDL file chỉ được sinh để review. Dừng ở trạng thái chờ phê duyệt schema fixture và kiểm thử SQL, chưa Production-ready.
