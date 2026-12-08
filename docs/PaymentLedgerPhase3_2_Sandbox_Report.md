# P3.2 — VNPAY Sandbox: Return + QueryDR, không dùng Merchant View TEST

Ngày 01/12/2026. **SOURCE / OFFLINE LOCALDB PASS — SANDBOX THỰC TẾ CHƯA ĐƯỢC NGHIỆM THU.**

## Phạm vi và kết quả

Source Phase 2 ban đầu chưa có QueryDR. Đã bổ sung truy vấn vào VnpayPaymentService hiện có; QueryDR và IPN đi qua cùng private settlement, transaction Serializable, khóa Booking → Order, kiểm tra snapshot, savepoint, points và promotion. Không tạo receipt hoặc cơ chế thanh toán thứ hai cho QueryDR. Luồng nhân viên thu tại quầy vẫn dùng Cash/BankTransfer; khách online vẫn thanh toán toàn bộ nghĩa vụ Order bằng VNPAY.

Căn cứ chính thức: [QueryDR VNPAY](https://sandbox.vnpayment.vn/apis/docs/truy-van-hoan-tien/querydr%26refund.html), [bảng mã lỗi](https://sandbox.vnpayment.vn/apis/docs/bang-ma-loi/). Trang gốc có lúc timeout; nội dung trang chi tiết được đối chiếu qua kết quả lập chỉ mục của cùng domain chính thức. API JSON POST cố định: `https://sandbox.vnpayment.vn/merchant_webapi/api/transaction`; không tự chuyển sang endpoint khác hoặc gọi refund.

- Request ký HMAC-SHA512 theo 9 trường nối dấu `|`, khác checksum PAY/Return. RequestId GUID mới; TransactionDate lấy CreatedAtUtc đã lưu +7 giờ, không lấy ngày/số tiền/actor từ client. IpAddr là IP máy chủ gọi API được cấu hình riêng.
- Response xác minh checksum theo 15 trường trong tài liệu hiện tại, bao gồm hai trường promotion tùy chọn; kiểm tra TmnCode, TxnRef, TransactionType=01, amount và trạng thái. Mã ResponseCode=00 chỉ nói API truy vấn thành công; chỉ TransactionStatus=00 cùng bằng chứng thời gian/transaction hợp lệ và toàn bộ guard nghiệp vụ mới được Paid.
- Không ký giả IPN để tái sử dụng service. Phản hồi lỗi API/not-found, sai checksum, timeout hoặc JSON không hợp lệ không làm Paid/Failed giả; giữ trạng thái đã lưu và báo chưa xác minh. Pending 01 giữ Pending. Kết quả lỗi giao dịch đã xác minh 02 qua luồng thất bại hiện có; success sai amount/date hoặc Order đã đóng đi NeedsReview.
- GET Return không settlement, không gọi QueryDR và không ghi DB. Sau Return hợp lệ, nếu đã đăng nhập Customer, JavaScript tự POST Query có AntiForgery; máy chủ kiểm tra lại active account/role/ownership và dùng attempt đã lưu. Nếu mất phiên hoặc Return không hợp lệ, đăng nhập rồi kiểm tra tại trang thanh toán. Chỉ trả về kết quả an toàn, không dùng Return làm bằng chứng thu tiền.
- Tối đa 5 lượt/attempt, cách nhau 5 phút, không polling/retry tự động. Audit QueryDR đã xác thực được đọc để giữ giới hạn/cooldown qua restart. Các lượt HTTP lỗi/chưa xác thực chỉ đếm ở limiter process; bộ đếm này reset khi restart. Thiết kế phục vụ host Sandbox đơn process, chưa nghiệm thu rate-limit phân tán cho Production.
- Phản hồi trùng và cuộc đua với IPN không thu/cộng điểm/consume promotion lần hai. Kết quả mâu thuẫn sau thành công giữ nguyên receipt thành công, ghi review và trả NeedsReview trên UI; không báo verified success sai.

## Tương thích schema, không DDL

Giữ nguyên bảng/cột, CHECK/FK/index, migration và snapshot. Do CHECK thành công hiện tại đòi cột `IpnReceivedAtUtc`, source hiện dùng cột tên lịch sử này làm thời điểm nhận bằng chứng provider đã xác thực (IPN hoặc QueryDR). `tblVnpayIpnEvent` tiếp tục là audit append-only, với outcome `QUERYDR_...` phân biệt rõ nguồn. Đây là mở rộng nghĩa trong source, không giả rằng QueryDR là IPN, không tạo dữ liệu lịch sử giả hoặc backfill. Comments model đã nêu rõ; không đổi EF mapping/DDL.

## File sửa/tạo

- `Options/VnpayOptions.cs`: QueryDrEnabled mặc định false, QueryDrServerIp mặc định rỗng.
- `Services/VnpayQueryDrClient.cs` (mới): transport/verifier và limiter; timeout 10 giây, giới hạn response 16 KB, không retry HTTP, không raw payload/secret/signature log.
- `Services/VnpayPaymentService.cs`: owner-checked QueryAsync và phần nhận bằng chứng chung cho IPN/QueryDR; audit provenance, cooldown, giữ review.
- `Controllers/VnpayController.cs`: POST Query có CSRF; Return chỉ đưa reference đã verify vào form.
- `Views/Vnpay/Index.cshtml`, `Return.cshtml`; `wwwroot/assets/js/vnpay-query.js` (mới): kiểm tra thủ công và POST tự động một lần sau Return; không tự lặp mạng.
- `Program.cs`: DI client/limiter, tắt redirect của transport; không sửa cấu hình Production hoặc bật feature đang chạy.
- `Models/VnpayPayment.cs`: chỉ comments về tên audit/timestamp lịch sử, không đổi mapping.
- `Tests/VnpaySandboxHost/Program.cs`, `QueryDrChecks.cs` (mới): host/fixture kiểm thử P3.2, fake transport; giữ hai Order demo gốc #1/#2 trong portal mặc dù test thêm Order giả riêng.
- `docs/deployment/Start-VnpaySandboxP32.ps1`: trỏ DLL mới `bin/P32QueryDr`; hidden prompt/consent và kiểm tra HTTPS/port giữ nguyên.
- `docs/deployment/VnpaySandbox.settings.example.json`: mẫu hai setting QueryDR, mặc định tắt và không có credential. Mẫu không được nạp vào app đang chạy.
- Báo cáo này và các log P3.2 QueryDrBuild/QueryDrChecks/QueryDrHttpChecks/QueryDrRegression.

## Kiểm thử thực tế

- **Build Release PASS: 0 warning, 0 error, 21.61s**, project host tham chiếu và build project chính. Log `PaymentLedgerPhase3_2_QueryDrBuild.log`.
- **40 focused protocol/SQL/HTTP checks PASS**: request checksum/date, response HMAC/merchant/reference/type/thiếu trường, JSON trùng key; ResponseCode 00 chưa chắc Paid; retry/cooldown kể cả limiter mới; QueryDR thành công → điểm/promotion/doanh thu một lần; Pending/failure/sai amount/signature/thiếu PayDate/late; QueryDR và IPN đồng thời; conflict sau success; audit không sửa; Cash+BankTransfer; CSRF, HTTP GET không query/settle, Customer khác đang active và Staff bị từ chối, client amount/actor bị bỏ qua, Return render auto-POST nhưng GET không Paid. Log `PaymentLedgerPhase3_2_QueryDrChecks.log`.
- HTTP đã kiểm tra lại riêng 8 ca với Customer khác thực sự active, trước lần chạy tổng 40 ca cuối; không cộng chồng thành ca mới. Log `PaymentLedgerPhase3_2_QueryDrHttpChecks.log`.
- **58 hồi quy VNPAY protocol/model/preview offline PASS**, chạy lại vì engine nhận bằng chứng dùng chung thay đổi. Không chạy suite SQL cũ hay full regression. Log `PaymentLedgerPhase3_2_QueryDrRegression.log`.
- JavaScript `node --check`: PASS; PowerShell launcher parser: PASS. Không tuyên bố nghiệm thu browser trực quan hoặc kết nối provider từ các test này.
- Lỗi runner ban đầu: tên enum Consumed không tồn tại (đúng là Redeemed), clock fixture cũ hơn quote, assertion nhầm TotalCost là payable. Đã sửa runner theo source, không nới guard hay đổi công thức tiền để làm test qua. Các dòng giả của lượt fail được giữ nguyên; không DELETE/reset fixture.

Tất cả SQL/DML kiểm thử chỉ trên `(localdb)\MSSQLLocalDB / KD_VnpaySandbox_P32_Test_45d6f72f971446c6a2f52f34e9d59308`, sau preflight DB_NAME/instance ONLINE/marker. Chỉ thêm dữ liệu giả và cập nhật các record giả phục vụ test (receipt/provider/audit/points/quota); không DDL, migration, Seeder hoặc tạo lại database. Không truy cập fixture Phase 1.5, Phase 2, P3.1 hoặc `KHACDUC204\SQLEXPRESS / KD_Restaurant`.

## Cấu hình và bước nghiệm thu còn lại

Không cần Merchant View TEST. IPN route vẫn được giữ tương thích, nhưng IPN inbound/đăng ký IPN không còn là điều kiện bắt buộc để QueryDR xác minh thanh toán. Chưa xác minh merchant đăng ký tại payment host vnpaytest.vn có được endpoint QueryDR vnpayment.vn chấp nhận qua mạng; chưa có kết quả provider thực tế.

Cần chủ dự án:

1. Cài/xác minh ngrok thủ công từ nguồn chính thức nếu chưa có. Chưa mở tunnel trong lượt này; vẫn chờ xác nhận riêng trước lệnh `ngrok http http://127.0.0.1:5192 --inspect=false`. Kiểm tra không capture raw query/signature ở app/proxy/ngrok cloud trước giao dịch.
2. Cung cấp HTTPS public origin cho Return. Host vẫn đặt cả Return/Ipn theo origin để giữ validation hiện có; không cần vào Merchant View để dùng QueryDR.
3. Xác định IP máy chủ gọi API theo yêu cầu VNPAY, không lấy IP trình duyệt hoặc IP edge ngrok. Trong terminal chỉ dành cho host fixture, đặt cấu hình không nhạy cảm rồi chạy launcher sau khi được phê duyệt:

```powershell
Set-Location 'D:\DACN\KD_Restaurant\KD_Restaurant'
$env:Vnpay__QueryDrServerIp = '<IP_MAY_CHU_GOI_QUERYDR>'
.\docs\deployment\Start-VnpaySandboxP32.ps1 -PublicUrl 'https://TEN.ngrok-free.app' -TmnCode '<SANDBOX_TMNCODE>' -AllowPreviouslyExposedSandboxSecret
```

Launcher hỏi HashSecret bằng nhập ẩn và token đăng nhập fixture >=24 ký tự; không đưa secret vào câu lệnh, appsettings, chat hoặc báo cáo. Phương án dùng khóa cũ đã được chủ dự án cho phép, chỉ Sandbox; lựa chọn khóa đã xoay vẫn có -ConfirmRotatedSecret. Host kiểm tra IP trước bind; thiếu/sai cấu hình thì dừng. QueryDrEnabled chỉ được host Sandbox riêng bật cho --serve; app chính vẫn mặc định false, không có thay đổi cấu hình Production trong lượt này.

4. Mở `/fixture`, dùng token fixture, ưu tiên Order #1 chưa có giao dịch. Order #2 có quote promotion từ lượt chuẩn bị trước và có thể đã hết hạn; chưa refresh/backfill quote của nó trong lượt này. Nếu cần demo promotion thật, chuẩn bị quote/Order giả mới bằng service hiện có trong bước được phê duyệt sau, không bỏ guard hết hạn. Chỉ dùng thẻ/OTP test. Sau Return, xác nhận POST Query được gọi, phản hồi provider thật được verify và `/fixture/evidence` cho thấy state/receipt/points/usage/revenue đúng một lần. Kiểm tra lại có giới hạn nếu Pending. Ctrl+C trong terminal host/tunnel tương ứng để dừng riêng từng process, không xóa fixture.

**Chưa chạy --serve, mở ngrok, gọi payment/QueryDR VNPAY thật, gửi email, publish/deploy hoặc thay đổi Production. Dữ liệu và kết quả ký trong test là synthetic, không phải bằng chứng Sandbox thành công. Dừng chờ phê duyệt và cấu hình chạy thật; không đánh Sandbox PASS.**
