# MenuItem Delete/IsActive: POST và antiforgery

Ngày: 16/11/2026.

## Thay đổi

Production chỉ sửa Areas/Admin/Controllers/MenuItemController.cs và Areas/Admin/Views/MenuItem/Index.cshtml.

Trước: Delete và IsActive không có ràng buộc method, nhận được GET; link trên Index gọi thẳng thao tác ghi. Sau: chỉ HttpPost, cả hai có ValidateAntiForgeryToken, giữ Authorize(Roles=AdminManagerStaff) và PermissionAuthorize(MenuCatalog).

Giữ route /Admin/MenuItem/Delete/{id} và /Admin/MenuItem/IsActive/{id}, tên action, redirect về Index, biểu tượng, class nút và xác nhận xóa. View đổi link sang form POST dùng tag helper, token thật và nhóm nút Bootstrap lồng nhau; không thêm JavaScript.

Contract IsActive có thay đổi có chủ đích: nhận bool? isActive bắt buộc hợp lệ. Thiếu hoặc sai định dạng trả 400. View gửi hidden isActive bằng trạng thái đối nghịch với trạng thái đang hiển thị. Server gán trạng thái đích, không đảo trạng thái đang lưu. Retry cùng payload giữ nguyên giá trị. Các caller tìm thấy chỉ ở Index và đã cập nhật; không có caller JavaScript riêng trong repository. Request POST cũ chỉ có id không còn được chấp nhận. Hai request có trạng thái đích khác nhau vẫn có thể ghi đè theo thứ tự đến; không thêm optimistic concurrency hay thay schema.

Delete giữ nguyên Find/Remove/SaveChanges và cách xử lý lỗi hiện tại. Không thêm cascade, không sửa FK hoặc dữ liệu lịch sử. FK MenuReview được cấu hình ClientSetNull với FK required; quan hệ OrderDetail có FK nullable, không cấu hình database cascade delete trong model/snapshot. Các test dùng request/context riêng, không preload dependent entity, đã xác minh FK database chặn xóa khi đang được tham chiếu.

**Hạn chế có sẵn:** Delete món có OrderDetail hoặc review vẫn phát sinh DbUpdateException và HTTP 500, chưa có thông báo thân thiện cho người dùng. Giữ hành vi này theo yêu cầu không đổi logic/xử lý lỗi xóa; dữ liệu lịch sử đã được kiểm chứng không đổi. Không coi HTTP 500 là trải nghiệm xóa đã được cải thiện.

## Kiểm thử thực tế

MenuItemChecks.RunHttpAsync gọi endpoint Controller và Razor thật qua Kestrel/MVC pipeline. Dùng SQLite memory riêng, cookie auth, authorization và antiforgery thật; route login giả chỉ nằm trong test host. Đọc form render thật để lấy URL/token/trạng thái đích. Không chạy Program/DbSeeder hoặc đọc appsettings.

Mỗi request bảo vệ/không hợp lệ được so sánh snapshot scalar trước/sau của MenuItem, Order, OrderDetail, MenuReview, Booking, thẻ, lịch sử điểm và ledger MoMo; không chỉ kiểm HTTP status. Permission test sửa dữ liệu giả, không đổi ma trận production.

| Trường hợp bắt buộc | Kết quả |
| --- | --- |
| 1. GET Delete | 405; không xóa/chỉnh dữ liệu |
| 2. GET IsActive | 405; không đổi dữ liệu |
| 3. POST thiếu token | Cả hai 400; dữ liệu không đổi |
| 4. POST token sai | Cả hai 400; dữ liệu không đổi |
| 5. POST Delete hợp lệ | Xóa món không được tham chiếu, redirect Index; dữ liệu khác giữ nguyên |
| 6. POST IsActive hợp lệ | false và true đều được gán đúng, redirect Index |
| 7. Chưa đăng nhập | Cả hai POST bị redirect xác thực; dữ liệu không đổi |
| 8. Customer | Cả hai POST bị redirect access-denied; dữ liệu không đổi |
| 9. Admin không có MenuCatalog | Cả hai POST bị chặn dù có token hợp lệ; dữ liệu nghiệp vụ không đổi |
| 10. Retry IsActive | Gửi cùng false hai lần, cùng true hai lần; snapshot không đổi ở lần lặp. Thiếu/sai trạng thái đích trả 400 và không ghi |
| 11. Món có lịch sử tham chiếu | OrderDetail và MenuReview được thử riêng; POST trả lỗi FK/500 theo hành vi cũ, món và mọi dữ liệu lịch sử giữ nguyên |

