# Kiểm thử thu hồi quyền đơn sau Logout

Ngày: 15/11/2026. Kết quả này bổ sung cho TEST-RESULTS.md, không thay thế kết quả kiểm thử trước.

## Thay đổi production

- CartController.PlaceOrder chỉ cấp CreatedOrderIds cho khách chưa đăng nhập. Tài khoản dùng quan hệ Booking.Customer.IdUser như trước.
- OrderAccess.RevokeAccountOrdersAsync đọc danh sách cũ, xóa key rồi chỉ giữ những ID đã có trong danh sách và thuộc Booking.Customer không liên kết User. ID không tồn tại/không đủ quan hệ bị loại. Không cấp thêm ID, không SaveChanges.
- AccountController.Logout gọi thu hồi trước SignOutAsync. Không xóa toàn bộ Session hay giỏ hàng, không sửa giao diện, MoMo, Membership, model hoặc migration.

## Vòng đời Session

| Luồng | Hành vi |
| --- | --- |
| Khách tạo đơn | Ghi ID vào CreatedOrderIds sau khi lưu xong đơn; giữ tối đa 50 ID như trước |
| Tài khoản tạo đơn | Không ghi quyền Session; truy cập bằng User đang hoạt động và quan hệ chủ đơn |
| Login | Không chuyển quyền khách sang tài khoản; khi đã đăng nhập, nhánh kiểm tra quyền chỉ xét User |
| Register | Không sửa CreatedOrderIds, không tự đăng nhập; không sửa luồng này |
| Logout | Loại quyền đơn liên kết tài khoản, kể cả quyền cũ trước bản sửa; giữ đơn khách chưa liên kết trong cùng Session |
| Session khác/hết hạn | Không có quyền khách của Session trước |

Production chỉ có PlaceOrder ghi quyền, OrderAccess đọc/lọc quyền và Logout gọi thu hồi. Test fixture và route cấp quyền giả trong WebChecks chỉ phục vụ kiểm thử.

## Bằng chứng chạy

Runtime in ra khi chạy cả hai suite: .NET 8.0.25. Test host dùng SQLite trong bộ nhớ và gateway giả, không chạy Program/DbSeeder hay đọc appsettings production.

| Kiểm tra | Kết quả |
| --- | --- |
| User 1 Login thật, PlaceOrder thật, Checkout chính đơn vừa tạo | Đạt |
| User 2 Login thật, có Customer và đơn riêng; đổi sang ID đơn User 1 | GET và POST ConfirmPayment có token hợp lệ đều 404 |
| User 1 Logout thật, cùng cookie container/Session truy cập lại | Checkout, ConfirmPayment và ReconcilePayment đều 404 |
| Quyền tài khoản cũ trước bản sửa | Bị thu hồi khi Logout; route thử nghiệm chỉ dùng để giả lập quyền cũ |
| Khách PlaceOrder thật, Checkout cùng Session | 200 |
| Session khách khác truy cập đơn khách thật đã tồn tại | GET và POST ConfirmPayment có token hợp lệ đều 404 |
| Khách tạo đơn, Login, tạo đơn tài khoản, Logout | Đơn khách còn 200; đơn tài khoản mới và quyền tài khoản cũ đều 404 |
| Đơn khách được giữ quyền sau Logout chọn thanh toán tại nhà hàng | POST chuyển hướng thành công, PaymentTime vẫn null |
| Dữ liệu trước/sau Logout và các request bị từ chối | Snapshot mọi scalar của order, detail, booking, thẻ, lịch sử điểm và ledger MoMo giống nhau; có mẫu đơn đã thanh toán và lịch sử điểm |
| Suite mới | 24/24 assertion HTTP/MVC đạt |
| HTTP cũ | 12/12 đạt, không xóa hay viết lại assertion cũ |
| Regression cũ | 39/39 đạt |
| Build ứng dụng --no-restore | Đạt, 0 warning, 0 error |
| Build project kiểm thử --no-restore | Đạt, 0 error; 1 NU1900 do không truy cập được nguồn advisory NuGet |
| git diff --check phạm vi source/test thay đổi | Sạch |
| git diff --check toàn workspace | Còn trailing whitespace trong obj/Debug/net8.0/KD_Restaurant.GeneratedMSBuildEditorConfig.editorconfig:155 do build sinh ra; không sửa artifact này |

Các test mới chạy trong LogoutWebChecks.cs, được WebChecks gọi sau toàn bộ 12 kiểm tra cũ. Đăng ký PasswordHasher thật cho AccountController và seed mật khẩu băm giả. Các luồng mới không dùng route login giả. Cookie authentication, Session, authorization và antiforgery đều chạy qua MVC pipeline.

## Chạy lại

Từ thư mục gốc, với runtime cục bộ .runtime8 đã chuẩn bị:

```powershell
dotnet build Tests/PaymentChecks/PaymentChecks.csproj --no-restore --verbosity quiet
& ./Tests/PaymentChecks/.runtime8/dotnet.exe ./Tests/PaymentChecks/bin/Debug/net8.0/PaymentChecks.dll --http
& ./Tests/PaymentChecks/.runtime8/dotnet.exe ./Tests/PaymentChecks/bin/Debug/net8.0/PaymentChecks.dll
```

## Giới hạn

- Không kết nối SQL Server/database nhà hàng, không gọi MoMo thật, không chạy migration; chỉ tạo dữ liệu giả trong SQLite của test.
- Chưa kiểm thử Login/Logout đồng thời trên nhiều tab, lỗi Session store/DB trong khi thu hồi, hoặc triển khai nhiều instance. Request đang chạy trước Logout không thuộc bằng chứng thu hồi tuần tự này.
- Register được đối chiếu bằng đọc code, chưa bổ sung HTTP test đăng ký mới trong nhiệm vụ này.
- Không sửa các lỗi UI đã báo cáo trước. Không dùng kết quả này để nghiệm thu toàn bộ hệ thống production.
