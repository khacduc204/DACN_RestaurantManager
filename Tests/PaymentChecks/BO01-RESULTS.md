# BO-01 — Validation số lượng, tính tiền và giá khuyến mãi

Đã kiểm tra trên mã nguồn cuối của đợt sửa này. Phạm vi là BO-01; không kết luận BO-02 đến BO-14 đã được khắc phục.

Đã đọc `AGENTS.md` (file hiện rỗng), bốn Skill được yêu cầu và `docs/audit/booking-order-checkin-audit.md`. Không gọi database nhà hàng hoặc API MoMo thật.

**Nguyên nhân và mức độ**

BO-01 là rủi ro P1 đối với tính toàn vẹn tiền và dữ liệu đơn: các endpoint Cart chưa bảo vệ đầy đủ đầu vào, Session được tin khi tạo đơn, phép nhân/cộng `int` có thể tràn trước khi ghi vào SQL Server. `PlaceOrder` có nhiều lần `SaveChangesAsync` nhưng trước đó chưa có transaction bao trùm. Một số đường chọn giá dùng `PriceSale ?? Price`, khiến khuyến mãi bằng 0 bị chọn thành giá bán bằng 0.

**Quy tắc đã triển khai**

- `Quantity > 0`, kiểm tra tại server, gồm lỗi model binding vượt `int`. Không đặt trần số món theo suy đoán kinh doanh.
- `ReadValidCart` kiểm tra toàn bộ Session trước thao tác thêm/cập nhật/tạo đơn; JSON hỏng, dòng null, ID không hợp lệ, lượng không dương, tiền âm, tràn dòng/tổng bị từ chối. `PlaceOrder` còn kiểm tra các mã món tồn tại trước mọi lần ghi nghiệp vụ.
- `OrderMoney.Product` chuyển sang `long` trước phép nhân; `Sum` cộng bằng `long`, kiểm tra từng bước. Giá trị ghi vào các cột tiền `int` phải nằm trong `0..2.147.483.647`. Phép cộng số lượng cũng chuyển sang `long` trước khi kiểm tra.
- Chọn **giá catalog**: `PriceSale > 0` dùng `PriceSale`; bằng 0 hoặc null dùng `Price`. Không yêu cầu giá khuyến mãi phải thấp hơn giá gốc mới được sử dụng.
- Giữ thời điểm chốt giá: Cart chốt khi thêm dòng mới; `PlaceOrder` chuyển giá đó sang detail; Admin thêm món chốt tại thời điểm thêm; cập nhật số lượng dùng giá snapshot đã lưu. Không định giá lại theo catalog mới khi cập nhật hoặc đặt đơn.
- `tblOrder_detail.PriceSale` là giá đã chọn lưu vào snapshot, không còn là trường khuyến mãi của catalog. Snapshot đã tồn tại, kể cả bằng 0, được giữ nguyên. Không tự backfill dữ liệu lịch sử hoặc Session đã chốt giá bằng 0 từ trước đợt sửa.
- `UpdateOrderItem` không dùng lượng 0 làm lệnh xóa nữa. Caller hiện tại gửi `Remove=true, Quantity=1`; vẫn giữ nút xóa và xác nhận hiện có. Lệnh cập nhật thông thường với lượng 0/âm bị từ chối.
- Lỗi quantity Admin giữ kiểu phản hồi hiện có `success=false`; lỗi phạm vi tiền trả HTTP 400. Không chỉ dựa vào HTTP status để xác nhận test đạt.

**Tính nguyên tử và thanh toán**

`PlaceOrder` kiểm tra Cart trước khi tạo Customer/Booking/Order. Transaction bao trùm các lần lưu Customer, Booking, Order và toàn bộ detail. Chỉ cấp quyền Session và xóa Cart sau commit; không gọi HTTP/email trong transaction. SQL test chèn lỗi bằng `SaveChangesInterceptor` tại lần lưu detail cuối cùng, sau các lần ghi trung gian: database được rollback về snapshot trước request, Cart giữ nguyên. Lỗi lưu database ngoài validation vẫn có thể trả lỗi server như trước; test không khẳng định đã có giao diện xử lý lỗi database thân thiện.

Admin Add/Update dùng transaction `Serializable` để đọc tập detail, kiểm tra tổng và lưu trong cùng transaction. Không bổ sung quy tắc vòng đời đơn hay đồng bộ lại header tiền ở đây; các vấn đề đó thuộc BO-02/03. Chưa kiểm thử tải đồng thời/deadlock cho hai endpoint này.

