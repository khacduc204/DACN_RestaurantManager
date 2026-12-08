# Cấu hình sau khi clone

Các file `appsettings.json`, `appsettings.Development.json` và
`appsettings.Production.json` là cấu hình riêng trên máy, không đưa lên Git.
Cấu hình local đang có được giữ nguyên.

1. Sao chép `appsettings.example.json` thành `appsettings.json`.
2. Khi chạy Development, sao chép `appsettings.Development.example.json`
   thành `appsettings.Development.json`.
3. Điều chỉnh `ConnectionStrings:DefaultConnection` theo SQL Server đã cài.
   Build không tạo database; không tự chạy Seeder/migration.
4. Nhập credentials bằng .NET User Secrets hoặc biến môi trường. Dự án đã có
   `UserSecretsId`; dùng **Manage User Secrets** trong IDE để nhập trực tiếp.
   Các key gồm `Smtp:Password`, `MomoPayment:AccessKey`,
   `MomoPayment:SecretKey`, `Vnpay:Sandbox:HashSecret`, `Gemini:ApiKey`
   theo Options hiện có. Không đưa giá trị vào source hoặc câu lệnh lưu history.
5. Cấu hình mẫu tắt Seeder, Email Worker và tích hợp ngoài. Chỉ bật khi database,
   credentials và môi trường đã được xác minh. Không dùng Sandbox credentials
   cho Production.

Giữ `appsettings.BranchAccess.json` và hướng dẫn triển khai/phân quyền hiện có.
Không push lịch sử repository trước khi xử lý các credentials đã xuất hiện
trong commit cũ; xóa khỏi working tree không xóa chúng khỏi Git history.
