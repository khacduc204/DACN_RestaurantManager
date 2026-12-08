# Tách CurrentOrder GET và CheckIn POST

Ngày: 15/11/2026.

## Thay đổi production

1. Areas/Admin/Controllers/BookingsController.cs:
   - CurrentOrder giữ nguyên tên/route và HttpGet; tải Booking/Order bằng AsNoTracking, đọc chi tiết món, dựng ViewModel. Bỏ nhánh tạo Order và ghi TimeIn/SaveChanges khi xem trang.
   - CheckIn giữ HttpPost, ValidateAntiForgeryToken, role AdminManagerStaff, permission BookingManagement và JSON redirectUrl về Book/Index cho caller hiện có.
   - Thêm chặn Booking hủy/hoàn tất, Order có TimeOut và bàn không hoạt động; vẫn chặn Booking thiếu/không hoạt động/chưa xếp bàn.
   - Serializable transaction bao trùm tra cứu/cập nhật Order, Booking và Table. SQL Server khóa dòng Booking bằng UPDLOCK,HOLDLOCK trước khi tìm Order, kể cả chưa có Order. SaveChanges rồi commit; nhánh trả sớm/exception dispose transaction để rollback. Không sửa PaymentTransaction hay nghiệp vụ thanh toán.
2. ViewModels/BookingManagementViewModel.cs: thêm IsClosed và CanCheckIn, truyền TimeIn/TimeOut đang có.
3. Areas/Admin/Views/Bookings/CurrentOrder.cshtml: hiển thị chưa nhận bàn/đã nhận bàn/đóng; POST form nhận bàn có antiforgery, gửi qua helper AJAX hiện có rồi mở lại GET. Đơn đóng không có nút nhận bàn, các control chỉnh sửa được đặt trong disabled fieldset. Đây là trạng thái giao diện, không thay thế kiểm tra server tại các endpoint khác.

Không sửa các link trong Book/Index, Book/History, Bookings/Details; chúng tiếp tục mở GET chỉ đọc. Bookings/Index tiếp tục gọi CheckIn POST và dùng JSON redirectUrl như trước. Luồng đặt trước vẫn có thể tồn tại Order chưa TimeIn; POST CheckIn dùng lại Order đó. Không tự nhận bàn khi mở trang. Đơn trả trước vẫn được nhận bàn nếu chưa đóng phục vụ.

Không thêm constraint/schema/migration; khóa chống hai CheckIn cùng Booking nằm trong transaction SQL Server. Không mở rộng cam kết này sang những action khác có thể tạo Order mà không lấy cùng khóa.

## Kết quả thực thi

Runtime thực tế .NET 8.0.25. HTTP host dùng Kestrel/MVC/controller/Razor thật, cookie auth/permission/antiforgery thật; dữ liệu SQLite trong bộ nhớ, gateway giả. Test đăng nhập admin/customer bằng route test-only để tập trung vào pipeline CheckIn; không kiểm chứng mật khẩu trong nhóm mới. SQL concurrency gọi action CheckIn thật bằng DbContext riêng, không chạy authorization filter; authorization đã kiểm tra riêng qua HTTP.

| Kiểm tra | Kết quả |
| --- | --- |
| GET Booking chưa có Order | Hiển thị form POST nhận bàn, không tạo Order |
| GET Order thiếu TimeIn, kể cả đơn trả trước | Không điền TimeIn, không thay payment/points |
| GET Booking hủy/hoàn tất/không hoạt động hoặc Order có TimeOut | Chỉ hiển thị trạng thái đóng, không có form nhận bàn, control bị disabled |
| GET lặp và GET sau nhận bàn | Snapshot tất cả scalar của Booking, Order, detail, Table, card, history, ledger MoMo không đổi |
| GET CheckIn | 405 |
| POST thiếu/sai antiforgery | 400 |
| Anonymous/Customer vào CurrentOrder hoặc POST CheckIn | Bị chặn bằng redirect authentication/access-denied |
| Admin bị tắt BookingManagement | POST bị chặn |
| Booking thiếu/hủy/hoàn tất/không hoạt động/chưa xếp bàn hoặc Order có TimeOut | POST trả success=false, snapshot dữ liệu nghiệp vụ không đổi |
| POST nhận bàn hợp lệ | Tạo Order khi thiếu; gán TimeIn và chuyển trạng thái Booking/Table sang phục vụ |
| POST lặp | Thành công, không thêm Order, giữ nguyên TimeIn và snapshot |
| POST với Order có sẵn thiếu TimeIn | Dùng lại Order; đơn trả trước giữ PaymentTime, PaymentMethod và PointsEarned |
| SQL Server: hai CheckIn cùng Booking đồng thời | Cả hai thành công, đúng một Order với TimeIn |
| SQL Server: gửi lại | TimeIn giữ nguyên, Booking/Table đúng trạng thái |

