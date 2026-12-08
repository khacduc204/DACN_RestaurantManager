# Quản trị VNPAY / Refund — source review

## Sửa runtime Dashboard / Razor (01/12/2026)

- Sửa `_Layout.cshtml` dùng `@inject IOptions<PaymentLedgerOptions>`; không gọi extension GetRequiredService thiếu namespace.
- `BranchRows` GroupBy tập Paid đã lọc một lần và LEFT JOIN Booking aggregate, thay chín subquery tương quan lặp toàn bộ điều kiện thanh toán. Không đổi Paid/ledger/MoMo/VNPAY/refund predicates, công thức giá vốn hoặc scope; không tăng CommandTimeout, DDL/DML hoặc đổi cấu hình Sandbox.
- Không thấy blocking trong các lần SELECT kiểm tra. Live SQL: báo cáo ngày 17.40s cold / cả năm 4.86s; tổng tiền/số đơn/discount/cost từng chi nhánh đối chiếu Paid projection chính xác. Controller Dashboard/VNPAY trả ViewModel hợp lệ và chặn branch trái phép. Hai GET qua HTTP/Razor RuntimeCompilation hiện có với SELECT-only DB PASS, không cấp cookie hoặc đăng nhập thay người dùng. Chỉ các mode `--admin-runtime-readonly`, `--admin-controller-readonly` của StatisticsChecks; không chạy full suite.
- Release build PASS 0 warning/error (16.50s); fixed output sao chép sang `bin/VnpayMainDemo`. Không sửa source tài chính khác. Logs `VnpayAdminRuntimeFix{Build,Checks,ControllerChecks}.log`.
- Process demo ban đầu PID31980 đã tự kết thúc/được dừng từ bên ngoài trước bước restart của Codex; Codex không kill process. Khi hậu kiểm cuối cổng7069/5124 chưa lắng nghe. Các key Sandbox không có trong User/Process environment của tác vụ; không thể kế thừa secret của process đã mất và không ghi đè config để giả vờ đã khởi chạy. Chờ chủ dự án nhập lại ẩn bằng `Start-KDRestaurantPaymentDemo.ps1 -ConfigureSandbox -QueryDrServerIp '<IP_MAY_CHU_DA_XAC_NHAN>'`; chưa tuyên bố browser/session chính đã được nghiệm thu sau restart. Shared config/secret không sửa, không gọi API provider.

## Website chính + schema sáu bảng — trạng thái mới nhất (01/12/2026)

