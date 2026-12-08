# Slider Delete/IsActive: POST, antiforgery và bảo toàn file ảnh

Ngày: 16/11/2026.

## Hiện trạng và caller

SliderController.Delete trước sửa nhận GET, Find/Remove/SaveChanges bản ghi và gán TempData Success; không có File.Delete, không xóa ảnh. IsActive trước sửa nhận GET, đảo IsActive rồi SaveChanges và TempData Success. Controller có Area Admin, role AdminManagerStaff và permission SliderManagement; giữ nguyên tất cả.

Caller production của cả hai tìm thấy tại Areas/Admin/Views/Slider/Index.cshtml: link /Admin/Slider/IsActive/{id} và /Admin/Slider/Delete/{id}. Không tìm thấy caller riêng trong Controller/Service/JavaScript. ViewComponent Slider chỉ đọc các slider active, sắp theo DisplayOrder, và Razor hiển thị ImagePath.

ImagePath là string bắt buộc, dài tối đa 150 trong model; ảnh Create/Edit được lưu ở Directory.GetCurrentDirectory()/wwwroot/assets/img/slider/<tên file upload>, đường dẫn web /assets/img/slider/<tên file>. Không đổi cách lưu này. Tên ảnh không được sinh duy nhất và dùng FileMode.Create nên có nguy cơ ảnh trùng tên bị ghi đè trong luồng upload hiện có; đây là phát hiện ngoài phạm vi Delete/IsActive, chưa sửa.

Login.cshtml dùng /assets/img/slider/slider1.jpg, Register.cshtml dùng slider2.jpg. Code không buộc ImagePath duy nhất, nên nhiều Slider hoặc module có thể dùng chung ảnh. Không có cơ chế đếm tham chiếu/quản lý sở hữu file được tìm thấy; không thể suy ra file thuộc riêng một Slider. Không xóa ảnh khi xóa bản ghi.

## Thay đổi production

Chỉ sửa:

- Areas/Admin/Controllers/SliderController.cs: thêm HttpPost và ValidateAntiForgeryToken cho Delete/IsActive. IsActive(int id, bool? isActive) bắt buộc target hợp lệ; thiếu hoặc binding sai trả 400; gán target thay vì đảo trạng thái. Giữ nguyên Delete, redirect Index và nội dung TempData.
- Areas/Admin/Views/Slider/Index.cshtml: hai caller đổi sang form POST có token; IsActive gửi hidden target đối nghịch trạng thái hiển thị. Giữ tên action, route /Admin/Slider/{action}/{id}, class nút, icon, nội dung nút và xác nhận xóa. Form dùng m-0/d-flex/flex-fill để giữ bố cục; không thêm JavaScript, nút hay luồng mới.

Không sửa Create/Edit, cách lưu ảnh, schema/model/migration hoặc module khác. Request IsActive cũ chỉ có id không còn hợp lệ. Request cùng target true/false có kết quả ổn định khi retry; không thêm cơ chế phiên bản chống hai target trái nhau ghi đè theo thứ tự đến.

## Bằng chứng HTTP/MVC

Test SliderChecks.RunHttpAsync dùng host Kestrel/MVC thật, controller/Razor thật, cookie authentication, permission filter và antiforgery thật; SQLite memory riêng, credential giả, không chạy Program/DbSeeder/appsettings. Route login giả chỉ ở test host; không kiểm thử mật khẩu trong nhóm Slider. URL, token, hidden target và confirm được đọc từ form render thật.

Snapshot scalar trước/sau gồm Slider, Menu, Category, MenuItem, Order, OrderDetail, Booking, review, thẻ, lịch sử điểm và ledger MoMo. Với Delete hợp lệ, snapshot kỳ vọng chỉ loại Slider đích. Permission được đổi chỉ trong DB giả của test.

| Trường hợp | Kết quả thực tế |
| --- | --- |
| 1. GET Delete | 405, snapshot và ảnh không đổi |
| 2. GET IsActive | 405, snapshot và ảnh không đổi |
| 3. POST thiếu token | Cả hai 400, dữ liệu/file không đổi |
| 4. POST token sai | Cả hai 400, dữ liệu/file không đổi |
| 5. POST hợp lệ | IsActive lưu đúng; Delete xóa đúng Slider đích; redirect /Admin/Slider |
| 6. Chưa đăng nhập | Cả hai POST bị chặn bằng redirect xác thực, snapshot không đổi |
| 7. Customer | Cả hai POST bị chặn bằng access-denied, snapshot không đổi |
| 8. Admin thiếu SliderManagement | Cả hai bị chặn dù có token hợp lệ; dữ liệu nghiệp vụ không đổi |
| 9. Target true/false | Cả hai được lưu đúng; thiếu hoặc sai định dạng trả 400 và không ghi |
| 10. Retry | Cùng false hai lần, cùng true hai lần; snapshot và ảnh giữ nguyên ở lần gửi lại |
| 11. Xóa nhầm/liên quan | Chỉ Slider đích biến mất; Slider khác và mọi scalar nghiệp vụ còn lại giống snapshot kỳ vọng |
| 12. File vật lý | Fixture PNG và các file đã tồn tại trong thư mục giữ nguyên nội dung SHA-256 và tồn tại sau Delete; đường dẫn ảnh ở Slider chia sẻ và MenuItem giả vẫn giữ nguyên |
| 13. Lỗi FK thực tế | Không áp dụng: EF model và SQL schema từ model không có FK đi/đến Slider. Không tạo FK giả cho nhóm Slider |
| 14. Giới hạn FK | Chưa kiểm tra schema production/legacy; không suy ra database triển khai có cùng constraint |