`ConfirmPayment`, `CompleteOrder` và áp dụng biên nhận MoMo kiểm tra phạm vi tiền trước các thay đổi tài chính. IPN có chữ ký hợp lệ nhưng gặp dữ liệu tiền lịch sử không hợp lệ giữ biên nhận `NeedsReview`, không xác nhận đơn hoặc cộng điểm. Không thay đổi HMAC, callback contract, quy tắc xác thực, tỷ lệ tích/đổi điểm hay thứ tự xử lý biên nhận. Việc kiểm tra không áp đặt thêm quy tắc header phải bằng tổng detail của BO-03.

Dashboard chuyển phép nhân, SQL SUM và DTO báo cáo sang `long` để nhiều đơn hợp lệ không làm tổng báo cáo tràn `int`; không thay đổi cột database hoặc tiêu chí chọn đơn tính doanh thu.

**File production của đợt BO-01**

| File | Thay đổi |
| --- | --- |
| `Utilities/OrderMoney.cs` (mới) | Giá catalog/snapshot, lượng dương, nhân/cộng có giới hạn, payable |
| `Controllers/CartController.cs` | Validation đầu vào/Session, chọn giá, transaction PlaceOrder, bảo vệ phép tính trước ConfirmPayment |
| `Areas/Admin/Controllers/BookingsController.cs` | Add/Update kiểm tra lượng và tổng trước ghi; CompleteOrder và các projection dùng phép tính an toàn; giữ CheckIn hiện có |
| `ViewModels/BookingManagementViewModel.cs` | Quantity tối thiểu 1; thêm `Remove` cho request cập nhật món |
| `Services/MembershipService.cs` | Chống tràn phép đổi điểm thành tiền, giữ tỷ lệ hiện tại |
| `Services/MomoSettlementService.cs` | Kiểm tra phạm vi tiền trước áp dụng thanh toán; chuyển dữ liệu không hợp lệ sang cơ chế review hiện có |
| `Models/tblOrder.cs` | Chỉ thay phép tính thuộc tính `PayableAmount` không mapped |
| `Utilities/OrderSummaryHelper.cs` | Fallback tính dòng/tổng an toàn, dùng đúng snapshot |
| `Areas/Admin/Controllers/HomeController.cs`, `ViewModels/AdminDashboardViewModel.cs` | Phép tổng hợp báo cáo dùng long |
| `Views/Cart/Index.cshtml`, `Views/Cart/Checkout.cshtml` | Phép tính hiển thị an toàn; báo Cart không hợp lệ |
| `Views/Menu/Index.cshtml`, `Views/Menu/Details.cshtml`, `Views/Home/Menu.cshtml`, `Views/Shared/Components/MenuItem/Default.cshtml` | Hiển thị giá theo quy tắc khuyến mãi thống nhất |
| `Areas/Admin/Views/Bookings/CurrentOrder.cshtml` | Phép tính an toàn và gửi lệnh Remove tách khỏi lượng 0 |
| `Areas/Admin/Views/Bookings/Index.cshtml`, `Details.cshtml`, `Invoice.cshtml` | Thay phép tính dòng/tổng dễ tràn; Index cộng doanh thu nhiều đơn bằng long |

File test thêm: `Tests/PaymentChecks/MoneyChecks.cs`. File test cập nhật: `WebChecks.cs`, `Program.cs`, `SqlServerChecks.cs`, `Run-SqlServerChecks.ps1`. Các route chèn/đọc Session Cart chỉ nằm trong test host; mã Tests được loại khỏi production project. Không xóa hoặc thay thế các test cũ.

**Kết quả test trên bản cuối**

HTTP dùng controller/action/Razor, routing và antiforgery của production qua MVC pipeline trên SQLite cô lập. Test host dùng cơ chế đăng nhập fixture hiện có để dựng danh tính; nhóm Logout hồi quy vẫn gọi Login/Logout production. SQL test dùng controller production và SQL Server LocalDB thật, không thay cho việc kiểm thử authorization/filter qua HTTP.