- **Database COMMITTED** trên `KHACDUC204\SQLEXPRESS / KD_Restaurant`: đủ 6 bảng đã duyệt, 6 PK + composite alternate key receipt, 11 FK NO ACTION, 14 CHECK, 23 secondary indexes. DDL chỉ tạo các bảng còn thiếu (preflight xác nhận cả sáu đều chưa có); không ALTER bảng cũ, backfill, Seeder/migration hoặc sửa history. Startup website kiểm tra model/schema Ledger/VNPAY/Refund PASS trước khi phục vụ. Kết quả cột/count/history cũ không đổi: `docs/VnpayMainSchemaDeployment.json`.
- Backup riêng COPY_ONLY/CHECKSUM và RESTORE VERIFYONLY WITH CHECKSUM **PASS**: `C:\Program Files\Microsoft SQL Server\MSSQL16.SQLEXPRESS\MSSQL\Backup\KD_Restaurant_Pre_LedgerVnpay_20261201_212226_756_55db5a8b.bak`, file 18.833.920 bytes. Evidence `docs/VnpayMainDatabaseBackup.json`. Không ghi đè/xóa backup.
- SQL target database chính: `docs/sql/KD_Restaurant_LedgerVnpay_Deployment.sql`, SHA256 `4BAB10AA28A4DC5E8A8F30D2729088EC172C38CD81C389D633406DED737050B4`. Table/index DDL lấy từ model-reviewed source hiện có, khóa đúng server/database, transaction TRY/CATCH rollback, không chạy nguyên script LocalDB.
- **Website chính đang chạy** bằng `bin/VnpayMainDemo/KD_Restaurant.dll`, PID 16864: `https://localhost:7069` và `http://localhost:5124` chuyển HTTPS. `/Account/Login` HTTP200 (lần warm-up Razor đầu timeout, lượt sau 200); `/Admin/Bookings`, `/Admin/VnpayTransactions`, `/Admin/PaymentLedger?orderId=1` HTTP302 tới đăng nhập. Chưa đăng nhập thay người dùng, chưa nghiệm thu các trang có session thật. Kiểm tra HTTP chỉ đọc, không tạo Order/payment. Chứng chỉ phát triển localhost chưa trusted; curl smoke chấp nhận riêng dev cert cho localhost, không thay TLS của ứng dụng/provider. Chủ dự án chạy `dotnet dev-certs https --trust` tại máy nếu browser cảnh báo.
- Process demo: PaymentLedger=true, OutboxWorker=false, Seeder=false, MARS=false; không sửa shared appsettings/SMTP/quyền. **VNPAY outbound hiện false** vì credential chưa được nhập. Admin VNPAY đọc được sau đăng nhập có quyền ngay cả khi chưa bật outbound, thao tác tài chính vẫn bị service từ chối khi chưa cấu hình.
- Source bổ sung trên website chính: StartCounterAsync và xác minh lại staff permission/branch khi nhận evidence; nhân viên có quyền settle tạo VNPAY/QR cho đúng số Remaining sau Cash/BankTransfer, không nhập lại tổng. Receipt `COUNTER_VNPAY:<actor>` và cột tên lịch sử CustomerUserId ghi nhận initiator employee, online vẫn dùng Customer. Giữ snapshot đầy đủ, khóa Booking→Order, giữ tiền Pending, summary cộng từng receipt và chỉ settlement đủ tiền; QR tạo bằng QRCoder 1.6.0 tại server (không gửi signed URL sang dịch vụ QR ngoài). GET QR/Return không thu tiền. QueryDR/IPN dùng chung engine, Paid cũ không Ledger không bị chuyển về chưa thanh toán. Refund receipt VNPAY trong Order thu kết hợp kiểm tra tổng ledger đầy đủ và giới hạn theo chính receipt VNPAY; Cash/BankTransfer không bị hoàn; quy tắc chặn điểm/promotion nguyên trạng giữ nguyên.
- Sandbox localhost Return chỉ cho phép khi bật `AllowLocalhostSandboxReturn=true`, HTTPS host localhost/path `/Vnpay/Return`; mặc định false, Production vẫn bị protocol từ chối. IPN trống không chặn QueryDR/Refund/PAY Sandbox; URL IPN có sẵn phải hợp lệ và không tự thay. Return localhost chưa được VNPAY merchant chấp nhận qua mạng thực tế; điện thoại quét QR không quay lại máy chủ qua localhost được, nhân viên phải dùng QueryDR nếu không có public Return. Không coi QueryDR thay thế IPN Production.
- **Build Release PASS 0 warning/error**, `docs/VnpayMainBuild.log`; **65 offline protocol/model/HTTP/preview checks PASS** sau đổi source, `docs/VnpayMainCounterChecks.log`. Bảy ca bổ sung bao phủ phần còn thiếu sau Cash, chặn split online/thiếu quyền/Paid, explicit localhost callback và QR local. Không chạy suite SQL cũ/full regression, không tạo host/project/fixture/test suite mới. Runner existing cần restore package transitive QRCoder trước compile (lượt no-restore đầu thiếu reference); không sửa nghiệp vụ để qua test. Cash+VNPAY/counter QR chưa được xác minh settlement bằng giao dịch Sandbox thật hoặc SQL mới; không coi 65 ca offline là bằng chứng merchant/tiền đã thu.
- IP public outbound quan sát qua HTTPS api.ipify.org lúc chuẩn bị: **42.118.79.209**; theo tài liệu VNPAY QueryDR/Refund vnp_IpAddr là địa chỉ IP máy chủ gọi API. Đây là quan sát egress dưới NAT/VPN, có thể đổi; chưa xác minh provider chấp nhận merchant/network này. Không cấu hình giá trị đoán.

