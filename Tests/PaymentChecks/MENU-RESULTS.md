# Menu Delete/IsActive: POST và antiforgery

Ngày: 16/11/2026.

## Phân tích quan hệ và caller

- tblMenu là menu điều hướng: có IdMenu, ParentId, Levels, Position, UrlPath. Không có navigation tới MenuItem hoặc navigation cha/con.
- KDContext chỉ cấu hình PK IdMenu; snapshot hiện tại không có FK liên quan tblMenu. LocalDB tạo từ model đã được kiểm tra trực tiếp qua sys.foreign_keys: không có FK đi/đến tblMenu, kể cả self-FK.
- tblMenuItem liên kết tblMenuCategory qua IdCategory; không liên kết tblMenu. Không được coi Menu và MenuCategory là cùng bảng. Quan hệ category-item cascade không phải quan hệ Menu-item và không bị sửa.
- ParentId chỉ là scalar: hiện tại xóa cha được phép, con còn nguyên ParentId cũ. Đây là hạn chế toàn vẹn có sẵn, không phải policy cascade hay bằng chứng đã bảo vệ quan hệ cha/con.
- Caller Delete tìm thấy ở Areas/Admin/Views/Menu/Index.cshtml. Không tìm thấy caller production của Menu.IsActive trong Controller/View/Service/JavaScript được tìm trong repository. Checkbox IsActive của Create/Edit thuộc action Create/Edit, không gọi action IsActive. Caller mới của IsActive chỉ là kiểm thử.
- Không có schema/database triển khai thật được truy cập, vì vậy không kết luận live database có đúng ràng buộc như model. Không tìm thấy SQL script riêng ngoài migration trong phạm vi tìm kiếm repository.

## Thay đổi production

Chỉ sửa Areas/Admin/Controllers/MenuController.cs và Areas/Admin/Views/Menu/Index.cshtml.

Trước: Delete và IsActive không giới hạn HTTP method, GET gọi được và ghi database. Sau: cả hai chỉ HttpPost và có ValidateAntiForgeryToken. Giữ role AdminManagerStaff, permission MenuStructure, tên action, route và redirect Index.

Delete giữ Find/Remove/SaveChanges, không thêm xóa con, không thêm catch/che lỗi FK. Link Delete đổi thành form POST có token; nút giữ btn btn-danger btn-sm, biểu tượng, title và nội dung confirm. Form d-inline giữ cạnh nút Edit, không thêm JavaScript.

IsActive đổi contract từ IsActive(int id) đảo trạng thái sang IsActive(int id, bool? isActive) gán trạng thái đích. Thiếu hoặc binding sai trả 400 trước thao tác ghi. Giữ URL /Admin/Menu/IsActive/{id}, chỉ chấp nhận POST có token và trạng thái đích. Retry cùng true/false không đảo lại. Không thêm UI IsActive vì không có nhu cầu/caller hiện tại. Request cũ chỉ có id không còn hợp lệ; chưa xác minh được caller ngoài repository.

Không sửa schema/model/migration, policy cha/con hoặc các module ngoài phạm vi.

## Kiểm thử thực thi

HTTP dùng Kestrel/MVC, production Controller/Razor, cookie auth, permission filter và antiforgery thật. Dữ liệu SQLite memory riêng, login giả chỉ nằm trong test host. Delete lấy action URL và token từ form render thật; IsActive được test trực tiếp do không có UI caller.

Snapshot trước/sau bao gồm mọi scalar Menu, MenuItem, MenuCategory, Order, OrderDetail, MenuReview, Booking, thẻ, lịch sử điểm và ledger MoMo. Khi xóa hợp lệ, snapshot mong đợi chỉ loại đúng dòng Menu đích; dữ liệu còn lại phải giống hệt. Nhóm FK lỗi còn kiểm tra riêng dòng tham chiếu thử nghiệm.

| Test yêu cầu | Kết quả/bằng chứng |
| --- | --- |
| 1. GET Delete | 405, toàn bộ snapshot không đổi |
| 2. GET IsActive | 405, snapshot không đổi |
| 3. POST thiếu token | Cả hai trả 400, snapshot không đổi |
| 4. POST token sai | Cả hai trả 400, snapshot không đổi |
| 5. Delete hợp lệ | Redirect /Admin/Menu; chỉ Menu đích bị xóa |
| 6. IsActive hợp lệ | Không có caller production; vẫn kiểm thử endpoint với cả true/false và token hợp lệ, giá trị lưu đúng |
| 7. Chưa đăng nhập | Cả hai POST bị chặn/redirect xác thực; snapshot không đổi |
| 8. Customer | Cả hai POST bị chặn/access-denied; snapshot không đổi |
| 9. Admin thiếu MenuStructure | Cả hai bị chặn dù token hợp lệ; snapshot nghiệp vụ không đổi |
| 10. Retry | Cùng false hai lần và cùng true hai lần giữ snapshot. Thiếu/sai target trả 400 và không ghi |
| 11. Menu có MenuItem tham chiếu | Không áp dụng trong model hiện tại vì không có FK/quan hệ đó. Metadata EF và SQL chứng minh điều này; test xóa Menu khi MenuItem/OrderDetail/lịch sử đang tồn tại giữ nguyên toàn bộ dữ liệu này |
| 12. Cha/con | HTTP và SQL đều xác nhận xóa cha không xóa/sửa con; ParentId cũ vẫn còn. Xóa con sau đó không đổi các Menu khác. Giữ hành vi hiện có, không tuyên bố đã khắc phục ParentId treo |
| 13. Xóa thất bại do FK | Dùng FK NO ACTION **giả lập chỉ trong database test**, mô tả bên dưới. HTTP 500/SQL lỗi 547, toàn bộ snapshot và dòng FK giả giữ nguyên |

