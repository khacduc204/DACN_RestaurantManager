# KD Restaurant

Đồ án quản lý chuỗi nhà hàng Hàn Quốc dùng ASP.NET Core MVC, .NET 8, EF Core SQL Server, Razor và JavaScript. Giao diện khách hàng hỗ trợ tiếng Việt, tiếng Anh và chế độ sáng/tối.

## Chạy trên máy phát triển

1. Cài SDK hỗ trợ .NET 8, ASP.NET Core Runtime 8 và SQL Server. Chạy lệnh tại thư mục chứa `KD_Restaurant.csproj`.
2. Làm theo [hướng dẫn cấu hình](CONFIGURATION.md). Sao chép các tệp mẫu sang cấu hình cục bộ nếu chưa có. Giữ bí mật trong User Secrets hoặc biến môi trường.
3. Chuẩn bị bản phục hồi SQL đã xác minh, có quyền sử dụng và phù hợp với schema hiện hành. Đối chiếu đích SQL và tài khoản quản trị được phê duyệt trong `appsettings.BranchAccess.json` với `Program.cs`. Dừng nếu không khớp. Lịch sử migration chưa phản ánh toàn bộ schema. Không tự chạy migration, Seeder hay toàn bộ script trong `docs/sql`.
4. Giữ dịch vụ gửi thư, thanh toán và AI ở trạng thái tắt cho đến khi cấu hình và môi trường thử nghiệm được xác minh.

```powershell
dotnet restore KD_Restaurant.csproj
dotnet build KD_Restaurant.csproj -c Release --no-restore
dotnet run --project KD_Restaurant.csproj -c Release --no-build
```

## Kiểm tra sau khi khởi động

- Tại `/Menu`, kiểm tra món lẻ, Combo, đánh giá và tìm kiếm. Tại `/Cart`, kiểm tra đặt bàn, đặt kèm món và giao hàng.
- Kiểm tra lịch sử tại `/Reservations` và `/Delivery` bằng tài khoản thử nghiệm đúng chủ đơn. Khu vực quản trị yêu cầu quyền và chi nhánh phù hợp.
- Ảnh món trong `wwwroot/assets/img/menu` và ảnh Combo trong `wwwroot/uploads/combos` cần đi kèm dữ liệu danh mục. Avatar và dữ liệu cá nhân được quản lý riêng.
- Các chương trình trong `Tests` có nhiều chế độ. Chỉ chạy kiểm thử ghi dữ liệu trên fixture cô lập. Không trỏ tác vụ kiểm thử vào cơ sở dữ liệu vận hành.

## Trước khi triển khai

Xác minh HTTPS, tên miền, kho khóa Data Protection, quyền ghi uploads, sao lưu và phương án phục hồi. Rà lại quyền quản trị theo đích SQL, URL Return/IPN và nguồn cấu hình bí mật. Không bật SandboxDemo trên Production. Không đưa bản sao SQL, lịch sử chứa thông tin xác thực hay ảnh cá nhân lên Git.
