# Kiểm tra thanh toán offline

Kết quả kiểm thử thực tế, giới hạn và lỗi giao diện: [TEST-RESULTS.md](TEST-RESULTS.md).

Để chạy với runtime .NET 8 riêng (script chuẩn bị cần tải từ Microsoft):

```powershell
./Tests/PaymentChecks/Prepare-Runtime8.ps1
dotnet build Tests/PaymentChecks/PaymentChecks.csproj --no-restore
& ./Tests/PaymentChecks/.runtime8/dotnet.exe ./Tests/PaymentChecks/bin/Debug/net8.0/PaymentChecks.dll
& ./Tests/PaymentChecks/.runtime8/dotnet.exe ./Tests/PaymentChecks/bin/Debug/net8.0/PaymentChecks.dll --http
```

`--http` chạy host thử nghiệm loopback, SQLite và gateway giả. `--serve` giữ host giao diện trong 3 phút với dữ liệu giả; không dùng để triển khai.

SQL Server là chế độ riêng, **có tạo/ghi/xóa database thử nghiệm** và cần SQL Server LocalDB được cài sẵn. Chỉ chạy khi được phép tạo instance thử nghiệm:

```powershell
./Tests/PaymentChecks/Run-SqlServerChecks.ps1
```

Script dùng instance có tên ngẫu nhiên, không dùng cấu hình database nhà hàng, không chạy migration và dọn instance của chính lần chạy trong finally. SQL suite kiểm tra callback service; retry trong test driver mô phỏng gateway gửi lại. Không khẳng định mọi tình huống concurrency đã được kiểm chứng.

Chạy từ thư mục gốc:

```powershell
dotnet build Tests/PaymentChecks/PaymentChecks.csproj
dotnet Tests/PaymentChecks/bin/Debug/net8.0/PaymentChecks.dll
```

Đây là executable regression suite, không phải project dùng `dotnet test`.
Suite dùng credential giả, HTTP handler giả và SQLite **trong bộ nhớ**; không đọc
appsettings, không khởi động Program/DbSeeder, không gọi MoMo hoặc SQL Server.
Các ca đồng thời dùng DbContext/kết nối độc lập; xung đột SQLite được thử lại như
IPN trả 503 rồi được gửi lại. Không dùng kết quả này để khẳng định đã kiểm thử khóa SQL Server.

## Lưu trữ và triển khai

Migration `AddMomoPaymentRequests` chỉ tạo bảng `tblMomoPayment`, FK tới order và
unique index cho requestId, orderId MoMo, (partnerCode, transId), một request pending/order.
Không sửa bảng hoặc dữ liệu cũ. Migration chưa được áp dụng bởi nhiệm vụ này.
Design-time factory chỉ dựng model, không khởi động ứng dụng hoặc seeder.
Không dùng connection string dummy của factory để thực hiện `database update`;
khi được phép triển khai cần chỉ định connection string môi trường bằng kênh bảo mật.

Trước khi cho phép thanh toán online, cần review migration và triển khai riêng
trên database kiểm thử rồi mới tới môi trường thật theo phê duyệt. Không bật lại
callback cũ để xử lý yêu cầu đã tạo trước khi có snapshot. Các giao dịch cũ phải
được đối soát qua kênh merchant đáng tin cậy.

## Những ca cần kiểm chứng trên SQL Server kiểm thử

- Hai IPN hợp lệ đồng thời cho cùng order: một PaymentTime, một lần cộng/trừ điểm.
- Hai order dùng cùng một thẻ đồng thời: số dư và lịch sử chính xác.
- Cùng transId dùng cho request khác: bị từ chối bởi kiểm tra và unique index.
- Callback tới trong lúc hủy/đóng order; callback tới trước return URL.
- Mất kết nối/deadlock: rollback, trả lỗi để gửi lại; không trả thành công trước commit.
- Thanh toán tại quầy, bằng toàn bộ điểm và một phần điểm qua sandbox đã được cấp phép.

## Hành vi cần biết