### Nhập cấu hình an toàn và demo — chủ dự án thực hiện

Đăng nhập website hiện tại, tạo Order mới riêng cho Sandbox rồi xác nhận IdOrder trước khi Codex gọi giao dịch. Chưa gửi payment/QueryDR/Refund thật trong lượt này, không giả lập thành công trên database chính. Không có Order demo được chọn nên không kiểm thử ghi dữ liệu nghiệp vụ thật.

Để bật Sandbox trong chính website, chạy tại repo root (script hỏi TmnCode và HashSecret ẩn, không ghi secret vào source/appsettings/log):

```powershell
dotnet dev-certs https --trust
.\docs\deployment\Start-KDRestaurantPaymentDemo.ps1 -ConfigureSandbox -QueryDrServerIp '42.118.79.209' -RestartOwnDemo
```

`-RestartOwnDemo` là thao tác người dùng xác nhận rõ: launcher chỉ dừng PID đang chiếm đúng port nếu command line chính xác là DLL build demo này; từ chối process/build khác. Chỉ restart sau nhập cấu hình thành công, không restart ứng dụng khác. Credential chỉ có trong Process env của terminal/child và được khôi phục khi dừng; không bật shared config. Nếu IP egress thay đổi phải đo lại trước. Script không build/deploy/Seeder hoặc gọi API lúc start. Phím Ctrl+C dừng riêng phiên demo này.

Luồng demo: `/Admin/Bookings` → Order → Payment Ledger → thu Cash một phần → nút tạo QR VNPAY số còn lại → khách quét Sandbox → nhân viên QueryDR. Online Customer vẫn qua `/Vnpay?orderId=...`; Admin quản trị tại `/Admin/VnpayTransactions`; Adjustment chỉ Cash↔BankTransfer trong hạn và đúng permission. Refund chỉ Admin có grant/branch hoặc Super Admin theo quy tắc cũ, Order không có điểm; cần xác nhận riêng Order/loại/số tiền trước khi Codex gửi. Pending/Unknown không retry. Chưa thực hiện đăng nhập/browser/Sandbox financial acceptance.

**Kết luận mới nhất: sáu bảng đã triển khai; source tích hợp/build/offline PASS; website chính chạy; chờ nhập merchant/secret an toàn và Order demo. SANDBOX THỰC TẾ CHƯA PASS.** Các trạng thái BLOCKED/LocalDB bên dưới là lịch sử trước lần phê duyệt sáu bảng, không phải trạng thái deployment hiện tại.

## Preflight chuyển sang website chính — BLOCKED (01/12/2026)

Yêu cầu mới cho phép đọc database chính và chỉ tạo hai bảng refund sau backup. SELECT chỉ đọc xác minh chính xác `KHACDUC204\SQLEXPRESS / KD_Restaurant`, ONLINE. Database này **không có** `tblOrderPayment`, `tblOrderPaymentAdjustment`, `tblVnpayPayment`, `tblVnpayIpnEvent`; hai bảng refund cũng chưa tồn tại. Kết quả kiểm tra theo sys.tables/sys.schemas, không suy từ source hoặc trạng thái LocalDB.

Do thiếu receipt/provider và composite key prerequisite, không thể triển khai hai FK refund theo thiết kế đã duyệt. Phạm vi tạo đúng hai bảng không cho phép tạo các bảng nền còn thiếu; không bỏ FK hoặc dùng bảng MoMo thay thế. **Dừng thao tác database theo điều kiện schema không tương thích**: chưa backup (không chuẩn bị chạy DDL khi prerequisite đã fail), chưa DDL/DML/migration/Seeder, không sửa lịch sử. Script LocalDB hiện có không được chạy trên database chính.

Kiểm tra presence, không đọc/in secret: appsettings chính/Development/Production/BranchAccess không có cấu hình merchant/HashSecret/QueryDrServerIp; Process/User environment tương ứng cũng chưa có. PaymentLedger/Vnpay chưa bật trong các file này. Development OutboxWorkerEnabled=true nên không tự khởi chạy main app để tránh vô tình dispatch email khi preflight đã bị chặn. Không thay Return/IPN URL, không gọi QueryDR/Refund/payment, không khởi chạy/restart/stop process.

