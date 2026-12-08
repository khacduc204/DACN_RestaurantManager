# Kết quả kiểm thử thanh toán

Ngày kiểm thử: 15/11/2026. Phạm vi: bản sửa MoMo hiện có; không sửa implementation trong đợt kiểm thử này.

## Kết quả thực thi

| Kiểm tra | Kết quả | Phạm vi bằng chứng |
| --- | --- | --- |
| Build ứng dụng, `--no-restore` | Đạt, 0 warning, 0 error | Target net8.0 |
| Build PaymentChecks, `--no-restore` | Đạt, 0 error; 1 NU1900 | Không truy xuất được nguồn advisory NuGet; chưa kết luận dependency an toàn |
| Regression offline | 39/39 đạt | Runtime thực tế .NET 8.0.25; SQLite trong bộ nhớ, gateway giả |
| HTTP/MVC | 12/12 đạt | Kestrel loopback, controller/Razor thật, cookie/session/antiforgery thật; SQLite và gateway giả |
| SQL Server | 4/4 đạt ở lần chạy sau khi bổ sung retry cho test driver | LocalDB SQL Server 2019; DbContext độc lập, model EF thật, callback service thật |
| Trình duyệt | Phát hiện 2 lỗi checkout | Edge headless: desktop 1280x900, mobile 390x844 |

39 regression checks bao gồm chữ ký thiếu/sai, trường bắt buộc, snapshot không khớp, callback lặp/đồng thời, Return chỉ đọc, chống quay lui trạng thái, thanh toán tại quầy/toàn phần điểm/một phần điểm, bảo vệ quyền sở hữu, không chiếm hồ sơ qua điện thoại, query và receipt cần đối soát. Bộ test dùng vector HMAC độc lập; đây không phải xác nhận giao dịch thực từ MoMo.

HTTP checks xác minh khách không có session tạo đơn bị từ chối, đổi ID không vượt quyền, POST thiếu antiforgery bị chặn, Customer không truy cập trang admin, admin đối soát qua form và gateway giả, IPN thiếu dữ liệu bị từ chối. Test host không chạy Program/DbSeeder; tuyến đăng nhập giả chỉ tồn tại trong test host.

## Concurrency SQL Server

1. Tạo model EF thật trong database thử nghiệm mới thành công.
2. Hai callback cùng đơn: chỉ một lần ghi điểm.
3. Callback lặp: giữ nguyên PaymentTime.
4. Hai đơn cùng thẻ, mỗi đơn cần 80 điểm trong khi số dư 110: chỉ một đơn áp dụng được; số dư cuối 32 sau cộng 2 điểm, đơn còn lại giữ receipt NeedsReview; không mất bằng chứng tiền đã nhận.

**Có quan sát được deadlock 1205.** Lần chạy đầu dừng ở tình huống hai đơn cùng thẻ vì test driver chỉ bắt SqlException trực tiếp, trong khi EF bọc lỗi trong các exception khác. Sau khi sửa riêng test driver để nhận diện lỗi lồng nhau và gửi lại callback bằng DbContext mới, lần chạy sau hoàn tất 4 kiểm tra. Việc gửi lại mô phỏng gateway retry, không phải retry tự động của production service. Không dùng kết quả này để kết luận không có deadlock hoặc đã kiểm chứng HTTP 503 trong chính tình huống deadlock.

## Lỗi giao diện tìm thấy

| Mức độ | Vị trí | Hiện tượng và bằng chứng | Đề xuất |
| --- | --- | --- | --- |
| P2 | Views/Cart/Checkout.cshtml:291, :297 | Razor hiển thị nguyên văn `?? "Chưa nhận bàn"` và `?? "Khách lẻ"`; ảnh checkout-desktop.png | Đặt toàn bộ biểu thức null-coalescing trong `@(...)`, kiểm tra cả dữ liệu có giá trị và null |
| P2 | Views/Cart/Checkout.cshtml và layout/CSS dùng chung | Ở viewport 390x844, tiêu đề, mô tả và một số nhãn bị cắt/tràn ngang; ảnh checkout-mobile.png | Kiểm tra chiều rộng container/layout và breakpoint bằng DevTools; chưa xác định nguyên nhân CSS duy nhất |

Ảnh tại `.artifacts/checkout-desktop.png`, `.artifacts/checkout-mobile.png`, `.artifacts/reconcile-desktop.png`. Trang admin đối soát hiển thị được ở desktop. Browser bị chặn mạng ngoài; chưa kiểm tra đủ ảnh hưởng của font/CDN và chưa kiểm tra tương tác mobile toàn trang.

## Giới hạn và an toàn

- Không gọi API MoMo thật, không đọc cấu hình production trong test host, không truy cập database nhà hàng, không chạy migration.
- SQL test có tạo/ghi/xóa **database thử nghiệm riêng** trên instance LocalDB mang tên ngẫu nhiên `KD_PaymentChecks_<id>`. Database đã được drop, instance được stop/delete khi kết thúc. Không dùng instance mặc định hoặc SQLEXPRESS của ứng dụng.
- Runtime ASP.NET Core/.NET 8.0.25 được chuẩn bị riêng dưới `.runtime8`; không thay runtime hệ thống. Kết quả xác nhận runtime của test host, chưa xác nhận triển khai production.
- SQL test dùng EnsureCreated từ model, không chạy Up/Down migration. Chưa xác minh migration trên bản sao database cũ.
- Chưa kiểm thử timeout sau commit, mất mạng thực, tải kéo dài, callback đồng thời với sửa/hủy đơn ở mọi tình huống, hoặc retry từ cổng MoMo thật.
- Chưa đủ bằng chứng để nghiệm thu toàn bộ hệ thống/triển khai production. Cần xử lý responsive checkout, kiểm chứng chính sách retry IPN và diễn tập migration trên database staging được phê duyệt.

## File kiểm thử bổ sung

- Program.cs: in runtime thực tế, chọn chế độ offline/HTTP/SQL/UI host.
- WebChecks.cs: host MVC cô lập và 12 HTTP checks.
- SqlServerChecks.cs: 4 SQL checks và mô phỏng gửi lại khi lỗi khóa.
- Prepare-Runtime8.ps1: chuẩn bị runtime cục bộ từ nguồn Microsoft, kiểm tra SHA512.
- Run-SqlServerChecks.ps1: tạo/dọn instance LocalDB thử nghiệm có tên riêng.
- .gitignore: bỏ qua runtime và ảnh/log/database artifact.

Không chỉnh sửa code nghiệp vụ để làm cho kiểm thử đạt.