Tổng: **29 assertion HTTP mới đạt**, **5 assertion SQL đạt**. Regression hiện có: **39 offline + 12 HTTP + 24 HTTP Logout đều đạt**. Không xóa/viết lại các assertion cũ.

Lần SQL đầu dừng ở fixture vì gán explicit identity của tblBooking_status. Đã sửa riêng test để SQL Server tự cấp ID; lần chạy sau đạt toàn bộ. Database và instance LocalDB riêng được drop/stop/delete cả hai lần. Không dùng kết quả lần lỗi để kết luận concurrency.

Build project test net8.0 thành công (0 error, 1 NU1900 do nguồn advisory NuGet không truy cập được). Build ứng dụng net8.0 thành công (0 error, 0 warning). Dùng OutDir riêng .artifacts/checkin-build để tránh file của ứng dụng hiện có đang bị khóa. Không khởi động ứng dụng production.

Đã đọc git diff, git status --short và git diff --stat. Diff-check source/test phạm vi sửa sạch. Diff-check toàn workspace còn whitespace ở obj/Debug/net8.0/KD_Restaurant.GeneratedMSBuildEditorConfig.editorconfig:155; không sửa artifact để làm sạch.

## File test bổ sung/cập nhật

- CurrentOrderChecks.cs: HTTP và SQL concurrency.
- WebChecks.cs: chạy nhóm HTTP mới sau các nhóm cũ.
- Program.cs trong test: chế độ --checkin.
- SqlServerChecks.cs và Run-SqlServerChecks.ps1: tái sử dụng database LocalDB riêng, thêm chế độ -CheckIn.
- Báo cáo này.

## Chạy lại

Từ thư mục gốc, cần runtime .runtime8 và LocalDB đã có:

```powershell
dotnet build Tests/PaymentChecks/PaymentChecks.csproj --no-restore --framework net8.0 --verbosity quiet -p:OutDir=D:/DACN/KD_Restaurant/KD_Restaurant/Tests/PaymentChecks/.artifacts/checkin-build/
& ./Tests/PaymentChecks/.runtime8/dotnet.exe ./Tests/PaymentChecks/.artifacts/checkin-build/PaymentChecks.dll --http
& ./Tests/PaymentChecks/.runtime8/dotnet.exe ./Tests/PaymentChecks/.artifacts/checkin-build/PaymentChecks.dll
./Tests/PaymentChecks/Run-SqlServerChecks.ps1 -CheckIn -TestAssembly '.artifacts/checkin-build/PaymentChecks.dll'
```

## Kiểm tra thủ công và giới hạn

Trên môi trường thử nghiệm được phép ghi: mở đơn chưa nhận bàn từ lịch đặt bàn/chi tiết/lịch sử và refresh, xác nhận dữ liệu không đổi. Xếp bàn nếu thiếu, bấm Nhận bàn, xác nhận trạng thái và giờ. Mở lại/gửi lại POST không đổi giờ. Kiểm tra thêm món, chuyển bàn, thanh toán, kết thúc phục vụ, in hóa đơn; mở đơn hủy/hoàn tất phải chỉ xem.

Chưa kiểm thử trình duyệt chạy JavaScript của nút mới, giao diện responsive, request mất kết nối/deadlock, race CheckIn với AddMenuItem/Cancel/CompleteOrder hoặc toàn bộ quy trình phục vụ end-to-end. Chưa kiểm chứng nhiều schema/database legacy. Giữ nguyên cách tìm status phục vụ và quy ước status ID hiện có.

Không chạy migration, không kết nối database nhà hàng hoặc gọi MoMo thật. Không sửa MoMo, Membership, OrderAccess, Logout, DbSeeder hay các GET xóa/bật tắt khác trong nhiệm vụ này. Không có cam kết thu hồi quyền hay chống race ngoài phạm vi CheckIn được kiểm thử.