Lượt này chỉ đọc source phạm vi startup và metadata/config presence; **không sửa source nghiệp vụ, không tạo host/project/fixture/account/runner/test mới, không chạy lại build/suite đã PASS**. Chỉ cập nhật báo cáo hiện hữu. Cash+VNPAY/QR tại quầy trong yêu cầu mới chưa được triển khai hoặc nghiệm thu; không đánh đồng với luồng online toàn Order đã có.

Cần bước riêng mở rộng và duyệt schema nền Payment Ledger/VNPAY (bốn bảng và prerequisite thực tế), có script target database chính được rà soát trước, rồi backup/VERIFYONLY trước bất kỳ DDL nào. Sau đó mới nhập credential ẩn/IP đã xác nhận và chỉ dùng Order được chủ dự án xác nhận demo. Refund thật trong Sandbox vẫn cần xác nhận cụ thể Order/loại/số tiền. Route UI đã có trong source: `/Admin/VnpayTransactions`; **chưa có phiên website mới được khởi chạy hoặc Sandbox thực tế PASS**.

Các kết quả LocalDB dưới đây chỉ áp dụng fixture P3.2, không áp dụng database chính.

Ngày 01/12/2026. **SCHEMA LOCALDB DEPLOYED; 4 SQL LOCK/CONCURRENCY CHECKS PASS. ADMIN END-TO-END / SANDBOX BLOCKED.**

## Cập nhật triển khai LocalDB và bốn ca concurrency

Phần này là trạng thái mới nhất; các đoạn chờ duyệt/chưa thực thi bên dưới ghi lại bàn giao source trước lượt được phê duyệt. Không coi toàn bộ refund/Sandbox đã nghiệm thu.

### PASS — DDL đúng proposal

- Đã đọc toàn bộ file SQL, SHA-256 khớp chính xác `95C43D15D53623280DBD6DABDEB71D784B38188693C2945F772E9EE521AF0FC3`; nội dung file và hash không bị thay đổi.
- Preflight: `(localdb)\MSSQLLocalDB`, InstanceName `LOCALDB#A2DDF9A5`, đúng `KD_VnpaySandbox_P32_Test_45d6f72f971446c6a2f52f34e9d59308`, ONLINE, @@TRANCOUNT=0, chưa có cả hai bảng, marker Customer và hai Order gốc tồn tại. Không truy cập database khác hoặc Production.
- Thực thi nguyên văn file trên một SqlConnection riêng, một command, không batch GO/outer transaction, không migration/Seeder. Script **COMMIT thành công**. Hậu kiểm VnpayRefundStore đối chiếu model: 2 bảng, 2 PK, 4 FK NO ACTION, 4 CHECK, 8 secondary indexes, RowVersion/type/nullability/filter/unique. Hai bảng rỗng ngay sau DDL.
- Bảng cũ không bị ALTER; danh sách bảng chỉ thêm đúng hai bảng refund; fingerprint metadata/count và migration history trước/sau DDL không đổi. Hậu kiểm dữ liệu chi tiết ở các ca concurrency bên dưới cũng không ghi vào các bản ghi cũ.
- Lỗi đầu tiên ở SELECT preflight của runner: trùng alias `name` trong JSON metadata. Dừng trước khi gửi DDL, đã sửa alias trong runner theo chỉ đạo sửa lỗi trực tiếp; không sửa SQL proposal, không replay DDL đã COMMIT. Lượt triển khai tiếp theo thành công. Không có rollback DDL vì DDL không thất bại.
- Bằng chứng: `docs/VnpayRefundSqlDeployment.log`. Runner mới: `Tests/VnpayRefundChecks/SqlRefundAcceptance.cs`; Program thêm các mode rõ ràng. Chỉ biên dịch runner mới/sửa lỗi, không chạy lại suite refund/mock/regression đã PASS.

### PASS — bốn ca SQL concurrency trong phạm vi đã cho phép

