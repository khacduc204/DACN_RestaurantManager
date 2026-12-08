# Kiểm thử bảo toàn phân quyền khi seed

Ngày: 15/11/2026.

## Nguyên nhân và thay đổi

Program.cs:85 gọi DbSeeder.SeedAsync khi khởi động. DefaultRoles khai báo bốn role; DefaultRolePermissions khai báo giá trị quyền mặc định. PermissionKeys.All có 14 key; không có entity/bảng Permission độc lập. tblRolePermission lưu trực tiếp PermissionKey.

EnsureRolePermissionsAsync trước bản sửa gán lại IsAllowed cho cả bản ghi tồn tại. Test gọi entry point SeedAsync thật đã tái hiện lỗi: test database mới đạt, test đảo các giá trị true/false thất bại. Sau bản sửa, chỉ tạo cặp còn thiếu; bản ghi tồn tại không bị gán lại. Thay đổi production duy nhất là bỏ bốn dòng nhánh else trong Data/DbSeeder.cs. Không đổi danh sách mặc định hoặc controller quản trị.

- Database mới: tạo đủ Admin, Manager, Staff, Customer và 56 quan hệ. Admin có 14 quyền; Manager 11; Staff 6; Customer 0 quyền được phép, đúng chính sách hiện có.
- Database có dữ liệu: role có cùng tên được giữ nguyên; chỉ thêm role thiếu. Với từng role, chỉ thêm key còn thiếu, áp dụng cấu hình mặc định hiện có. Role ngoài cấu hình nhận false cho các key mới, như trước. Key tùy chỉnh ngoài catalog không bị xóa.
- RoleController.Edit vẫn là nơi cho phép quản trị viên thay đổi IsAllowed có chủ đích; filter PermissionAuthorizationFilter đọc quyền đã lưu. Không sửa các thành phần này.
- Khóa chính (IdRole, PermissionKey) có trong KDContext, migration AddRolePermissions và SQL bootstrap. SQL Server đã thực sự từ chối insert trùng trong test. RoleName không có unique index riêng trong model/bootstrap; logic kiểm tra tên trước khi thêm và cấp ID bằng max+1 không bảo đảm nhiều Seeder chạy đồng thời. Không thay constraint/migration trong nhiệm vụ này.

## Kiểm thử thực thi

Test mới gọi trực tiếp DbSeeder.SeedAsync qua DI, bao gồm SQL bootstrap, seed role, permission và các bước sẵn có; không dùng helper thay thế logic. Database được tạo từ EF model thật trên instance LocalDB ngẫu nhiên riêng. Không đọc appsettings hoặc khởi động Program.

| Test | Bằng chứng/kết quả |
| --- | --- |
| 1. Database mới | Đạt: đúng bốn tên role, đủ 14 key cho mỗi role, so sánh từng giá trị với ma trận mặc định độc lập |
| 2. Bảo toàn tùy chỉnh | Đạt: đảo mọi IsAllowed, giữ nguyên tất cả sau seed; giữ quyền và role tùy chỉnh; role ngoài cấu hình chỉ được thêm key thiếu với false |
| 3. Chạy lặp | Đạt: ba lần liên tiếp không đổi giá trị hoặc số role/user/quan hệ quyền |
| 4. Permission mới | Đạt: chỉ trên database giả, loại Dashboard để mô phỏng key mới chưa tồn tại rồi seed lại; thêm đủ quan hệ đúng mặc định, giữ toàn bộ quyền cũ. Kiểm tra thêm trường hợp một cặp role/key thiếu |
| 5. Role mới | Đạt: chỉ trên database giả, loại Staff chưa có user tham chiếu rồi seed lại; khôi phục role/quyền, giữ ID/tên/mô tả role còn lại và quyền tùy chỉnh |
| 6. Dữ liệu trùng | Đạt: seed tiếp giữ nguyên số quan hệ, không trùng tên role; SQL INSERT trùng khóa kép bị từ chối với mã 2601/2627 và không thêm dòng |

Trước sửa: test 1 đạt, test 2 thất bại đúng lỗi bảo toàn. Sau sửa: **6/6 đạt** trên SQL Server LocalDB 15.0.4382.1, runtime thực tế **.NET 8.0.25**. Database và instance thử nghiệm được dọn ở cả hai lần chạy.

Regression sau sửa trên cùng runtime: **39/39 offline**, **12/12 HTTP ban đầu**, **24/24 HTTP vòng đời Logout** đều đạt. Không sửa assertion cũ.

## Build và Git

- Target ứng dụng và test: net8.0.
- Build mặc định bị file ứng dụng đang chạy khóa (MSB3021/MSB3027); không dừng tiến trình đó.
- Build ứng dụng với OutDir riêng: thành công, 0 warning/0 error.
- Build project test với OutDir riêng: thành công, 0 error, 1 NU1900 vì không lấy được thông tin advisory NuGet.
- Đã kiểm tra git diff, git status --short, git diff --stat. Workspace có sẵn thay đổi từ các nhiệm vụ trước; không reset/chỉnh chúng.
- git diff --check cho Data/DbSeeder.cs và Tests/PaymentChecks sạch. Toàn workspace còn trailing whitespace trong obj/Debug/net8.0/KD_Restaurant.GeneratedMSBuildEditorConfig.editorconfig:155. Không sửa bin/obj để làm sạch diff.

File của nhiệm vụ: Data/DbSeeder.cs; Tests/PaymentChecks/SeederChecks.cs, Program.cs, SqlServerChecks.cs, Run-SqlServerChecks.ps1 và báo cáo này. Program.cs của ứng dụng không bị sửa trong nhiệm vụ này.

## Chạy lại

Từ thư mục gốc (cần LocalDB và runtime .runtime8 đã chuẩn bị; script tạo/ghi/dọn database thử nghiệm):

```powershell
dotnet build Tests/PaymentChecks/PaymentChecks.csproj --no-restore --framework net8.0 --verbosity quiet -p:OutDir=D:/DACN/KD_Restaurant/KD_Restaurant/Tests/PaymentChecks/.artifacts/seeder-build/
./Tests/PaymentChecks/Run-SqlServerChecks.ps1 -Seeder -TestAssembly '.artifacts/seeder-build/PaymentChecks.dll'
```

## Giới hạn

Không xác nhận nhiều instance Seeder chạy đồng thời; khóa kép ngăn lưu trùng quan hệ nhưng không bảo đảm mọi lời gọi cạnh tranh đều thành công. Chưa kiểm thử seed đồng thời với RoleController.Edit, mất kết nối giữa các bước hoặc toàn bộ schema legacy. Không tự khôi phục được quyền từng bị bản cũ ghi đè; cần dữ liệu lịch sử đáng tin cậy nếu muốn phục hồi.

Không chạy Seeder trên database nhà hàng, không chạy migration, không đổi chính sách quyền, nghiệp vụ Login/Register, Checkout/Booking/Order/MoMo, Session/OrderAccess hoặc giao diện. Chỉ dữ liệu giả trong database thử nghiệm bị thay đổi; không báo cáo credential khởi tạo.