| Trường hợp | Kết quả và bằng chứng kiểm tra |
| --- | --- |
| 1. AddToCart lượng 1 | Đạt HTTP; giá snapshot catalog đúng |
| 2. AddToCart lượng 0 | Đạt HTTP; từ chối, Session và snapshot database không đổi |
| 3. AddToCart lượng âm | Đạt HTTP; không đổi dữ liệu |
| 4. UpdateQuantity lượng 0 | Đạt HTTP; không đổi dữ liệu |
| 5. UpdateQuantity lượng âm | Đạt HTTP; không đổi dữ liệu |
| 6. PlaceOrder Cart hợp lệ | Đạt HTTP + SQL; tổng/detail/snapshot chính xác |
| 7. Cart trộn dòng hợp lệ với lượng 0 | Đạt HTTP + SQL; không tạo một phần Customer/Booking/Order/detail |
| 8. Cart lượng âm | Đạt HTTP + SQL; từ chối trước ghi |
| 9. Tổng Cart vượt int | Đạt HTTP + SQL; snapshot trước/sau và Cart giữ nguyên |
| 10. Quantity × UnitPrice tràn int | Đạt HTTP + SQL cho Cart/Admin; không lưu kết quả bị cuộn số |
| 11. Tổng nhiều detail tràn int | Đạt HTTP + SQL Admin Add/Update; CompleteOrder từ chối dữ liệu cũ vượt giới hạn |
| 12. Admin AddMenuItem lượng không hợp lệ | Đạt HTTP; không tạo Order/detail |
| 13. Admin UpdateOrderItem lượng không hợp lệ | Đạt HTTP; detail không đổi; lệnh Remove riêng vẫn hoạt động |
| 14. Booking/Order/Detail bất biến khi bị từ chối | Đạt; so sánh snapshot scalar database trước/sau request |
| 15. Membership/MoMo ledger không bị tác động bởi request quantity/overflow sai | Đạt; snapshot gồm Customer, Booking, Order, Detail, Card, PointHistory, MomoPayment |
| PriceSale = 0, Price = 100.000 | Đạt HTTP Cart/PlaceOrder/Admin; chốt 100.000, không phải 0 |
| PriceSale = 80.000, Price = 100.000 | Đạt HTTP và SQL; chốt 80.000; lượng 2 thành 160.000 |
| Catalog thay đổi sau chốt giá | Đạt HTTP Cart/PlaceOrder/Admin Update; không thay snapshot cũ |
| Biên int.MaxValue, đơn giá 1 | Đạt HTTP + SQL; lưu chính xác 2.147.483.647, không áp trần tùy ý |
| Cộng lượng vượt int, JSON hỏng/null, ID món không tồn tại, giá âm | Đạt HTTP; từ chối và giữ dữ liệu trước request |
| Lỗi SaveChanges ở lần lưu detail cuối | Đạt SQL; rollback toàn bộ graph, Cart còn nguyên |
| ConfirmPayment với detail tổng vượt giới hạn | Đạt HTTP; không thay đổi dữ liệu tài chính |
| IPN giả lập đã ký hợp lệ với detail tổng vượt giới hạn | Đạt HTTP; biên nhận NeedsReview, không PaymentTime/điểm mới; ledger thay đổi đúng mục đích lưu biên nhận này |
| Dashboard vượt tổng int của nhiều đơn | Đạt HTTP render và SQL SUM long; không tràn int |

Nhóm hồi quy **đã chạy lại**, không kế thừa kết quả cũ: 39/39 offline; 12 HTTP payment; 24 Logout; 29 CurrentOrder/CheckIn; toàn bộ MenuItem, Menu và Slider HTTP. Toàn bộ tiến trình `--http` kết thúc exit 0, bao gồm nhóm BO-01 mới ở cuối. Nhóm SQL BO-01 có 14 kiểm tra đạt, instance cuối `KD_PaymentChecks_461a42b7`, SQL Server LocalDB 15.0.4382.1. Database thử nghiệm đã xóa, instance đã dừng và xóa.

**Build và cách chạy lại**

SDK thực tế **10.0.103**, hai project target **net8.0**. Tiến trình test thực tế chạy bằng **Microsoft.NETCore.App / Microsoft.AspNetCore.App 8.0.25** từ `.runtime8/dotnet.exe`. Test project vẫn có `RollForward=Major`; bằng chứng runtime của lần chạy này là dòng `Test runtime: .NET 8.0.25`, không suy luận runtime từ target.