Chủ dự án cho phép tạo dữ liệu nghiệp vụ giả riêng, không tạo tài khoản/quyền. Mã nhận diện `RFSQL_1ab41e8be237` lưu ở Booking.Note, OrderInfo và Refund.Reason; manifest `docs/VnpayRefundSqlConcurrencyData.json` chứa Order/Booking/receipt/provider/reference. Không xóa/reset dữ liệu sau test.

| Ca | Order / Booking mới | Kết quả |
|---|---|---|
| Refund–Refund | 28 / 28 | Hai connection/transaction SQL thật; session B có LCK_M_* do A giữ khóa Booking→Order. Sau A commit giữ 6.000đ, B đọc lại tổng dưới khóa và từ chối giữ thêm 6.000đ vượt receipt 9.000đ. |
| Refund–IPN | 29 / 29 | IPN handler hiện có nhận callback synthetic HMAC hợp lệ, thực sự chờ khóa SQL của refund; sau commit không thu lại hoặc đổi receipt thành công. |
| Refund–QueryDR | 30 / 30 | QueryDR client xác minh response từ fake HttpMessageHandler; gọi test-only vào engine nhận evidence chung, engine thực sự chờ khóa SQL rồi giữ receipt đã thành công. Không ký giả IPN để thay QueryDR. |
| Refund–Adjustment | 31 / 31 | Connection thứ hai chờ khóa SQL; sau commit đọc refund hold rồi chạy PaymentAdjustmentPolicy thực tế. Receipt provider bị từ chối relabel, không có audit điều chỉnh. |

Mỗi ca dùng một Order/Booking/OrderDetail/receipt/provider mới, một refund Pending 6.000đ và một audit RESERVED 0đ. Hai ca IPN/QueryDR thêm evidence audit nguồn tương ứng. Captured synthetic 9.000đ / Held 6.000đ / Refunded **0đ** / Available 3.000đ. Không có HTTP financial provider thực, không tiền thật hoặc lời khẳng định provider đã thanh toán/hoàn.

DbContext mới sau commit đối chiếu: receipt Confirmed/9.000đ và Paid giữ nguyên, chỉ một reservation; không có points, usage promotion hoặc adjustment audit mới cho các Order này. Fingerprint toàn bộ hàng cũ trong Order, Booking, OrderDetail, receipt/provider/IPN/refund/audit, User/Role, card/point history và UserBranch/RolePermission không đổi. Không tạo hoặc thay tài khoản/quyền, không sửa dữ liệu cũ.

Giới hạn bằng chứng: **reservation được dựng bằng raw SQL transaction harness theo cùng thứ tự khóa**, không gọi public Admin RefundAsync vì không có account Admin fixture. QueryDR gọi private evidence engine qua reflection test-only sau checksum verification; Adjustment dùng SQL lock + policy, không phải request Admin Adjust. Không đổi source/authentication để vượt quyền. Vì vậy PASS cho locking/SQL interaction ở bốn tình huống này; **RefundAsync/controller concurrency end-to-end vẫn BLOCKED**. Không quy đổi kết quả thành nghiệm thu quyền/quy trình gửi Refund đầy đủ.

Theo chỉ đạo mới nhất chỉ chạy bốn ca còn thiếu: không chạy thêm suite RequestKey uniqueness, RowVersion stale-write hoặc fault-injected refund rollback. Các constraint/RowVersion đã được kiểm tra metadata, chưa đánh dấu hành vi SQL riêng của chúng PASS. Transaction rollback của connection B (over-limit/adjustment denied) có thực thi; chưa có fault-injection rollback toàn bộ refund/contra-entry service.

Bằng chứng: `docs/VnpayRefundSqlConcurrency.log`, runner `SqlRefundConcurrency.cs`. Build runner mới (không build lại app chính): PASS 0 warning/error, 11.22s. Không chạy lại các bộ 44/58/122 checks.

### BLOCKED — Local Admin Host và Sandbox thật