Test Delete thành công kiểm tra món đã biến mất, sau đó khôi phục riêng dòng giả đó để đối chiếu snapshot toàn bộ phần dữ liệu còn lại. Việc khôi phục chỉ nằm trong fixture SQLite; không phải hành vi production.

MenuItemChecks.RunSqlAsync gọi controller logic thật trên SQL Server LocalDB 15.0.4382.1, DbContext riêng và schema từ EF model thật: **5 assertion đạt**. SQL Server từ chối xóa cả hai loại tham chiếu với lỗi 547 và giữ snapshot; retry false giữ nguyên; xóa món không tham chiếu thành công. Nhóm này không chạy filter HTTP; bằng chứng filter nằm ở nhóm HTTP phía trên. Database và instance thử nghiệm đã được dọn.

Lần HTTP đầu dừng ở fixture vì model có SQL default getdate() mà SQLite không hỗ trợ. Đã sửa riêng fixture để cấp CreatedDate/ModifiedDate, không sửa model. Lần chạy lại hoàn tất toàn bộ 11 nhóm tình huống.

Regression cũ sau sửa: 39/39 offline; 12/12 HTTP thanh toán; 24/24 HTTP Logout; 29 assertion CurrentOrder/CheckIn đều đạt. Không xóa hoặc viết lại assertion cũ.

## Build và Git

- SDK thực tế: 10.0.103; build target net8.0. Không tuyên bố đã build bằng SDK 8.
- Runtime in ra khi chạy suite: .NET 8.0.25.
- Build ứng dụng net8.0: 0 warning, 0 error.
- Build test net8.0: 0 error, 1 NU1900 do không truy cập được nguồn advisory NuGet.
- Dùng OutDir Tests/PaymentChecks/.artifacts/menuitem-build riêng, không đụng tiến trình ứng dụng đang có.
- Đã xem git diff, git status --short, git diff --stat. Chỉ hai file production nêu trên được sửa trong nhiệm vụ; các thay đổi cũ được giữ nguyên.
- git diff --check phạm vi source/test sạch. Toàn workspace còn whitespace tại obj/Debug/net8.0/KD_Restaurant.GeneratedMSBuildEditorConfig.editorconfig:155. Không chỉnh bin/obj để làm sạch.

File test thay đổi: thêm MenuItemChecks.cs; cập nhật WebChecks.cs, Program.cs trong test, SqlServerChecks.cs và Run-SqlServerChecks.ps1 để thêm nhóm/menuitem mode; thêm báo cáo này.

## Chạy lại

Từ thư mục gốc, cần .runtime8 và SQL LocalDB đã chuẩn bị; script SQL tạo/ghi/dọn database giả:

```powershell
dotnet build Tests/PaymentChecks/PaymentChecks.csproj --no-restore --framework net8.0 --verbosity quiet -p:OutDir=D:/DACN/KD_Restaurant/KD_Restaurant/Tests/PaymentChecks/.artifacts/menuitem-build/
& ./Tests/PaymentChecks/.runtime8/dotnet.exe ./Tests/PaymentChecks/.artifacts/menuitem-build/PaymentChecks.dll --http
& ./Tests/PaymentChecks/.runtime8/dotnet.exe ./Tests/PaymentChecks/.artifacts/menuitem-build/PaymentChecks.dll
./Tests/PaymentChecks/Run-SqlServerChecks.ps1 -MenuItem -TestAssembly '.artifacts/menuitem-build/PaymentChecks.dll'
```

## Giới hạn

Chưa kiểm thử click/hủy confirm và bố cục responsive bằng browser, schema legacy/database triển khai, mất mạng thực hoặc request khác mục tiêu đến đồng thời. Các assertion HTML xác nhận POST form, token, URL, hidden target và confirm vẫn được render, không thay thế kiểm tra trực quan.

Không truy cập database nhà hàng, không gọi MoMo thật, không chạy migration, không đổi model/schema. Không sửa MenuController, SliderController, BookingsController, CurrentOrder/CheckIn, Membership, OrderAccess, Logout, DbSeeder hoặc giao diện ngoài MenuItem. Không commit/reset Git.