```powershell
dotnet build KD_Restaurant.csproj --no-restore --framework net8.0 --verbosity quiet -p:OutDir=D:/DACN/KD_Restaurant/KD_Restaurant/Tests/PaymentChecks/.artifacts/bo01-build/
dotnet build Tests/PaymentChecks/PaymentChecks.csproj --no-restore --framework net8.0 --verbosity quiet -p:OutDir=D:/DACN/KD_Restaurant/KD_Restaurant/Tests/PaymentChecks/.artifacts/bo01-build/
& Tests/PaymentChecks/.runtime8/dotnet.exe Tests/PaymentChecks/.artifacts/bo01-build/PaymentChecks.dll
& Tests/PaymentChecks/.runtime8/dotnet.exe Tests/PaymentChecks/.artifacts/bo01-build/PaymentChecks.dll --http
& ./Tests/PaymentChecks/Run-SqlServerChecks.ps1 -Money -TestAssembly '.artifacts/bo01-build/PaymentChecks.dll'
```

Ứng dụng build: 0 lỗi, 0 cảnh báo. Test project build: 0 lỗi, 1 cảnh báo NU1900 do không tải được dữ liệu advisory NuGet; không kết luận dependency đã được kiểm toán lỗ hổng. Dùng OutDir riêng để tránh ghi đè executable ứng dụng đang được sử dụng. Không sửa thủ công file build sinh ra.

`git diff --check -- Areas Controllers Models Services Utilities ViewModels Views Tests`: đạt. `git diff --check` toàn workspace: không đạt do trailing whitespace ở `obj/Debug/net8.0/KD_Restaurant.GeneratedMSBuildEditorConfig.editorconfig:155`; giữ nguyên file sinh tự động.

Đã đọc `git status --short` và `git diff --stat`. Workspace đã có nhiều thay đổi từ các nhiệm vụ trước, gồm MoMo, OrderAccess/Logout, Seeder, POST actions, migration và bin/obj. Diff toàn repository tại kiểm tra cuối trước khi thêm báo cáo: 55 tracked files, 4.155 insertions, 497 deletions; đây **không phải** thống kê riêng BO-01. Git status còn báo các file/thư mục untracked như Tests, docs và OrderMoney; `git diff --stat` không tính untracked. Không commit, reset, checkout hoặc dọn bin/obj.

**Giới hạn và các việc còn lại**

- Chưa kiểm thử giao diện bằng trình duyệt người dùng hoặc xử lý lỗi server hiển thị trong mọi caller JavaScript. Các request và Razor liên quan đã được kiểm tra tự động theo các trường hợp nêu trên.
- Chưa chạy SQL concurrency/deadlock stress test cho Admin Add/Update; không khẳng định đã có retry an toàn dưới tải đồng thời.
- Không tự sửa dữ liệu lịch sử âm/tràn hoặc Cart/snapshot giá 0 đã có trước đợt sửa. Một số luồng đọc dữ liệu lịch sử không hợp lệ có thể ném lỗi thay vì hiển thị số đã tràn; cần xử lý dữ liệu và thông báo lỗi riêng nếu gặp thực tế.
- Không giải quyết chênh lệch header/detail hay quyền chỉnh món sau thanh toán của BO-02/03. Validation phạm vi tiền không thay thế các quy tắc nghiệp vụ này.
- Không gọi MoMo thật, email thật hoặc database nhà hàng; các kết luận không bao phủ tích hợp thật ngoài môi trường test.
- Không tạo/chạy migration, thay kiểu cột, cập nhật database đang dùng, sửa logic CheckIn, quyền sở hữu, Logout hay tỷ lệ điểm. Không thay callback contract. Những file ngoài danh sách BO-01 đang có diff là thay đổi đã tồn tại từ các nhiệm vụ trước.

Kiểm tra thủ công nên thực hiện trên database thử nghiệm: tạo hai món giá gốc 100.000 với PriceSale lần lượt 0 và 80.000; thêm mỗi món lượng 2, kiểm tra Cart và Checkout là 360.000; sửa catalog rồi đặt đơn và xác nhận snapshot không đổi. Trong Admin thêm từng món, đổi lượng rồi xóa bằng nút hiện tại; thử gửi lượng 0/âm và giá trị khiến tổng vượt int, kiểm tra request bị từ chối và dữ liệu trước/sau không đổi. Không dùng database nhà hàng cho các thử nghiệm giá trị biên.