- SELECT chỉ đọc cho thấy marker `IdUser=90020 / p32-refund-admin / Admin` chưa tồn tại. Fixture chỉ có các employee Staff được tạo từ lượt trước. Không tự tạo Admin, đổi Role hoặc cấp grant/branch. Không chạy host.
- Process không có TmnCode, HashSecret, QueryDrServerIp hoặc token login fixture tại thời điểm preflight. Không tự đoán IP, không lấy credential từ chat vào process, không gọi QueryDR/Refund thật hoặc retry Pending/Unknown. Không thay Return/IPN URL, cấu hình app chính, Production, tunnel hay process đang phục vụ.
- Bước chủ dự án cần quyết định tiếp: phê duyệt riêng một tài khoản Admin **giả** trong fixture với branch/grant cần thiết (hoặc cung cấp tài khoản fixture hiện hữu hợp lệ); nhập credential ẩn và IP máy chủ đã xác nhận tại máy; sau đó nghiệm thu controller/RefundAsync SQL và host localhost. Các refund synthetic Pending của mã RFSQL là dữ liệu test, không gửi provider hoặc retry chúng.
- Chưa xác minh certificate localhost, merchant API acceptance hoặc refund-specific reconciliation Pending/Unknown. **Sandbox thực tế CHƯA PASS**. Dừng tại đây theo chỉ đạo, không mở rộng kiểm thử hoặc triển khai.

## Nghiệp vụ đã triển khai

- Admin: danh sách giao dịch theo branch server-side, tìm Order/TxnRef/TransactionNo, lọc state/ngày UTC+7 và phân trang 20 dòng; chi tiết receipt/provider, audit QueryDR/IPN và lịch sử refund. Form refund có loại 02/03, tiền đề nghị, lý do, checkbox xác nhận, request key và AntiForgery. Không sửa receipt, Paid, Booking, OrderDetail hoặc promotion.
- QueryDR Admin dùng VnpayPaymentService và settlement chung với IPN; kiểm tra quyền `booking.manage.reconcile`. Refund dùng quyền riêng `booking.manage.refund`, role ceiling chỉ Admin; role Admin thông thường vẫn phải có grant và UserBranch, không tự cấp quyền. Super Admin vẫn theo AccessControl hiện có.
- Hoàn toàn phần lấy toàn bộ tiền receipt từ server, chỉ cho receipt chưa hoàn trước đó; hoàn một phần nhận số tiền đề nghị rồi kiểm tra số dư dưới khóa Booking → Order/Serializable. Không áp dụng Cash/BankTransfer/MoMo. Khoản có điểm tích/đổi hoặc bất kỳ lịch sử điểm bị chặn theo lựa chọn chính thức; không thu hồi/hoàn điểm tự động. Promotion giữ lịch sử/quota nguyên trạng.
- Intent và audit giữ chỗ commit trước HTTP. Cùng request key/payload trả request đã lưu, không gửi lại; payload khác bị từ chối. Pending/Unknown giữ hạn mức; Failed giải phóng hạn mức; Succeeded mới ghi bút toán AmountDelta âm và giảm doanh thu. Không đặt `RefundedAtUtc` lên receipt gốc, không sửa số tiền/status receipt.
- Refund client dùng JSON POST Sandbox, HMAC-SHA512 theo chuỗi pipe riêng; xác minh merchant/ref/type/amount và OrderInfo gắn RequestId. Mã API 00 chưa đủ: cần status 00, transaction number và PayDate hợp lệ. 01/05/06 hoặc code94 giữ Pending; phản hồi không xác minh/timeout là Unknown; không tự retry.
- Báo cáo doanh thu nhận đơn = receipt xác minh + contra-entry refund thành công; Pending/Unknown không giảm doanh thu. Đây là doanh thu thuần quy về ngày thanh toán Order gốc, không phải báo cáo dòng tiền theo ngày hoàn; không tuyên bố hỗ trợ sổ kế toán theo ngày hoàn.
- QueryDR/Refund outbound không cần URL Return/IPN: tách OutboundConfiguration; PAY/Return/IPN vẫn dùng validation callback cũ. Không coi QueryDR thay thế hoàn toàn IPN trong Production. Không bật feature/config app chính.

## Schema proposal — chưa thực thi

`docs/sql/KD_Restaurant_VnpayRefund_LocalDb_Proposal.sql`, sinh từ EF model; target khóa đúng `(localdb)\MSSQLLocalDB / KD_VnpaySandbox_P32_Test_45d6f72f971446c6a2f52f34e9d59308`.