## Kiểm tra file vật lý

Fixture tạo PNG tên paymentchecks-slider-<GUID>.png bằng FileMode.CreateNew trong thư mục thật wwwroot/assets/img/slider; không ghi đè ảnh có sẵn. Hai Slider giả và một MenuItem giả cùng trỏ tới file đó. Fixture chụp SHA-256 của các file trực tiếp trong thư mục, bao gồm PNG thử nghiệm, rồi so sánh sau các request và Delete.

Đã kiểm chứng PNG tồn tại, byte hash không đổi sau Delete và các tham chiếu chia sẻ còn nguyên. Đây là kiểm tra filesystem thật, không chỉ assertion ImagePath hoặc giả lập file service. Fixture chỉ xóa PNG tên duy nhất của chính nó trong Dispose sau khi xác minh; ảnh có sẵn không bị ghi/xóa. Kiểm tra cuối cùng: không còn file paymentchecks-slider-*.png. Không kiểm tra toàn bộ thư mục con, metadata mtime, browser load ảnh hoặc các filesystem ngoài workspace.

## SQL Server LocalDB

SliderChecks.RunSqlAsync chạy sau HTTP để hai fixture file không ảnh hưởng nhau. Instance LocalDB ngẫu nhiên riêng, SQL Server 15.0.4382.1, database từ EF model thật; không đọc cấu hình nhà hàng.

**8 assertion đạt:** metadata EF không FK; sys.foreign_keys xác nhận không FK; true/false lưu đúng; retry cả hai ổn định; Delete chỉ xóa bản ghi chọn; PNG dùng chung và đường dẫn của Slider còn lại giữ nguyên. Nhóm này gọi trực tiếp action/DbContext, không chạy filter HTTP; filter đã kiểm tra riêng phía trên. TempData của controller được cung cấp bằng test provider.

Database được drop và instance stop/delete sau chạy; PNG của SQL fixture cũng được dọn. Không chạy migration, không khởi động ứng dụng production.

## Build và regression

- SDK thực tế: 10.0.103; ứng dụng/test target net8.0. Không tuyên bố dùng SDK 8.
- Runtime test thực tế: .NET 8.0.25.
- Build ứng dụng: thành công, 0 warning/0 error.
- Build test: thành công, 0 error; 1 NU1900 vì không truy cập được nguồn advisory NuGet, không coi là lỗi build hay bằng chứng dependency an toàn.
- Output riêng Tests/PaymentChecks/.artifacts/slider-build.
- 39/39 offline đạt; toàn bộ HTTP suite đạt: 12 thanh toán, 24 Logout, 29 assertion CurrentOrder/CheckIn, các nhóm MenuItem và Menu, cùng nhóm Slider mới. Không xóa/viết lại assertion cũ.
- SQL LocalDB của Slider đạt; không tuyên bố đã chạy lại các nhóm SQL riêng của nhiệm vụ trước.

## Git và phạm vi

Đã kiểm tra git status --short, git diff, git diff --stat trước/sau. Production chỉ đổi hai file Slider nêu trên. Test thêm SliderChecks.cs, cập nhật WebChecks.cs, Program.cs trong test, SqlServerChecks.cs và Run-SqlServerChecks.ps1 để thêm --slider/-Slider; thêm báo cáo này. Giữ các thay đổi cũ, không reset/checkout/commit.

Diff-check source/test phạm vi sửa sạch. Diff-check toàn workspace còn whitespace ở obj/Debug/net8.0/KD_Restaurant.GeneratedMSBuildEditorConfig.editorconfig:155; không sửa bin/obj để làm sạch. Không còn fixture PNG sau test.

## Chạy lại

Từ thư mục gốc, cần runtime .runtime8 và SQL LocalDB có sẵn. Chạy tuần tự HTTP và SQL vì fixture xác minh ảnh trong cùng thư mục:

```powershell
dotnet build Tests/PaymentChecks/PaymentChecks.csproj --no-restore --framework net8.0 --verbosity quiet -p:OutDir=D:/DACN/KD_Restaurant/KD_Restaurant/Tests/PaymentChecks/.artifacts/slider-build/
& ./Tests/PaymentChecks/.runtime8/dotnet.exe ./Tests/PaymentChecks/.artifacts/slider-build/PaymentChecks.dll --http
& ./Tests/PaymentChecks/.runtime8/dotnet.exe ./Tests/PaymentChecks/.artifacts/slider-build/PaymentChecks.dll
./Tests/PaymentChecks/Run-SqlServerChecks.ps1 -Slider -TestAssembly '.artifacts/slider-build/PaymentChecks.dll'
```

## Giới hạn/rủi ro còn lại

Chưa kiểm thử browser click/confirm, bố cục responsive, database production/legacy, mất mạng thật hay target trái nhau đồng thời. Upload trùng tên và file tồn dư sau xóa là hành vi/rủi ro hiện có; không tự sửa hoặc thêm xóa file. Không kiểm thử lại Create/Edit upload ngoài phạm vi.

Không truy cập database nhà hàng, chạy migration, gọi MoMo thật hoặc sửa module production ngoài Slider. Bằng chứng filesystem giới hạn ở ảnh fixture và các file trực tiếp trong thư mục được chụp hash; không dùng nó để khẳng định mọi file trong hệ thống không bị tác động.