- Return URL chỉ đọc trạng thái đã lưu; IPN hợp lệ mới ghi nhận tiền.
- Chưa có IPN thì trang thanh toán báo chờ, không báo thành công theo query string.
- Yêu cầu pending giữ nguyên snapshot; không đổi phương thức/số tiền giữa chừng.
- Timeout hoặc mã chưa xác định giữ pending để đối soát; không tự suy ra thất bại.
- Các mã thất bại cuối cùng được liệt kê theo tài liệu MoMo cho phép tạo yêu cầu mới.
- Tiền MoMo được ghi nhận bền vững bằng `PaymentReceived` trước khi áp dụng điểm/đơn.
  Nếu không trừ được đúng snapshot, chỉ phần áp dụng đơn/điểm rollback; receipt chuyển
  `NeedsReview`. Không mất bằng chứng đã thu tiền, không cho thu thêm, không tự thay tỷ lệ điểm.
  Sau khi giải quyết bất nhất nghiệp vụ, thao tác đối soát có thể áp dụng receipt đúng một lần.
- Tỷ lệ điểm giữ nguyên: 10.000 VND/điểm tích lũy, 1.000 VND/điểm sử dụng.
- Thiếu bảng mới thì online bị chặn; thanh toán tại nhà hàng/toàn bộ bằng điểm vẫn dùng được.
- Luồng này hỗ trợ autoCapture=true; chế độ hai bước capture chưa được triển khai.

Nguồn hợp đồng:
- https://developers.momo.vn/v3/docs/payment/api/wallet/onetime/
- https://developers.momo.vn/v3/docs/payment/api/result-handling/resultcode/
- https://developers.momo.vn/v3/docs/payment/api/payment-api/query/

## Bổ sung sau review

- Checkout, ConfirmPayment và ReconcilePayment yêu cầu chủ tài khoản hoặc phiên khách
  thực sự tạo đơn. Biết ID hoặc số điện thoại không cấp quyền. Phiên mất/hết hạn cần
  nhà hàng hỗ trợ, không có cơ chế mở lại đơn chỉ bằng ID.
- PlaceOrder không tự tìm/ghép Customer theo điện thoại. Khách vãng lai tạo hồ sơ
  chưa liên kết; tài khoản chỉ cập nhật hồ sơ thuộc chính mình.
- Cấu hình/số tiền không hợp lệ bị chặn trước khi tạo Pending.
- Create bị từ chối với mã cuối cùng và đầy đủ định danh khớp thì giải phóng Pending.
  Timeout, phản hồi thiếu dữ liệu hoặc không khớp vẫn giữ Pending, không suy ra thất bại.
- Nút **Kiểm tra lại thanh toán MoMo** tại checkout dùng query server-to-server đã ký.
  Phản hồi query phải khớp partner, requestId của lần query, orderId, amount, extraData.
  Người dùng không được gửi payload query để tự xác nhận thanh toán.
- Mã 9000 được xử lý theo luồng một bước autoCapture=true; không hỗ trợ hai bước.
- Admin/Manager có quyền OrderManagement mở **/Admin/MomoPayments** từ menu
  **Đối soát MoMo**. GET chỉ hiển thị; POST kiểm tra lại có antiforgery.
  Không có nút cưỡng bức coi giao dịch là thất bại hay tự giảm điểm còn thiếu.
- Thu tiền tại quầy bị chặn khi có giao dịch chưa rõ kết quả. Đơn trả online chỉ kết
  thúc phục vụ, giữ nguyên giờ/phương thức thanh toán và điểm. Thực đơn phát sinh
  sau thanh toán cần đối soát riêng, không tự thu lại toàn bộ đơn.
- Không thêm cột, đổi schema hoặc tạo migration mới ở lần bổ sung này. Giá trị State
  0/1/2 giữ nguyên; 3=PaymentReceived, 4=NeedsReview dùng cột int hiện có.
- Mỗi lần chạy suite in runtime thực tế; RollForward=Major không chứng minh .NET 8.