Đề xuất đúng hai bảng `dbo.tblVnpayRefund`, `dbo.tblVnpayRefundAudit`: 2 PK, 4 FK NO ACTION, 4 CHECK, 8 secondary indexes; RowVersion, RequestKey/RequestId unique và một contra-entry thành công mỗi refund. Tiền int VND theo OrderPayment hiện có, nhân 100 bằng long checked khi gọi API. Không cần decimal hoặc thay kiểu tiền cũ.

Script có XACT_ABORT, target checks, transaction TRY/CATCH rollback, kiểm tra prerequisite/đối tượng/collision, hậu kiểm rồi COMMIT; không GO giữa transaction, không ALTER bảng cũ/DML/history. Chưa có migration mới; SQL proposal là phương án xin duyệt, không phải schema đã triển khai. Snapshot/migration cũ giữ nguyên.

SHA-256 proposal cuối: `95C43D15D53623280DBD6DABDEB71D784B38188693C2945F772E9EE521AF0FC3`.

Metadata SELECT-only trên đúng fixture P3.2 xác nhận ONLINE và **0/2 bảng refund hiện có**. Không tạo lại/reset/xóa fixture. Cần duyệt schema trước khi chạy bất kỳ DDL nào; test SQL transaction/rollback/unique/RowVersion/concurrency refund đang BLOCKED. Chưa tạo synthetic Admin cho host mới.

## Files

- Models: `VnpayRefund.cs`, `KDContext.VnpayRefund.cs` mới; đăng ký ở `KDContext.cs`, bảo vệ trong `KDContext.PaymentLedgerProtection.cs`.
- Services mới: `VnpayRefundClient.cs`, `VnpayRefundService.cs`, `VnpayRefundStore.cs`.
- Tích hợp: `VnpayProtocol.cs`, `VnpayQueryDrClient.cs`, `VnpayPaymentService.cs`, `OrderPaymentService.cs`, `RestaurantStatisticsService.cs`, `IStatisticsPaymentSchema.cs`, `Options/VnpayOptions.cs`, `Program.cs`.
- Quyền/UI: `Security/PermissionCatalog.cs`, `Areas/Admin/Controllers/VnpayTransactionsController.cs`, `ViewModels/VnpayAdminViewModels.cs`, hai View Index/Details và liên kết trong Admin `_Layout.cshtml`.
- Host/launcher mới: `Tests/VnpayAdminLocalHost/`, `docs/deployment/Start-VnpayAdminLocal.ps1`. Chỉ compile; không chạy --serve.
- Test mới: `Tests/VnpayRefundChecks/` với mock HTTP/policy/model và loopback HTTP InMemory; không SQL writes/schema.

## Vận hành localhost — chưa chạy

Sau khi schema được duyệt/thực thi và tài khoản giả được chuẩn bị có quyền+branch, host riêng phục vụ `https://localhost:7193/fixture` và `/Admin/VnpayTransactions`. Dùng certificate phát triển hợp lệ; không vô hiệu TLS. Host chỉ accept peer loopback/Host localhost/port7193, không proxy hoặc tunnel, không Worker/SMTP/Seeder/MoMo network, không shared appsettings. Fixed DB P3.2; thiếu schema hoặc marker Admin thì dừng, không tự provision.

Marker Admin giả dự kiến: IdUser=90020, UserName=p32-refund-admin, Role Admin, active; phải được chủ dự án duyệt cấp quyền và branch trên fixture trước; không lấy tài khoản Production. Query/refund đều outbound; host không tạo payment mới hoặc cho đổi Return localhost. Khả năng VNPAY chấp nhận Return localhost chưa được thử, không tự nới callback guard hiện có.

Lệnh chuẩn bị sau phê duyệt (không chạy trong lượt này):

```powershell
dotnet build Tests/VnpayAdminLocalHost/VnpayAdminLocalHost.csproj -c Release -p:OutputPath=bin/VnpayRefundReview/
.\docs\deployment\Start-VnpayAdminLocal.ps1 -TmnCode '<SANDBOX_TMNCODE>' -QueryDrServerIp '<IP_MAY_CHU_DA_XAC_NHAN>' -AllowPreviouslyExposedSandboxSecret
```

