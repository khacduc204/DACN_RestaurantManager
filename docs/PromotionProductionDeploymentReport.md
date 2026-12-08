# KD_Restaurant — cài đặt, chạy và vận hành Production

## Môi trường và cấu hình

- ASP.NET Core MVC, .NET 8 SDK, EF Core 9.0.5; SQL Server 2022 Express.
- Source: `D:\DACN\KD_Restaurant\KD_Restaurant`.
- Database hiện hữu: `KHACDUC204\SQLEXPRESS / KD_Restaurant`, Windows Authentication.
- Cấu hình: `appsettings.json`, `appsettings.Production.json`, `appsettings.BranchAccess.json`; không đưa secret/khóa MoMo vào tài liệu hoặc source công khai.
- `Program.cs` bắt buộc nạp BranchAccess. Super Admin chỉ IdUser 11; phạm vi nhân viên lấy từ `tblUserBranch`, không từ `BranchesByUser` trong cấu hình mẫu cũ.
- Máy chạy ứng dụng phải có quyền truy cập SQL Server và database đã được chuẩn bị đúng schema. Source migration và history của database hiện hữu chưa đồng bộ hoàn toàn; không replay migration cũ để cài đặt lên database này.

## Build và publish

Chạy tại thư mục source:

```powershell
dotnet restore KD_Restaurant.csproj
dotnet build KD_Restaurant.csproj -c Release --no-restore
dotnet publish KD_Restaurant.csproj -c Release --no-restore -o bin/ProductionPublish/Current
```

Build/publish không khởi động ứng dụng hoặc cập nhật database. Chọn thư mục publish mới khi đang có ứng dụng chạy; không ghi đè gói đang phục vụ.

## Chạy ứng dụng

Kiểm tra cổng trước khi chạy:

```powershell
Get-NetTCPConnection -State Listen -LocalPort 5123 -ErrorAction SilentlyContinue |
    Select-Object LocalAddress, LocalPort, OwningProcess
```

Nếu đang có ứng dụng, dừng đúng terminal/debug session/site sau khi chọn thời điểm phù hợp; không kill mọi process dotnet hoặc dùng PID lịch sử.

Ví dụ chạy gói vừa publish bằng terminal do người vận hành sở hữu:

```powershell
$package = (Resolve-Path 'bin/ProductionPublish/Current').Path
$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:DOTNET_ENVIRONMENT = 'Production'
dotnet "$package/KD_Restaurant.dll" --urls http://localhost:5123 --environment Production --contentRoot "$package" --DatabaseMaintenance:RunSeederOnStartup=false --PaymentDemo:Enabled=false --MomoPayment:NewPaymentsEnabled=false --LaunchBrowserOnStartup=false
```

Giữ ba cờ bảo vệ giống môi trường hiện tại: Seeder tắt, PaymentDemo tắt, không nhận giao dịch MoMo mới. Callback/IPN và xử lý biên nhận lịch sử vẫn được giữ. Không tự đổi cấu hình phương thức thanh toán để chạy demo.

Bản đã triển khai ngày 29/11/2026 nằm tại `bin/ProductionPublish/20261129_StatisticsHourlyFix`. Bằng chứng khởi động và vị trí log trong [StatisticsHourlyFixProductionActivation.json](StatisticsHourlyFixProductionActivation.json). Đây là process chạy trực tiếp, chưa có cấu hình tự khởi động như Windows Service/IIS; PID có thể thay đổi.

## Kiểm tra sau khởi động

1. Log có `Hosting environment: Production`, đúng content root và listener 5123; không có lỗi startup/SQL/Razor.
2. Mở `/Account/Login`, đăng nhập bằng tài khoản của người dùng, không chia sẻ mật khẩu.
3. Mở `/Admin`, kiểm tra báo cáo Hôm nay; thử bộ lọc chi nhánh theo quyền.
4. Mở `/Admin/Bookings`, `/Admin/Promotion`; trang thanh toán chỉ dùng Order thuộc phạm vi được cấp. Không tạo giao dịch thật chỉ để smoke test.
5. Đối chiếu [UserBranchPermissionMatrix.md](UserBranchPermissionMatrix.md) với cấu hình/quyền server hiện hành. Menu không thay thế kiểm tra quyền phía server.

Build và SELECT smoke không đồng nghĩa đã nghiệm thu trình duyệt bằng phiên đăng nhập thật.