Vì model thật không có FK của Menu, không thể dựng test 'MenuItem tham chiếu Menu' mà vẫn giữ đúng model. Để thực sự kiểm tra nhánh lỗi ràng buộc, fixture tạo bảng MenuAuditReference với FK tới Menu chỉ trong database test. Bảng giả được dùng ở cả SQLite và LocalDB; không nằm trong model/migration/production. Kết quả này không chứng minh production có FK đó hoặc cho phép suy ra schema legacy. Delete không bắt lỗi nên khi database có FK chặn, lỗi 500 hiện có vẫn được giữ nguyên, chưa có thông báo thân thiện.

SQL Server LocalDB 15.0.4382.1: **9 assertion đạt**, gồm metadata, FK giả, retry, xóa cha/con và bảo toàn dữ liệu. Nhóm SQL gọi action thật bằng DbContext riêng, không chạy filter; các filter được xác minh qua HTTP. Database/instance riêng đã được drop/stop/delete sau chạy.

Nhóm HTTP mới hoàn tất toàn bộ các trường hợp áp dụng. Regression hiện có cũng đạt: 39/39 offline; 12/12 HTTP thanh toán; 24/24 HTTP Logout; 29 assertion CurrentOrder; toàn bộ nhóm MenuItem trước đó. Không xóa hoặc viết lại assertion cũ.

## Build và Git

- SDK thực tế 10.0.103; target build net8.0. Không tuyên bố đã dùng SDK 8.
- Test chạy runtime thực tế .NET 8.0.25.
- Build ứng dụng: thành công, 0 warning/0 error.
- Build test: thành công, 0 error, 1 NU1900 vì không lấy được nguồn advisory NuGet.
- Output riêng Tests/PaymentChecks/.artifacts/menu-build, không chạy ứng dụng production.
- Đã kiểm tra git diff, git status --short và git diff --stat; giữ nguyên các thay đổi của nhiệm vụ trước.
- Diff-check source/test trong phạm vi sạch. Toàn workspace còn whitespace ở obj/Debug/net8.0/KD_Restaurant.GeneratedMSBuildEditorConfig.editorconfig:155; không sửa bin/obj để làm sạch diff.

File test: thêm MenuChecks.cs; cập nhật WebChecks.cs, Program.cs trong test, SqlServerChecks.cs, Run-SqlServerChecks.ps1 để thêm chế độ --menu/-Menu; thêm báo cáo này.

## Chạy lại

Từ thư mục gốc, cần runtime .runtime8 và LocalDB đã chuẩn bị. Script SQL chỉ tạo/ghi/dọn instance/database giả riêng:

```powershell
dotnet build Tests/PaymentChecks/PaymentChecks.csproj --no-restore --framework net8.0 --verbosity quiet -p:OutDir=D:/DACN/KD_Restaurant/KD_Restaurant/Tests/PaymentChecks/.artifacts/menu-build/
& ./Tests/PaymentChecks/.runtime8/dotnet.exe ./Tests/PaymentChecks/.artifacts/menu-build/PaymentChecks.dll --http
& ./Tests/PaymentChecks/.runtime8/dotnet.exe ./Tests/PaymentChecks/.artifacts/menu-build/PaymentChecks.dll
./Tests/PaymentChecks/Run-SqlServerChecks.ps1 -Menu -TestAssembly '.artifacts/menu-build/PaymentChecks.dll'
```

## Giới hạn và vấn đề còn lại

- ParentId có thể treo sau xóa cha: hạn chế có sẵn, cần thống nhất nghiệp vụ riêng trước khi chặn xóa/đổi cha/thêm FK.
- Không kiểm chứng caller ngoài repository, schema/database triển khai thật, browser click/confirm hoặc bố cục responsive.
- Retry đã thử tuần tự cùng target; chưa kiểm thử các target trái nhau đồng thời, phiên bản dữ liệu hoặc mất mạng thật.
- Không truy cập database nhà hàng, chạy migration, gọi MoMo, commit/reset Git; không sửa các production module được yêu cầu giữ nguyên. Chỉ database giả của test có bảng FK giả; không thay schema ứng dụng.