Launcher nhập HashSecret/token fixture ẩn, Process env được khôi phục; không điền IP hoặc secret hộ người dùng. Không đưa secret vào Git/log/báo cáo. `Ctrl+C` chỉ trong terminal của host này; không tự kill/restart app/tunnel đang có.

## Build / kiểm thử đã chạy

- Release toàn solution: **PASS, 0 warning / 0 error (7.41s)**; `docs/VnpayRefundSolutionBuild.log`. Host localhost riêng cũng compile PASS 0/0; chưa khởi chạy, chưa xác minh certificate hoặc account runtime.
- **44 focused refund checks PASS**: mock HTTP JSON/HMAC02/03, binding merchant/ref/amount/type/request, pending/unknown/failure/timeout, policy điểm/receipt/khóa, hạn mức giữ chỗ, mapping/RowVersion/unique, SQL translation doanh thu, HTTP controller/CSRF/branch/Admin ceiling, Razor form, receipt/Paid không bị sửa, audit bất biến và doanh thu thuần. `docs/VnpayRefundChecks.log`. Dùng InMemory hoặc model-only, HTTP loopback và fake HttpMessageHandler, không API provider hoặc SQL writes.
- **58 hồi quy VNPAY protocol/model/preview PASS**: `docs/VnpayRefundVnpayRegression.log`; **122 hồi quy thống kê PASS**, mặc định offline, không các mode SQL Production: `docs/VnpayRefundStatisticsRegression.log`.
- Launcher PowerShell syntax PASS, không execute. `git diff --check` phần integration tracked đã kiểm tra PASS (cảnh báo LF/CRLF, không lỗi whitespace).
- Test SQL translation bổ sung ban đầu phát hiện abstraction schema refund chưa được sử dụng và có một lần SELECT tới đúng fixture P3.2 thiếu bảng (Invalid object name), không DDL/DML. Đã sửa IStatisticsPaymentSchema và kiểm thử lại PASS. Có một lần runner cũ cố mở địa chỉ giả never-open.invalid và thất bại trước query; không phải Production. Không lấy các lượt lỗi làm PASS. Build song song ban đầu xung đột cache StaticWebAssets; sau đó build/test tuần tự, rebuild sạch và PASS. Lỗi compile test trùng tên biến đã sửa trước khi test.
- Chưa chạy SQL refund reservation/idempotency/replay, rollback/RowVersion, race refund-refund/refund-IPN/refund-QueryDR/adjustment. Không quy đổi khóa/unique index trong model thành bằng chứng concurrency SQL PASS; cần duyệt schema rồi chạy test trên fixture cô lập. Các ca concurrency Phase2/P3.2 cũ không được tuyên bố là đã nghiệm thu refund.

## Hạn chế cần nghiệm thu tiếp

- Pending/Unknown không tự gửi Refund lại; chưa có API/query xác minh **refund cụ thể** để resolve chúng. QueryDR thanh toán gốc không được dùng làm bằng chứng refund thành công. Cần VNPAY xác nhận quy tắc đối soát theo RequestId/provider refund number trước khi triển khai tiếp.
- Các status/checksum/binding hiện theo [tài liệu QueryDR/Refund chính thức](https://sandbox.vnpayment.vn/apis/docs/truy-van-hoan-tien/querydr%26refund.html); nội dung đối chiếu qua index cùng domain khi trang timeout. Chưa xác minh merchant sandbox.vnpaytest.vn được endpoint sandbox.vnpayment.vn chấp nhận, quy tắc nhiều partial/hoàn phần còn lại hoặc tiền đã về ngân hàng qua mạng thật.
- Chưa kiểm thử SQL transaction/rollback/concurrency thực vì chưa có schema được duyệt. Không đánh PASS bằng EF InMemory. Chưa nghiệm thu browser trực quan/mobile hay Sandbox thực tế. Không gọi API tài chính thật, không mở tunnel/deploy/commit/push hoặc thay Production.