## Schema, SQL và phục hồi

Giữ nguyên toàn bộ script trong `sql/` và `audit/order-original-price-migration.sql` để triển khai được duyệt hoặc đối chiếu schema. File có tên Review/Proposal không có nghĩa được tự động thực thi lại.

Các script quan trọng:

- `sql/KD_Restaurant_MinimalPromotion_Review.sql`: schema khuyến mãi nền, MoMo và cột bổ sung theo phạm vi đã triển khai.
- `sql/KD_Restaurant_PromotionFullQuota_FinalReview.sql`: quota đầy đủ và PromotionUsage đã triển khai; SHA-256 đã duyệt `F6ADC7FC5E779C9BAA06E8CA4D9DA46346FB0FC681BAD128592BF9765B585140`.
- `sql/KD_Restaurant_UserBranch_Proposal.sql`, `sql/KD_Restaurant_BookingCancellation_Review.sql`: đối chiếu schema các bảng đã triển khai.
- Các script PromotionPerCustomerUsage/AddPromotionManagement/original-price còn giữ để đối chiếu phiên bản, không chạy chồng lên schema hiện tại.
- **Không chạy các script DemoTender/DemoTendersAndMethodAudit trên database thật.** Chúng được giữ để đối chiếu môi trường test.

Bằng chứng schema Promotion: [PromotionProductionSchemaDeployment.json](PromotionProductionSchemaDeployment.json). Bằng chứng UserBranch/BookingCancellation và snapshot metadata trước triển khai được giữ dưới dạng JSON. Không sửa `__EFMigrationsHistory` để che schema drift; không tự chạy Update-Database, Migrate, EnsureCreated hoặc Seeder.

Bằng chứng full COPY_ONLY/CHECKSUM và VERIFYONLY trước triển khai khuyến mãi: [ProductionDeploymentBackup.json](ProductionDeploymentBackup.json); file này chứa đường dẫn backup, không phải bản backup. Backup thật nằm ngoài `docs`, không di chuyển/xóa/ghi đè. Bản backup trước triển khai không chứa thay đổi sau thời điểm tạo; phục hồi cần kế hoạch riêng và xác minh đúng đích, không restore đè tự động.

`deployment/` và các PowerShell trong `sql/` được giữ để đối chiếu quy trình/guard. Helper Activate chứa đường dẫn, hash hoặc PID của từng lượt đã chạy; **không replay nguyên trạng**. Không chạy helper triển khai/backup chỉ để kiểm tra tài liệu.

## Lưu ý dữ liệu vận hành

- Order 3043 / Booking 3053 đã hủy theo ngoại lệ được phê duyệt. Payment 1 vẫn Pending; OrderDetail/snapshot tiền/điểm giữ nguyên. Bằng chứng trước/sau: `Order3043ExceptionBefore.json`, `Order3043ExceptionAfter.json`. File Before còn là guard chống replay trong runner thao tác; không xóa khi runner còn tồn tại.
- Order 4043 / Payment 2 còn Pending theo lần kiểm tra trước; không dùng để thử thu tiền/hủy hoặc tự đặt kết quả giao dịch. Trạng thái có thể đổi nếu nhận bằng chứng thật sau đó.
- Biên nhận thật đến sau khi Order đã Void/Booking đóng được cơ chế settlement giữ ở NeedsReview, không tự mở lại đơn hoặc ghi nhận Paid.
- `security.configuration.example.json` là mẫu lịch sử chưa được xác nhận phù hợp mọi trường cấu hình hiện hành; không chép đè appsettings thực tế.

## Tài liệu thiết kế còn giữ

- [BookingUiDesignSystem.md](BookingUiDesignSystem.md): quy ước giao diện Booking và tài nguyên CSS dùng chung.
- [UserBranchPermissionMatrix.md](UserBranchPermissionMatrix.md): vai trò, quyền thao tác và phạm vi dữ liệu; khi khác nhau phải đối chiếu catalog/source hiện hành.
- [Thiết kế nhiều Order trên Booking](audit/bo-02-4-multi-order-design.md): hồ sơ các quyết định thiết kế được phê duyệt, không phải bằng chứng mọi đề xuất kỹ thuật đã triển khai. Không dùng kế hoạch lịch sử để tự bật nghiệp vụ hoặc chạy SQL.
