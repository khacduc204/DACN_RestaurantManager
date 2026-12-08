# KD_Restaurant — Báo cáo ôn tập tiến độ đồ án

Ngày khảo sát source: **02/12/2026**. Phạm vi: mã ứng dụng tự xây dựng; không khảo sát thư viện, bin/obj, dữ liệu hoặc schema SQL Server đang chạy. Không chạy ứng dụng, build, test, migration hay provider thanh toán. Không đọc giá trị secret.

**Cách ôn nhanh:** đọc mục 1–3 để hiểu kiến trúc/luồng/trạng thái, mục 8 để tập demo, mục 9 để luyện trả lời. Mục 4–7 là phần tra cứu chi tiết bảng/cột/file; dài hơn vì cần liệt kê từng thành phần, không cần học thuộc toàn bộ.

**Cách đọc mức độ hoàn thành:** “Có source” nghĩa là đã thấy Controller/Service/mapping và giao diện hoặc đầu ra liên quan; không đồng nghĩa đã nghiệm thu runtime. “Có giới hạn” nghĩa là có triển khai nhưng bị giới hạn nghiệp vụ/cấu hình. “Chưa thấy” nghĩa là không tìm thấy đường xử lý tương ứng trong phạm vi source đã kiểm kê. Những kết quả PASS trong báo cáo cũ không phải kết quả kiểm thử của lần khảo sát này.

## 1. Kiến trúc và cách ứng dụng chạy

Đây là ứng dụng **ASP.NET Core MVC .NET 8**, Razor View, EF Core SQL Server **9.0.5**, Cookie Authentication và Session. `KD_Restaurant.csproj` có Razor RuntimeCompilation 8.0.5, QRCoder tạo QR và SlugGenerator. Có hai khu vực: website khách hàng và MVC Area `Admin`. Không thấy tầng Repository riêng của nghiệp vụ chính: Controller CRUD và Service đều có thể dùng `KDContext` trực tiếp. Đây là kiến trúc MVC có bổ sung tầng dịch vụ, không phải mọi Controller đều đi qua Service.

```mermaid
flowchart LR
  U[Trình duyệt] --> R[Routing + Session + Cookie + kiểm tra quyền]
  R --> C[Controller khách hàng / Area Admin]
  C --> S[Service và policy nghiệp vụ]
  C --> D[KDContext / EF Core]
  S --> D
  D --> SQL[(SQL Server)]
  C --> VM[ViewModel]
  VM --> V[Razor View / Partial / JSON / Redirect]
  V --> U
  S --> O[Outbox đã commit]
  O --> W[BookingEmailWorker → SMTP]
```

### 1.1. Bản đồ thư mục và file nền tảng

| Đường dẫn | Vai trò | Chức năng liên quan |
|---|---|---|
| `KD_Restaurant.sln`, `KD_Restaurant.csproj` | Solution, target framework, package và loại trừ `Tests/**` khỏi web project | Biên dịch, chạy web |
| `Program.cs` | Entry point, đăng ký DI, cấu hình, middleware, route, kiểm tra schema tùy cờ | Toàn bộ ứng dụng |
| `Controllers/` | Endpoint website công khai/khách hàng | Menu, giỏ hàng, Booking, tài khoản, VNPAY |
| `Areas/Admin/Controllers/` | Endpoint quản trị, có kiểm tra module/quyền thao tác | POS, bàn, Booking, tài chính, danh mục |
| `Models/` | Entity, enum, `KDContext` và các partial mapping/bảo vệ ghi | Mô hình dữ liệu; xem mục 5 |
| `ViewModels/` | DTO/form/validation và dữ liệu hiển thị; không mặc nhiên là bảng | Checkout, báo cáo, quản trị |
| `Views/`, `Areas/Admin/Views/` | Razor, Layout, Partial và form; bảng kiểm kê cuối tài liệu | Giao diện khách/Admin riêng |
| `Services/` | Quy tắc nghiệp vụ, provider, truy vấn, schema inspection | Đặt bàn, thanh toán, email, điểm |
| `Services/Models/` | DTO/kết quả giao tiếp MoMo | Không phải bảng EF |
| `Services/CommandLedger/` | Bộ khung thực thi lệnh có idempotency/audit và DbContext riêng | Chưa thấy đăng ký/sử dụng trong web chính; không nhầm Payment Ledger |
| `Security/` | Cookie, session tài khoản, Permission, bộ lọc và resource scope | Xác thực/phân quyền |
| `Options/` | Lớp nhận các section cấu hình | MoMo, VNPAY, SMTP, Ledger, BookingWorkflow |
| `Utilities/` | Hàm tính tiền, thời gian, trạng thái, permission, helper | Quy tắc dùng chung |
| `Extensions/SessionExtensions.cs` | Serialize/deserialize đối tượng Session | Cart/Draft |
| `ViewComponents/` | `MenuTopViewComponent`, `SliderViewComponent`, `MenuItemViewComponent` | Dữ liệu menu điều hướng, banner, món trên trang |
| `Data/DbSeeder.cs` | Khởi tạo dữ liệu có điều kiện, không phải logic request thường | Chỉ chạy nếu cờ bảo trì bật |
| `Data/KDContextDesignFactory.cs` | Tạo DbContext lúc công cụ thiết kế EF chạy | Không phải bằng chứng schema thật |
| `Migrations/` | `Up/Down`, Designer và `KDContextModelSnapshot.cs` | Lịch sử mô hình; không tự chứng minh DB đã áp dụng |
| `Tests/` | Các chương trình checks và host cô lập | Không chạy trong khảo sát này |
| `Properties/launchSettings.json` | Launch profile, URL và environment khi chạy local | Không bảo đảm process hiện tại dùng profile đó |
| `appsettings*.json` | Cấu hình cơ sở/môi trường/phân quyền chi nhánh | Không sao chép giá trị khóa/mật khẩu vào báo cáo |
| `wwwroot/` | CSS/JS/ảnh và thư viện giao diện | Tài nguyên liên quan được View tham chiếu; không audit vendor/minified |
| `docs/` | Tài liệu, SQL proposal/deployment và launcher | Bằng chứng tham khảo; script có mặt không có nghĩa đã chạy |
| `.github/`, `.vscode/`, `.agents/`, `AGENTS.md` | Công cụ phát triển, quy tắc và skill | Không phải nghiệp vụ phục vụ khách |
| `*.csproj.user`, `ScaffoldingReadMe.txt` | Thiết lập IDE/công cụ sinh mã | Không phải chức năng nhà hàng |

### 1.2. Khởi động và xử lý một request

1. `Program.cs` tạo builder, nạp cấu hình. Development còn đọc các biến SMTP cấp User rồi cho cấu hình process/command line ghi đè; sau đó nạp riêng `appsettings.BranchAccess.json`. Vì vậy chỉ nhìn một JSON không đủ kết luận cấu hình hiệu lực.
2. Kiểm tra danh sách Super Admin chỉ gồm ID 11 và connection khớp deployment target. Đăng ký `KDContext` bằng `UseSqlServer(DefaultConnection)`. DbContext được cấp theo scope request.
3. Đăng ký Service thanh toán, điểm, khuyến mãi, email; `BookingEmailWorker` được đăng ký HostedService nhưng có cờ hoạt động riêng. Đăng ký memory cache, Session, Cookie, Authorization và `AdminAccessFilter`.
4. Nếu bật `PaymentDemo:VerifySchemaOnStartup`, kiểm tra đúng target/ONLINE, MARS, schema sáu bảng Ledger/VNPAY/Refund; không tự migration. `SandboxDemo` bị từ chối ngoài Development + Sandbox. Worker có kiểm tra SMTP và boundary để tránh gửi thư tồn cũ.
5. Middleware: xử lý lỗi/HSTS ngoài Development → HTTPS redirect → static files → routing → Session → Authentication → Authorization → Controller. Route Area có dạng `/{area}/{controller}/{action}/{id?}`; route thường mặc định Home/Index.
6. Controller kiểm tra ModelState, quyền/ownership/branch, gọi Service hoặc EF; các thao tác nhạy cảm có transaction/locking. Sau đó trả ViewModel vào View, JSON hoặc Redirect. View không phải nơi xác nhận tài chính.
7. Seeder chỉ có nhánh gọi theo `DatabaseMaintenance:RunSeederOnStartup`; không được nói ứng dụng “luôn seed” hoặc “luôn migrate”. Cookie `KD.Auth` có HttpOnly, SameSite Lax, SecurePolicy SameAsRequest; session đăng nhập giới hạn 8 giờ.

## 2. Các luồng nghiệp vụ thực tế

### 2.1. Tài khoản, quyền thao tác và chi nhánh — có source đầy đủ các tầng kiểm tra

- **Người dùng:** Customer; Staff, Manager, Admin; Super Admin là tài khoản Admin được cấu hình ID riêng, không phải chỉ đặt tên Role.
- **Luồng:** `Views/Account/Login.cshtml` → `AccountController.Login` → kiểm tra tài khoản active/Role hợp lệ và `PasswordHasher<tblUser>` → tạo session/claims/cookie → tìm trang được phép qua `AccessControl.LandingAsync`. Đăng ký chỉ lấy Role Customer từ DB; hồ sơ đồng bộ sang `tblCustomer`.
- **Kiểm tra mỗi request:** `AccountCookieEvents` và `AccountSessions` xác minh phiên; `AccessControl.CurrentAsync/AllowedAsync/RouteAsync/BranchesAsync` đọc user/role/grant/phân công. Quyền không khai báo bị từ chối. Có Role chưa đủ; phải có quyền module, thao tác và branch/resource phù hợp.
- **Phân công:** `Admin/UserBranch` → `UserBranchController.Edit` → `UserBranchService.SaveAsync` → PK cặp User–Branch, giữ hàng nhưng đổi `IsActive` khi thu hồi. Hỗ trợ nhiều chi nhánh, kiểm tra version để tránh ghi đè, xác nhận riêng khi gỡ hết; không tự phân công Customer, bản thân hoặc Super Admin. Cookie không chứa danh sách branch để tiếp tục sử dụng quyền đã bị thu hồi.
- **Ngoại lệ:** tài khoản khóa/Role đổi/session thu hồi bị từ chối; returnUrl chỉ được redirect nội bộ. Hash sai định dạng bị xem là đăng nhập thất bại, không chuyển sang mật khẩu plaintext.
- **Bảng:** `tblUser`, `tblRole`, `tblRolePermission`, `tblUserBranch`, `tblCustomer`; session hiện dùng cache bộ nhớ, không có bảng Identity chuẩn. Model kỳ vọng EF sinh `IdUser` theo convention; **không thể khẳng định IDENTITY thật nếu không kiểm tra DB**.

### 2.2. Menu, giỏ hàng và nội dung website — có source

- `Views/Menu/Index,Details` → `MenuController.Index/Details/CreateReview` → `tblMenuItem`, `tblMenuCategory`, `tblMenuReview`. Đánh giá có tên/điện thoại/nội dung, rating được giới hạn 1–5, lưu chưa duyệt; Admin duyệt/ẩn/xóa ở `MenuReviewController`.
- `CartController.AddToCart/UpdateQuantity/RemoveFromCart/Index` lưu Cart trong Session. `OrderMoney` kiểm tra số lượng dương, giá không âm, chống tràn `int` và tổng dòng. Đây chưa phải Order đã lưu DB.
- Admin `MenuItemController.Create/Edit` quản lý giá bán, giá sale, **giá vốn**, số lượng và ảnh. `MenuCategoryController` quản lý nhóm món. `Admin/MenuController` quản lý **menu điều hướng** `tblMenu`, không phải phiếu bán món.
- `HomeController`/`AboutController` hiển thị thông tin nhà hàng, chi nhánh/địa điểm; `ContactController.Index` nhận liên hệ vào `tblContact`, Admin quản lý đã đọc. `SliderController`, `RestaurantInfoController` quản lý banner/thông tin nhà hàng. CRUD trực tiếp qua DbContext, không có Service riêng cho mọi danh mục.
- **Giới hạn kho:** thấy trường `tblMenuItem.Quantity` được sửa trong danh mục; chưa thấy bảng nguyên liệu, nhà cung cấp, phiếu nhập/xuất, định mức hoặc tự trừ tồn khi bán. Không giới thiệu đây là phân hệ kho hoàn chỉnh. `IdCombo` xuất hiện ở chi tiết đơn nhưng chưa có entity/controller quản lý Combo tương ứng.

### 2.3. Khách đặt bàn → Draft → Checkout → kết quả — có source, một số nhánh phụ thuộc provider

1. `Views/Cart/Index` nhập chi nhánh, ngày/giờ, số khách, thông tin liên hệ, món hoặc chỉ đặt bàn → `CartController.PlaceOrder` → `ProcessBookingDraft`: kiểm tra dữ liệu, lưu `BookingCheckoutDraft` vào Session, **chưa tạo Booking/Order**.
2. `BookingCheckout` kiểm tra request key, owner/session, hạn Draft 30 phút; tái sử dụng `Views/Cart/Checkout.cshtml` thông qua wrapper `BookingCheckout.cshtml`. `PopulateDraftCheckoutAsync` dựng preview; `ApplyDraftPromotion` chỉ cập nhật Draft sau khi kiểm tra mã.
3. Khách chọn phương thức và điểm → POST `SubmitBooking`: kiểm tra lại server, khóa theo request key trong process, transaction khi ghi. Kiểm tra chi nhánh/lịch/khả dụng, giá và quote; tạo Customer phù hợp, Booking chờ xử lý **chưa có bàn**, rồi Order/chi tiết nếu có món. Gửi lại cùng intent dùng kết quả cũ, không cố tạo thêm Order.
4. Chỉ đặt bàn không món không tạo khoản thu giả. Có món: Cash/Bank là lựa chọn trả tại nhà hàng, không phải chứng từ đã nhận tiền; online tạo attempt Pending rồi redirect provider.
5. `ConfirmPayment`, `BookingConfirmation`, `Success` kiểm tra ownership và bằng chứng tài chính. Online chưa rõ kết quả không được giả thành công/chuyển Cash để thu trùng. Thất bại cuối cùng đã xác minh được xét thử lại/đổi phương thức theo guard; không hứa mọi lịch sử provider đều chuyển đổi được.
6. `BookingConfirmation` thể hiện yêu cầu được tiếp nhận; **xác nhận nhà hàng/xếp bàn** là chứng từ riêng sau AssignTable. Không gửi Event 1 ngay khi khách tạo Draft/Booking.

**Bảng:** `tblCustomer`, `tblBooking`, `tblOrder`, `tblOrder_detail`, snapshot/usage khuyến mãi và attempt thanh toán. Draft/Cart thuộc Session, không phải bảng. Khách không được chọn bàn như nhân viên. Guest được cấp quyền theo Session; số điện thoại trùng không tự chứng minh sở hữu. Chống submit Draft bằng bộ nhớ process còn giới hạn khi restart/nhiều instance; không gọi đây là cơ chế durable idempotency toàn hệ thống.

### 2.4. Xếp bàn, check-in, chuyển bàn và kết thúc — có source

**Người dùng:** nhân viên có quyền và phạm vi chi nhánh. Giao diện `Admin/Bookings`, `Admin/Tables`, `Admin/Book` → `BookingsController`, `TablesController`, `BookController` → `TableAvailability`, `BookingSchedule`, guard/transaction → Booking/Table/Order.

| Bước | Method chính và quy tắc | Kết quả |
|---|---|---|
| Tìm bàn | `AvailableTables`, `TableAvailability.AvailableAsync/Fits` | Kiểm tra chi nhánh, active, sức chứa và khoảng thời gian; POST kiểm tra lại |
| Xếp/chuyển bàn | `BookingsController.AssignTable` | Transaction Serializable, khóa Booking và bàn; chuyển bàn đang phục vụ kiểm tra khả dụng thực tế, tính lại bàn cũ/mới |
| Xác nhận | `BookingWorkflowJournal.ConfirmAsync` | Confirmation lần đầu + Outbox 1 cùng transaction; legacy đã có bàn nhưng thiếu audit không được dựng lịch sử giả |
| Check-in | `BookingsController.CheckIn` | Không trước giờ hẹn hơn 15 phút; bàn không còn khách, đúng sức chứa/branch/lịch; ghi ServiceStartedAtUtc và Serving |
| Khách vãng lai | `BookController.CreateWalkIn` | Tạo Booking phục vụ theo điều kiện bàn thực tế và lịch kế tiếp, có khóa chống tranh chấp |
| Kết thúc | `BookingsController.FinishBooking` | Chỉ khi đang phục vụ và mọi nghĩa vụ Order đã Paid/Void hợp lệ; ghi ServiceEndedAtUtc/FinishedByUserId, Booking kết thúc; tính lại bàn ngay |
| Quản lý trạng thái | `TablesController.UpdateStatus/Edit`, `TableAvailability.RefreshAsync/EffectiveStatus` | Không cho đổi thủ công trái bằng chứng Booking; card truy vấn trạng thái hiệu lực |

**Thời gian hiện có:** giờ hẹn mới 09:00–23:00, bước 30 phút; dự kiến 120 phút; check-in sớm tối đa 15 phút; No-show sau quá 15 phút và phải do nhân viên xử lý. **Không còn thời gian dọn bàn 15 phút.** `Usage` đọc cả TimeSlot lịch sử dạng khoảng; qua ngày được cộng ngày; giờ nghiệp vụ UTC+7, audit có hậu tố UTC lưu UTC.

`Intersects` dùng khoảng nửa mở: bắt đầu A < kết thúc B và bắt đầu B < kết thúc A. Vì vậy lịch 12:00–14:00 và 14:00–16:00 không chồng. Tuy nhiên khách trước vẫn phục vụ thì **không được check-in** khách sau dù đã hết 120 phút. Lịch tương lai không tự giữ trạng thái bàn suốt ngày. Không có scheduler tự đuổi khách hoặc tự No-show. Trường hợp loại bàn/MaxSeats thiếu được `AvailableAsync` cho qua nhánh sức chứa: đây là giới hạn dữ liệu danh mục cần giải thích, không khẳng định luôn kiểm soát số ghế đầy đủ.

```mermaid
stateDiagram-v2
  state "Bàn trống (1)" as Free
  state "Đã đặt trước (2)" as Reserved
  state "Đang phục vụ (3)" as Serving
  Free --> Reserved: Đến cửa sổ lịch cần giữ / tính trạng thái hiệu lực
  Free --> Serving: Walk-in hoặc check-in hợp lệ
  Reserved --> Serving: Check-in
  Reserved --> Free: Hủy hoặc chuyển bàn, không còn lịch cần giữ
  Serving --> Free: Finish/chuyển bàn, không còn Booking cần sử dụng
  Serving --> Reserved: Finish/chuyển bàn, còn lịch cần giữ
```

### 2.5. POS, nhiều Order, sửa món, Void và hóa đơn — có source, guard nghiêm ngặt

- Giao diện `Admin/Bookings/Counter`, `CurrentOrder`, `Details`, `Invoice` → `Create/CounterQuote/AddMenuItem/UpdateOrderItem/CreateAdditionalOrder/SettleOrder/VoidOrder/Invoice` trong `BookingsController`.
- `BookingOrderCreation` yêu cầu transaction; `BookingOrderIdentity` giải quyết đúng Order của Booking, không lấy đại Order đầu tiên. Booking có nhiều Order; chỉ tạo Order bổ sung khi đang phục vụ và các nghĩa vụ trước đã được giải quyết theo `BookingOrderGuards`.
- `OrderItemEditGuard`, financial evidence và khóa Booking/Order ngăn sửa đơn đã Paid/đang có giao dịch chưa rõ. Khi thêm món lưu giá bán/giá gốc; `KDContext.CostSnapshots.cs` chỉ chụp giá vốn danh mục cho dòng mới và không cho sửa snapshot cũ. Chưa có snapshot Combo được xác minh.
- `OrderVoidPolicy.CanVoid` chủ yếu cho **pristine draft rỗng**, chưa có thanh toán, không phải nút hủy mọi Order đã phục vụ. Hủy Booking chưa phục vụ có nhánh audit riêng. `InternalTestOrder3043Cancellation` là ngoại lệ ID cứng cho một đơn nội bộ, không phải quyền hủy đại trà.
- In hóa đơn phải qua quyền và kiểm tra Order/bằng chứng tương ứng. Paid không tự trả bàn. Order cũ đã Paid không được xem thành chưa trả chỉ vì không có Ledger.
- Bảng `tblOrder`, `tblOrder_detail`, `tblOrder_cancelled`; audit Void nằm trên Order; `BookingCancellation` là audit Booking riêng. Không xóa lịch sử để hủy nghiệp vụ.

### 2.6. Công thức tiền, khuyến mãi và thành viên — có source

**Giải thích khi giảng viên hỏi:** tiền món lấy giá bán đã chốt, không lấy giá gốc danh mục để tính lại đơn cũ.

| Đại lượng | Ý nghĩa và nguồn |
|---|---|
| Tiền món | `TotalAmount = Σ OrderDetail.Amount`, từng dòng = Quantity × PriceSale snapshot; `OrderMoney` kiểm tra khớp |
| Giá gốc so sánh | `OriginalAmount = Σ Quantity × OriginalPrice`; không phải giá vốn |
| Khuyến mãi đơn | `tblOrderPromotion.DiscountAmount`; `PromotionDiscountAmount` trên Order là property tính, không phải cột mới |
| Đổi điểm | `RedeemAmount`, `PointsRedeemed`; một điểm = 1.000đ, giới hạn trên tiền sau khuyến mãi và số dư thẻ |
| Phải trả | `max(0, TotalAmount − PromotionDiscountAmount − RedeemAmount)` |
| Tích điểm | `floor(số tiền cơ sở thực phải trả / 10.000)`; xử lý settlement chung, không cộng ở từng khoản split |
| `TotalCost` | Header tiền thanh toán trong luồng cũ, được đối chiếu khi Paid; **không phải giá vốn món** |
| Giá vốn | `Quantity × UnitCostSnapshot`; thiếu snapshot không được giả là cost 0 rồi kết luận lãi |

- `Admin/Promotion` → `PromotionController` → `PromotionCatalogService.SaveAsync/OffersAsync/QuoteAsync`: mã unique, thời gian hoạt động, phần trăm/số tiền cố định, đơn tối thiểu, trần giảm, chi nhánh toàn chuỗi hoặc danh sách cụ thể, hạn mức tổng/khách.
- Checkout/CurrentOrder → `_OrderPromotionPicker` → `ApplyDraftPromotion` hoặc `OrderPromotionService.ApplyAsync/RemoveAsync/PickerAsync`: mỗi Order tối đa một chương trình; không sửa sau Paid hoặc khi có hold chưa rõ. Admin Order mặc định không phải Booking Draft.
- `tblOrderPromotion` lưu **snapshot** điều kiện/mã/tên/số giảm, quote hết hạn theo giới hạn báo giá và chương trình; không lấy chương trình mới để sửa hóa đơn cũ. `PromotionUsageService` khóa chương trình khi Reserve/Redeem/Release; Pending MoMo chưa được giải phóng theo timeout tự suy đoán.
- `AccountController.EnrollMembership`/quản lý Customer → `MembershipService`: thẻ unique, trạng thái Active, lịch sử Use/Earn theo Order, khóa thẻ và tránh xử lý trùng. Không phải mọi luồng Ledger đều hỗ trợ đổi điểm mới: các nhánh thu thủ công có guard với snapshot điểm, cần giải thích đúng thay vì nói split tự tính lại điểm.

### 2.7. Cash, BankTransfer và Split Payment Ledger — có source/UI

`CurrentOrder` → liên kết `Admin/PaymentLedger?orderId=...` → `PaymentLedgerController.Index/Confirm` → `OrderPaymentService.ConfirmAsync` → receipt `tblOrderPayment` → tổng hợp `PaymentLedgerSummary` → kết quả Ledger.

1. Xác minh flag/schema, quyền settle, branch, Booking/Order hợp lệ và snapshot tiền. Giao dịch khóa Booking rồi Order.
2. Nhập khoản tiền Cash/BankTransfer, xác nhận thực nhận; chuyển khoản cần bằng chứng. Backend không tin số dư/actor/trạng thái gửi từ browser.
3. RequestIdempotencyKey chống ghi cùng yêu cầu hai lần; nội dung khác nhưng dùng lại key bị từ chối. Khoản thu phải dương và không vượt phần khả dụng.
4. Tổng đã thu là receipt Confirmed hợp lệ; phần giữ gồm Pending/NeedsReview/ReceivedUnallocated; phần được phép thu mới = phải trả − đã thu − đang giữ. Khoản thành công một phần không có nghĩa Order đã Paid.
5. Chỉ khi đủ tổng nghĩa vụ và không còn hold/khác biệt mới gọi settlement chung `MomoSettlementService.MarkOrderPaidAsync`; cập nhật Paid/points/promotion đúng một lần. Cash + Bank + VNPAY là từng khoản trên cùng Order. MoMo lịch sử không tự được trộn vào Ledger mới.

`PaymentDeskController`/`TenderPaymentService` là luồng **ATM TEST nội bộ** tồn tại riêng trước Ledger: có `IsTest` và gate. Không giới thiệu như ngân hàng thật, không nhầm với BankTransfer hoặc VNPAY.

### 2.8. VNPAY online, QR, IPN, Return và QueryDR — có source, Sandbox có điều kiện

- Khách Checkout chọn VNPAY → `VnpayController.Start`/`VnpayPaymentService.StartAsync`; nhân viên Ledger → `PaymentLedgerController.Vnpay/VnpayQr` → `StartCounterAsync` với **số tiền phân bổ**, không tự thu toàn đơn khi split.
- Lưu OrderPayment Pending và VnpayPayment liên kết trong transaction trước redirect; TxnRef/request key unique; QR chứa URL thanh toán cho khách quét.
- `VnpayProtocol` tạo URL/HMAC-SHA512; nhận kết quả phải kiểm tra chữ ký, TmnCode, TxnRef, amount, mã phản hồi/trạng thái, TransactionNo và bằng chứng thời gian. Không xác nhận chỉ vì trình duyệt hiện chữ “thành công”.
- `IpnAsync`, QueryDR và `AcceptSandboxReturnAsync` đi vào `AcceptVerifiedAsync`; khóa và audit fingerprint ngăn callback lặp/đồng thời ghi trùng. Sai chữ ký/số tiền bị từ chối; kết quả đến muộn nhưng không phân bổ được vào Order chuyển trạng thái cần xem xét, không mở lại đơn đã hủy.
- **Return thông thường** hiển thị kết quả, không settlement. **Ngoại lệ SandboxDemo** chỉ Development + Sandbox cho phép Return có chữ ký hợp lệ làm bằng chứng settlement; source đánh dấu riêng nguồn `SANDBOX_RETURN_`, không tạo IPN giả. Không được giới thiệu cơ chế này là thiết kế Production.
- `Views/Vnpay/Return.cshtml` phân biệt khoản thu thành công/toàn Order Paid/Pending/thất bại; khách về Booking đúng quyền, nhân viên về Ledger đúng Order; không redirect ngay làm mất trang kết quả.
- QueryDR qua `VnpayQueryDrClient`, có giới hạn lần/tần suất; 403/không xác minh được giữ Pending hoặc review, không fake thành công. Admin `VnpayTransactionsController.Index/Details/Query` có branch scope. QueryDR không thay IPN toàn bộ Production.
- Cấu hình/endpoint public/Sandbox credential và phản hồi provider thật **không được xác minh trong audit này**. Có mã hoàn chỉnh không đồng nghĩa Sandbox thực tế PASS.

### 2.9. MoMo và đối soát — có source, không thay bằng VNPAY

`CartController.ConfirmPayment` → `MomoSettlementService` + `IMomoPaymentService/MomoPaymentService` → lưu `tblMomoPayment` → redirect MoMo → `MomoReturn/MomoNotify` → xác minh → settlement/audit. `MomoPaymentsController` cung cấp chức năng kiểm tra/đối soát theo quyền; menu có thể ẩn nhưng endpoint/service còn tồn tại.

Pending không được tự đổi Failed để mở khóa thu lại. Có tiền nhưng chưa đủ điều kiện ghi nhận sẽ là PaymentReceived/NeedsReview. Callback đến muộn không được tự làm Order đã hủy thành Paid. Bằng chứng provider/points/snapshot được `BookingFinancialEvidence` đối chiếu trước khi coi đã trả. Chưa xác minh cờ mở thanh toán MoMo hoặc kết nối provider đang hoạt động.

### 2.10. Adjustment và Refund — có source, giới hạn rõ

| Nghiệp vụ | Luồng, điều kiện | Điều không được suy diễn |
|---|---|---|
| Đổi phương thức | Ledger → `PaymentLedgerController.Adjust` → `OrderPaymentService.AdjustAsync` + `PaymentAdjustmentPolicy.Evaluate` → `tblOrderPaymentAdjustment`; Cash ↔ Bank, receipt đã Confirmed, Order có bằng chứng Paid, đúng quyền/branch, trong 60 phút từ lần xác nhận gốc, lý do/bằng chứng/revision hợp lệ, không external hold | Không sửa receipt gốc; không đổi VNPAY/MoMo thành Cash; không đổi số tiền/doanh thu/điểm |
| Refund VNPAY | Admin VNPAY Details → POST Refund → `VnpayRefundService.RefundAsync` → lưu intent/giữ hạn mức → `VnpayRefundClient` → xác minh phản hồi → refund/audit | Chỉ VNPAY đã thu hợp lệ, Order Paid, quyền refund, giới hạn còn được hoàn; **chặn Order có phát sinh điểm** |
| Refund Pending/Unknown | Giữ chỗ số tiền; không tự retry; ghi lịch sử | Không phải đã hoàn tiền; QueryDR giao dịch gốc không chứng minh refund thành công |
| Refund Succeeded | Có bằng chứng provider, audit `AmountDelta < 0`, báo cáo trừ khoản hoàn đã xác minh | Không xóa/sửa receipt gốc; không tự thay Paid/Booking/promotion |
| Hoàn tiền hủy Booking demo | `BookingWorkflowController.ProcessRefund` xử lý `tblBookingRefundRequest` gắn receipt MoMo | Chỉ ghi quy trình thử nghiệm; “ProcessedDemo” không chứng minh chuyển tiền ngân hàng |

### 2.11. Hủy Booking, No-show và email — có source, phụ thuộc chứng cứ và cờ

- `Reservations/Index,Details/_SelfCancel` → `ReservationsController.Cancel` → `BookingSelfCancellationService.EvaluateAsync/CancelAsync`. GET và POST dùng policy chung; POST kiểm tra owner/account và kiểm tra lại trong transaction.
- Booking mới sau boundary, chưa bàn/chưa confirmation được xét tiếp trạng thái/tài chính. Feature tắt, thiếu boundary, legacy, confirmation không nhất quán và đã gán bàn nhưng thiếu confirmation có mã lý do riêng. Confirmation hợp lệ chặn tự hủy **kể cả IdTable hiện tại NULL**. Có lịch sử Ledger/Tender phải nhà hàng review, không tự hủy đại trà.
- Nhân viên `BookingsController.Cancel` dùng `BookingCancellationPolicy.CanRequest`: khách yêu cầu có thể được xử lý sau xếp bàn nhưng trước phục vụ; No-show phải quá giờ +15 phút và cờ cho phép. Guard tài chính còn áp dụng; không tự refund thật. Khác chính sách khách tự hủy.
- Hủy ghi `BookingCancellation`, Void/audit các Order đủ điều kiện, release quota phù hợp, Outbox 2; giữ chứng từ cũ. Ngoại lệ nội bộ 3043/3053 không được áp cho Order khác.
- `AssignTable` → `BookingWorkflowJournal.ConfirmAsync/EnqueueAsync` → Confirmation + Outbox 1 cùng transaction. Rollback không để email mới có hiệu lực. Tạo Booking ban đầu không gửi thư xác nhận nhà hàng.
- `BookingEmailWorker` nằm trong `BookingEmailDispatcher.cs` → `DispatchOneAsync` claim thư đã commit → `SmtpEmailSender.SendOutboxAsync` ngoài transaction → lưu kết quả. Người nhận/body snapshot từ Booking, không đổi thành email Admin. Unique Booking/Event chống enqueue trùng; SMTP nhận thư chỉ chứng minh SMTP accepted, không chứng minh Inbox/đã đọc.
- Worker chỉ Event 1/2, giới hạn attempt và lease; lease hết hạn/không rõ kết quả → NeedsReview, không retry vô hạn. Boundary không cho gửi hàng loạt thư cũ. Nếu chuyển bàn trước khi thư đầu gửi, worker có thể Suppressed do FirstTable khác bàn hiện tại: **chưa có email xác nhận chuyển bàn thay thế**. Event 3 cảnh báo thanh toán muộn chưa có trong enum sự kiện.

### 2.12. Thống kê, giá vốn và lợi nhuận — có source/UI/CSV, không phải kế toán đầy đủ

`Areas/Admin/Views/Home/Index.cshtml` → `Admin.HomeController.Index/Export` → `RestaurantStatisticsService` và `StatisticsDateRange` → projection Order/receipt/detail/refund đã lọc branch → ViewModel/chart/bảng/CSV.

- Thống kê theo khoảng thời gian, chi nhánh, so sánh kỳ; có bảng đơn/món/chi nhánh/phương thức và chẩn đoán dữ liệu thiếu. Export CSV có kiểm tra quyền, không phải đã có xuất Excel/PDF chuyên dụng.
- Phân biệt Order cũ hợp lệ, MoMo, Tender và Ledger; nhánh Ledger có kiểm tra bằng chứng VNPAY, không cộng thêm doanh thu cũ của cùng Order. Refund chỉ giảm doanh thu khi Succeeded/audit đúng.
- Giá vốn lấy snapshot từng dòng. `RestaurantStatisticsViewModel.StatisticsTotals.Cogs/GrossProfit/GrossMargin` trả nullable khi không đủ cost; có độ phủ cost và lợi nhuận phần đã xác minh. Đây là **lợi nhuận gộp**, chưa trừ lương/thuê nhà/điện nước/thuế, không gọi lợi nhuận ròng.
- Lỗi truy vấn/không xác minh quyền trả trang báo lỗi, không lấy số liệu giả thay thế. Không thể kết luận hiệu năng SQL đã đạt từ việc đọc LINQ; source hiện vẫn có projection/subquery cần kiểm chứng dữ liệu thực tế riêng.

## 3. Trạng thái cần nhớ khi trình bày

| Đối tượng | Mã theo source | Ý nghĩa quan trọng |
|---|---|---|
| Booking | active + 1 Reserved; active + 2 Serving; inactive + 3 Cancelled; inactive + 4 Finished | Cặp trạng thái khác → Unknown; xem `BookingOrderGuards.GetBookingLifecycle` |
| Bàn | 1 trống; 2 đặt trước; 3 phục vụ | Hiệu lực còn phụ thuộc Booking/thời gian; không chỉ đọc cột IdStatus |
| Order | Open/Paid/Voided/Unknown là kết quả phân loại | Không giải thích `Status=1` đơn lẻ là Paid: draft và nhiều đơn chưa trả cũng dùng 1. Phải xét PaymentTime, audit, snapshot, chứng từ qua `BookingFinancialEvidence` |
| MoMo | 0 Pending, 1 Succeeded, 2 Failed, 3 PaymentReceived, 4 NeedsReview | Đã nhận tiền chưa chắc nghiệp vụ đã hoàn tất |
| Ledger | 0 Pending, 1 Confirmed, 2 Failed, 3 Cancelled, 4 NeedsReview, 5 ReceivedUnallocated | Confirmed một receipt khác Paid toàn Order |
| Ledger method/provider | Cash 0, BankTransfer 1, Vnpay 2; provider None 0/Vnpay 1 | MoMo không phải enum method của Ledger này |
| VNPAY | 0 Created, 1 Pending, 2 Succeeded, 3 Failed, 4 Expired, 5 NeedsReview | CHECK thành công yêu cầu cả ResponseCode/TransactionStatus khác NULL và bằng 00 |
| Refund VNPAY | 0 Pending, 1 Unknown, 2 Succeeded, 3 Failed | Pending/Unknown chiếm hạn mức, chưa giảm doanh thu |
| Promotion | Percentage 1, FixedAmount 2; usage 0 Reserved, 1 Redeemed, 2 Released | Hạn mức bao gồm cả lượt đang giữ theo policy |
| Email | Event 1 xác nhận xếp bàn, 2 hủy; state 0 Pending, 1 Sending, 2 Sent, 3 Failed, 4 NeedsReview, 5 Suppressed | Không có Event 3 trong mô hình hiện tại |
| Refund demo | 0 PendingDemo, 1 ProcessedDemo, 2 NotEligible | Không phải kết quả hoàn tiền ngân hàng |
| Tender demo | method Cash 0/AtmTest 1; state Pending 0/Succeeded 1/Failed 2/Cancelled 3/NeedsReview 4 | Có cờ IsTest; không phải VNPAY thật |
| Thẻ điểm | chuỗi Active và lịch sử Earn/Use | Không đồng nhất bool IsActive của tài khoản với trạng thái thẻ |

## 4. Quan hệ dữ liệu và các ràng buộc quan trọng

Nguồn: toàn bộ `Models/KDContext*.cs`, entity và migration; **không khẳng định các ràng buộc này đều đã có trên database đang chạy**.

| Nhóm bảng | PK/FK, quan hệ | Điều cần giải thích |
|---|---|---|
| User/Role/Permission | User.IdRole → Role; Permission PK `(IdRole, PermissionKey)` | Role 1–n User; grant không tự mở rộng trần quyền Role; UserName unique |
| UserBranch | PK `(IdUser, IdBranch)`, FK User/Branch NoAction | n–n nhân viên–chi nhánh, index Branch/IsActive/User; default active và UTC assigned |
| Customer/Card/History | Customer.IdUser nullable liên kết 1–1 User; Card 1–1 Customer; History n–1 Card | CardNumber unique; ReferenceId là mã nghiệp vụ Order trong Service, không thấy FK Order khai báo tại mapping History |
| Branch/Area/Table | Area.IdBranch → Branch; Table.IdArea/IdType/IdStatus → danh mục tương ứng | Bàn thuộc branch qua Area, không qua cột IdBranch trực tiếp |
| Booking | FK Customer/Branch/Table/Booking_status và FinishedByUserId → User | Table nullable; service UTC tách ngày/giờ hẹn local |
| Order/Detail | Order → Booking/Customer/User; Detail → Order/MenuItem | Booking 1–n Order, Order 1–n Detail. IdTable/VoidedByUserId/IdCombo không được tự coi có FK chỉ vì tên có Id; mapping hiện không khai báo đầy đủ các FK này |
| Cancellation | BookingCancellation.BookingId vừa PK vừa FK Booking, actor → User; Order_cancelled → Order/User | Một audit hủy Booking; Order có thể có lịch sử riêng; CancelledTime map cột `CancellDate` |
| Confirmation/Outbox/Refund demo | Confirmation PK/FK Booking và FK FirstTable/User; Outbox → Booking, unique Booking/Event; RefundRequest → Booking/MoMo/User | Các FK mới chủ yếu NoAction; Confirmation là lần đầu, không phải bàn hiện tại |
| Promotion | Promotion PK IdPromotion, Code unique; PromotionBranch PK `(IdPromotion,IdBranch)`; OrderPromotion PK IdOrder | Snapshot một chương trình/Order; FK chương trình/branch snapshot; không cascade xóa lịch sử |
| PromotionUsage | PK `(IdOrder,IdPromotion)`, FK Order/Promotion/Customer; unique IdOrder với filter State<2 | Không nhầm PK chỉ IdOrder; có thể giữ lịch sử lượt released |
| MoMo | PK long Id, FK Order Restrict; unique RequestId, MomoOrderId, Partner/TransId có filter; một Pending/Order theo filtered index | Một Order có thể có nhiều attempt lịch sử |
| OrderPayment | PK Guid Id; alternate key `(Id,IdOrder)`; FK Order/User; unique RequestIdempotencyKey | CHECK số tiền dương/snapshot/currency/method/provider/confirmation/bằng chứng Bank; RowVersion |
| Adjustment | PK Guid Id; FK `(IdOrderPayment,IdOrder)` → receipt alternate key, actor → User | Unique request và `(receipt,Revision)`, CHECK khác method và cửa sổ 60 phút; append-only qua EF |
| VnpayPayment | PK Guid; FK `(OrderPaymentId,IdOrder)` → receipt; CustomerUserId → User | Unique receipt, TxnRef, `(Environment,TmnCode,TransactionNo)` có filter; RowVersion |
| VnpayIpnEvent | PK Guid, FK VnpayPayment; unique `(VnpayPaymentId,Fingerprint)` | Audit nguồn bằng chứng; tên bảng còn là IPN dù có nguồn QueryDR/SandboxReturn phân biệt Outcome |
| Refund/Audit | Refund → VnpayPayment, receipt composite, actor; Audit → Refund | Unique request/provider transaction; một audit delta âm/Refund theo filter; CHECK xác minh thành công; không sửa receipt |
| Tender/MethodAudit | Tender → Order/User, audit → receipt+Order/User theo mapping Tenders | Cấu trúc demo cũ, không đồng nghĩa Ledger mới |
| Menu/Review/Content | Item → Category; Review → Item; Menu navigation dùng ParentId dạng trường | Không suy diễn FK cây menu nếu chưa có Fluent API/navigation; thông tin nhà hàng map tên bảng/cột legacy |

**Lưu ý kiểu dữ liệu:** tiền VND phần lớn là `int`, MoMo/đơn vị nhỏ callback có `long`, phần trăm `decimal(5,2)`, cost snapshot `decimal(10,0)`; Guid → uniqueidentifier, enum byte → tinyint, bool → bit. DateTime thường là datetime2 theo convention trừ mapping override. Chỉ trường có hậu tố UTC/quy tắc ghi UTC mới được diễn giải UTC; CreatedDate/OrderDate/PaymentTime cũ có đường ghi local. `RowVersion` là token SQL Server chống ghi đè, không phải đồng hồ.

### 4.1. Migration và ModelSnapshot

Có **17 file migration Up/Down** (không đếm Designer). Chuỗi tên: FixMenuItemModel → AddUserRoleTables → AddTableManagementEntities → AddRolePermissions → AddRestaurantInfoEntity → AddCustomerEmail → AddMembershipLoyaltySupport → AddMomoPaymentRequests → AddOrderOriginalPriceSnapshot → AddBookingCancellation → AddBookingServiceFinish → AddBookingServiceStart → AddOrderVoidAudit → AddPromotionManagement → AddPromotionPerCustomerUsage → AddDemoTendersAndMethodAudit → AddPromotionTotalLimitAndTenderAuditIntegrity.

`KDContextModelSnapshot.cs` có UserBranch và mô hình cũ, nhưng tìm tên OrderPayment/Vnpay/BookingConfirmation/UnitCostSnapshot không thấy tương ứng đầy đủ như partial Context hiện tại. Một số bảng legacy có `ExcludeFromMigrations`. **Không trình bày snapshot là toàn bộ mô hình hiện tại hoặc migration history thật**. Tình trạng DB, identity/default/FK đã triển khai, dữ liệu NULL và migration đã áp dụng chưa được kiểm tra trong nhiệm vụ này. Không chạy migration chỉ để đồng bộ báo cáo.

## 5. Từ điển bảng/cột

Phần dưới liệt kê scalar property của entity, không liệt kê navigation như một cột. Kiểu ghi là **CLR trong source**, dấu `?` là nullable của CLR; SQL override quan trọng được chú thích. Các FK/PK xem mục 4. `CartItem`, `ErrorViewModel`, ViewModel và property `[NotMapped]` không phải bảng. Không có giá trị mật khẩu/token/secret trong tài liệu.

### BookingCancellation — Audit hủy Booking

Nguồn: `Models/BookingCancellation.cs`, class `BookingCancellation`; PK: `BookingId`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `BookingId` | `int` | Mã Booking liên quan |
| `CancelledByUserId` | `int` | Người hủy Booking |
| `CancelledAtUtc` | `DateTime` | Thời điểm hủy UTC |
| `Reason` | `string?` | Lý do hủy/điều chỉnh/hoàn theo bảng |

### tblBookingConfirmation — Bằng chứng nhà hàng xếp bàn lần đầu

Nguồn: `Models/BookingWorkflow.cs`, class `tblBookingConfirmation`; PK: `BookingId`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `BookingId` | `int` | Mã Booking liên quan |
| `FirstTableId` | `int` | Bàn xếp lần đầu, bằng chứng lịch sử |
| `ConfirmedByUserId` | `int` | Nhân viên xác nhận xếp bàn |
| `ConfirmedAtUtc` | `DateTime` | Thời điểm xác nhận UTC; ý nghĩa theo bảng |

### tblBookingRefundRequest — Yêu cầu hoàn MoMo demo, không phải Refund VNPAY

Nguồn: `Models/BookingWorkflow.cs`, class `tblBookingRefundRequest`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `Guid` | Mã định danh của bảng |
| `BookingId` | `int` | Mã Booking liên quan |
| `MomoPaymentId` | `long` | Attempt MoMo làm căn cứ hoàn demo |
| `RequestedAmount` | `long` | Số tiền đề nghị hoàn demo |
| `CapturedAmountSnapshot` | `long` | Số tiền đã thu làm căn cứ hoàn demo |
| `RequestedAtUtc` | `DateTime` | Thời điểm yêu cầu UTC |
| `RequestedByUserId` | `int?` | Tài khoản yêu cầu, nullable cho ngữ cảnh khách không liên kết |
| `RequestSource` | `byte` | Nguồn yêu cầu hủy; theo code CancelAsync, không tự gán nghĩa cho mã ngoài nguồn |
| `GuestGrantFingerprint` | `byte[]?` | Dấu vân tay quyền khách vãng lai, không lưu credential vào báo cáo |
| `Status` | `RefundDemoState` | Trạng thái theo bảng, xem mục 3; Order phải phân loại bằng evidence |
| `ProcessedAtUtc` | `DateTime?` | Thời điểm xử lý yêu cầu hoàn demo UTC |
| `ProcessedByUserId` | `int?` | Người xử lý yêu cầu hoàn demo |
| `Note` | `string?` | Ghi chú |
| `RowVersion` | `byte[]` | Token concurrency SQL Server, không phải thời gian |

### tblBookingEmailOutbox — Email snapshot chờ xử lý

Nguồn: `Models/BookingWorkflow.cs`, class `tblBookingEmailOutbox`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `Guid` | Mã định danh của bảng |
| `BookingId` | `int` | Mã Booking liên quan |
| `EventType` | `BookingEmailEvent` | Loại email 1 xác nhận bàn, 2 hủy |
| `Recipient` | `string` | Email người nhận snapshot |
| `Subject` | `string` | Tiêu đề email snapshot |
| `HtmlBody` | `string` | Nội dung HTML email đã snapshot |
| `CreatedAtUtc` | `DateTime` | Thời điểm tạo UTC |
| `Status` | `OutboxState` | Trạng thái theo bảng, xem mục 3; Order phải phân loại bằng evidence |
| `AttemptCount` | `int` | Số lần thử gửi email |
| `LastAttemptAtUtc` | `DateTime?` | Lần gửi gần nhất UTC |
| `SentAtUtc` | `DateTime?` | Mốc SMTP chấp nhận gửi UTC |
| `LockedUntilUtc` | `DateTime?` | Hạn lease worker giữ thư UTC |
| `LastErrorCode` | `string?` | Mã lỗi gửi thư, không phải nội dung secret |
| `RowVersion` | `byte[]` | Token concurrency SQL Server, không phải thời gian |

### tblOrderPayment — Khoản thu Payment Ledger

Nguồn: `Models/OrderPayment.cs`, class `OrderPayment`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `Guid` | Mã định danh của bảng |
| `IdOrder` | `int` | Mã Order |
| `RequestIdempotencyKey` | `Guid` | Khóa chống xử lý lặp của Ledger/Adjustment |
| `PaymentMethod` | `LedgerMethod` | Nhãn/enum phương thức theo bảng |
| `PaymentProvider` | `LedgerProvider` | Provider Ledger None/Vnpay |
| `Status` | `LedgerStatus` | Trạng thái theo bảng, xem mục 3; Order phải phân loại bằng evidence |
| `Amount` | `int` | Số tiền của bản ghi; xem nghiệp vụ bảng |
| `Currency` | `string` | Loại tiền; ràng buộc VND trong Ledger/VNPAY |
| `GoodsSnapshot` | `int` | Snapshot tổng tiền món |
| `PromotionSnapshot` | `int` | Snapshot tiền giảm khuyến mãi |
| `RedeemSnapshot` | `int` | Snapshot tiền đổi điểm |
| `PointsSnapshot` | `int` | Snapshot điểm đổi |
| `PayableSnapshot` | `int` | Snapshot nghĩa vụ phải trả sau giảm giá/điểm |
| `ActorId` | `int` | Người thực hiện |
| `CreatedAtUtc` | `DateTime` | Thời điểm tạo UTC |
| `ConfirmedAtUtc` | `DateTime?` | Thời điểm xác nhận UTC; ý nghĩa theo bảng |
| `Evidence` | `string?` | Bằng chứng xác nhận/điều chỉnh khoản thu |
| `IsDisputed` | `bool` | Cờ tranh chấp |
| `RefundedAtUtc` | `DateTime?` | Mốc khóa do hoàn tiền của receipt UTC |
| `ReconciledAtUtc` | `DateTime?` | Mốc receipt đã đối soát UTC |
| `ClosedAtUtc` | `DateTime?` | Thời điểm khóa/đóng receipt UTC |
| `RowVersion` | `byte[]` | Token concurrency SQL Server, không phải thời gian |

### tblOrderPaymentAdjustment — Audit đổi phương thức receipt Ledger

Nguồn: `Models/OrderPayment.cs`, class `OrderPaymentAdjustment`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `Guid` | Mã định danh của bảng |
| `IdOrderPayment` | `Guid` | Mã receipt Ledger |
| `IdOrder` | `int` | Mã Order |
| `RequestIdempotencyKey` | `Guid` | Khóa chống xử lý lặp của Ledger/Adjustment |
| `Revision` | `int` | Phiên bản lịch sử điều chỉnh |
| `BeforeMethod` | `LedgerMethod` | Phương thức trước điều chỉnh |
| `AfterMethod` | `LedgerMethod` | Phương thức sau điều chỉnh |
| `Amount` | `int` | Số tiền của bản ghi; xem nghiệp vụ bảng |
| `ActorId` | `int` | Người thực hiện |
| `AdjustedAtUtc` | `DateTime` | Thời điểm điều chỉnh UTC |
| `OriginalConfirmedAtUtc` | `DateTime` | Mốc xác nhận receipt gốc để tính 60 phút |
| `Reason` | `string` | Lý do hủy/điều chỉnh/hoàn theo bảng |
| `Evidence` | `string` | Bằng chứng xác nhận/điều chỉnh khoản thu |

### tblArea — Khu vực của chi nhánh

Nguồn: `Models/tblArea.cs`, class `tblArea`; PK: `IdArea`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdArea` | `int` | Mã khu vực |
| `AreaName` | `string?` | Tên khu vực |
| `IdBranch` | `int?` | Mã chi nhánh |
| `isActive` | `bool` | Cờ hoạt động |
| `Description` | `string?` | Mô tả |

### tblBooking — Yêu cầu đặt bàn và vòng đời phục vụ

Nguồn: `Models/tblBooking.cs`, class `tblBooking`; PK: `IdBooking`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdBooking` | `int` | Mã Booking |
| `IdCustomer` | `int?` | Mã hồ sơ khách |
| `IdBranch` | `int?` | Mã chi nhánh |
| `Email` | `string?` | Email liên hệ; RestaurantInfo map cột Emai |
| `IdTable` | `int?` | Mã bàn; không mặc định mọi trường tên này đều có FK |
| `BookingDate` | `DateTime` | Ngày đặt bàn, kết hợp TimeSlot thành lịch local |
| `TimeSlot` | `string?` | Giờ hẹn local hoặc chuỗi khoảng lịch sử |
| `NumberGuests` | `int?` | Số khách |
| `PrePayment` | `int?` | Khoản đặt trước trên Booking; cần giải quyết khi đóng/hủy |
| `Note` | `string?` | Ghi chú |
| `isActive` | `bool` | Cờ hoạt động |
| `IdStatus` | `int?` | Mã trạng thái danh mục; phân biệt theo bảng |
| `ServiceStartedAtUtc` | `DateTime?` | Mốc thực tế bắt đầu phục vụ UTC |
| `ServiceEndedAtUtc` | `DateTime?` | Mốc thực tế kết thúc phục vụ UTC |
| `FinishedByUserId` | `int?` | Người kết thúc phục vụ Booking |

### tblBooking_status — Danh mục trạng thái Booking

Nguồn: `Models/tblBooking_status.cs`, class `tblBooking_status`; PK: `IdStatus`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdStatus` | `int` | Mã trạng thái danh mục; phân biệt theo bảng |
| `StatusName` | `string?` | Tên trạng thái danh mục |
| `isActive` | `bool` | Cờ hoạt động |
| `Description` | `string?` | Mô tả |

### tblBranch — Chi nhánh nhà hàng

Nguồn: `Models/tblBranch.cs`, class `tblBranch`; PK: `IdBranch`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdBranch` | `int` | Mã chi nhánh |
| `BranchName` | `string?` | Tên chi nhánh |
| `Address` | `string?` | Địa chỉ |
| `PhoneNumber` | `string?` | Điện thoại liên hệ |
| `Email` | `string?` | Email liên hệ; RestaurantInfo map cột Emai |
| `Description` | `string?` | Mô tả |
| `IsActive` | `bool` | Cờ hoạt động |

### tblContact — Liên hệ của khách

Nguồn: `Models/tblContact.cs`, class `tblContact`; PK: `IdContact`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdContact` | `int` | Mã liên hệ |
| `Name` | `string?` | Tên chương trình/người gửi theo bảng |
| `Phone` | `string?` | Điện thoại người gửi |
| `Email` | `string?` | Email liên hệ; RestaurantInfo map cột Emai |
| `Message` | `string?` | Nội dung liên hệ |
| `IsRead` | `bool` | Liên hệ đã đọc |
| `CreatedDate` | `DateTime?` | Ngày tạo kiểu lịch sử; có đường ghi local |
| `CreatedBy` | `string?` | Thông tin người tạo nội dung |
| `ModifiedDate` | `DateTime?` | Ngày sửa nội dung |
| `ModifiedBy` | `string?` | Thông tin người sửa nội dung |

### tblCustomer — Hồ sơ khách, có thể không gắn tài khoản

Nguồn: `Models/tblCustomer.cs`, class `tblCustomer`; PK: `IdCustomer`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdCustomer` | `int` | Mã hồ sơ khách |
| `IdUser` | `int?` | Mã tài khoản |
| `FullName` | `string?` | Họ tên khách |
| `Avatar` | `string?` | Đường dẫn ảnh đại diện |
| `PhoneNumber` | `string?` | Điện thoại liên hệ |
| `Email` | `string?` | Email liên hệ; RestaurantInfo map cột Emai |
| `Address` | `string?` | Địa chỉ |
| `LastLogin` | `DateTime?` | Lần đăng nhập gần nhất |
| `IsActive` | `bool` | Cờ hoạt động |

### tblMembershipCard — Thẻ và số dư điểm

Nguồn: `Models/tblMembershipCard.cs`, class `tblMembershipCard`; PK: `IdCard`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdCard` | `int` | Mã thẻ thành viên |
| `IdCustomer` | `int` | Mã hồ sơ khách |
| `CardNumber` | `string` | Số thẻ thành viên |
| `Points` | `int` | Số dư điểm thẻ hoặc số điểm biến động theo bảng |
| `Status` | `string` | Trạng thái theo bảng, xem mục 3; Order phải phân loại bằng evidence |
| `CreatedDate` | `DateTime` | Ngày tạo kiểu lịch sử; có đường ghi local |

### tblMenu — Menu điều hướng website

Nguồn: `Models/tblMenu.cs`, class `tblMenu`; PK: `IdMenu`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdMenu` | `int` | Mã menu điều hướng |
| `Title` | `string?` | Tiêu đề/tên nội dung |
| `Alias` | `string?` | Bí danh/slug |
| `Description` | `string?` | Mô tả |
| `Levels` | `int?` | Cấp menu điều hướng |
| `ParentId` | `int?` | Mã menu cha dạng scalar; không tự khẳng định có FK |
| `Position` | `int?` | Vị trí menu điều hướng |
| `CreatedDate` | `DateTime?` | Ngày tạo kiểu lịch sử; có đường ghi local |
| `CreatedBy` | `string?` | Thông tin người tạo nội dung |
| `ModifiedDate` | `DateTime?` | Ngày sửa nội dung |
| `ModifiedBy` | `string?` | Thông tin người sửa nội dung |
| `IsActive` | `bool` | Cờ hoạt động |
| `UrlPath` | `string?` | Đường dẫn menu điều hướng |

### tblMenuCategory — Nhóm món

Nguồn: `Models/tblMenuCategory.cs`, class `tblMenuCategory`; PK: `IdCategory`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdCategory` | `int` | Mã nhóm món |
| `Title` | `string?` | Tiêu đề/tên nội dung |
| `Alias` | `string?` | Bí danh/slug |
| `Description` | `string?` | Mô tả |
| `Image` | `string?` | Đường dẫn ảnh |
| `IsActive` | `bool` | Cờ hoạt động |

### tblMenuItem — Danh mục món/giá hiện hành

Nguồn: `Models/tblMenuItem.cs`, class `tblMenuItem`; PK: `IdMenuItem`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdMenuItem` | `int` | Mã món ăn |
| `Title` | `string?` | Tiêu đề/tên nội dung |
| `Alias` | `string?` | Bí danh/slug |
| `Description` | `string?` | Mô tả |
| `Price` | `int` | Đơn giá danh mục/giỏ hàng theo lớp |
| `PriceCost` | `int` | Giá vốn danh mục hiện tại, int VND |
| `Image` | `string?` | Đường dẫn ảnh |
| `IdCategory` | `int` | Mã nhóm món |
| `CreatedDate` | `DateTime?` | Ngày tạo kiểu lịch sử; có đường ghi local |
| `CreatedBy` | `string?` | Thông tin người tạo nội dung |
| `ModifiedDate` | `DateTime?` | Ngày sửa nội dung |
| `ModifiedBy` | `string?` | Thông tin người sửa nội dung |
| `IsActive` | `bool` | Cờ hoạt động |
| `PriceSale` | `int?` | Đơn giá sale danh mục hoặc giá bán snapshot của dòng Order |
| `Quantity` | `int` | Số lượng món danh mục hoặc dòng bán theo bảng |
| `Star` | `int` | Giá trị sao trong danh mục; không tự khẳng định là trung bình review |
| `Detail` | `string?` | Nội dung chi tiết |

### tblMenuReview — Đánh giá món chờ duyệt/đã duyệt

Nguồn: `Models/tblMenuReview.cs`, class `tblMenuReview`; PK: `IdMenuReview`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdMenuReview` | `int` | Mã đánh giá món |
| `IdMenuItem` | `int` | Mã món ăn |
| `Name` | `string?` | Tên chương trình/người gửi theo bảng |
| `Phone` | `string?` | Điện thoại người gửi |
| `Rating` | `int?` | Điểm đánh giá khách gửi |
| `Detail` | `string?` | Nội dung chi tiết |
| `CreatedDate` | `DateTime?` | Ngày tạo kiểu lịch sử; có đường ghi local |
| `CreatedBy` | `string?` | Thông tin người tạo nội dung |
| `Image` | `string?` | Đường dẫn ảnh |
| `IsActive` | `bool` | Cờ hoạt động |

### tblMomoPayment — Attempt và bằng chứng MoMo

Nguồn: `Models/tblMomoPayment.cs`, class `tblMomoPayment`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `long` | Mã định danh của bảng |
| `IdOrder` | `int` | Mã Order |
| `PartnerCode` | `string` | Mã merchant MoMo |
| `RequestId` | `string` | Mã yêu cầu provider |
| `MomoOrderId` | `string` | Mã đơn phía MoMo |
| `OrderInfo` | `string` | Mô tả giao dịch provider |
| `ExtraData` | `string` | Dữ liệu bổ sung provider; không xuất giá trị trong audit |
| `PaymentMethod` | `string` | Nhãn/enum phương thức theo bảng |
| `Amount` | `long` | Số tiền của bản ghi; xem nghiệp vụ bảng |
| `OrderTotal` | `int` | Snapshot giá trị đơn dùng xác minh MoMo |
| `RedeemPoints` | `int` | Snapshot số điểm dùng trong attempt MoMo |
| `RedeemAmount` | `int` | Tiền giảm do đổi điểm, tách tiền giảm khuyến mãi |
| `State` | `MomoPaymentState` | Enum trạng thái của đúng loại bảng, xem mục 3 |
| `TransId` | `long?` | Mã giao dịch MoMo |
| `ResultCode` | `int?` | Mã kết quả MoMo |
| `CreatedAt` | `DateTime` | Thời điểm tạo attempt MoMo UTC |
| `CompletedAt` | `DateTime?` | Thời điểm kết thúc attempt MoMo; đường ghi dùng UTC |
| `PayUrl` | `string?` | URL thanh toán provider; không đưa giá trị vào báo cáo |

### tblOrder — Đơn món, snapshot tiền và dấu settlement/Void

Nguồn: `Models/tblOrder.cs`, class `tblOrder`; PK: `IdOrder`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdOrder` | `int` | Mã Order |
| `IdCustomer` | `int?` | Mã hồ sơ khách |
| `IdBooking` | `int?` | Mã Booking |
| `IdTable` | `int?` | Mã bàn; không mặc định mọi trường tên này đều có FK |
| `IdUser` | `int?` | Mã tài khoản |
| `OrderDate` | `DateTime` | Ngày tạo Order; CLR không nullable |
| `TimeIn` | `DateTime?` | Mốc vào legacy trên Order, không thay ServiceStartedAtUtc |
| `TimeOut` | `DateTime?` | Mốc ra legacy trên Order, không tự chứng minh Booking đã kết thúc |
| `TotalCost` | `int?` | Tiền thanh toán header luồng cũ, không phải cost món |
| `OriginalAmount` | `int?` | Tổng theo giá gốc món; không phải giá vốn |
| `TotalAmount` | `int?` | Tổng tiền món theo giá bán snapshot trước giảm |
| `RedeemAmount` | `int?` | Tiền giảm do đổi điểm, tách tiền giảm khuyến mãi |
| `PointsRedeemed` | `int?` | Điểm đổi trên Order |
| `PointsEarned` | `int?` | Điểm tích từ Order |
| `PaymentMethod` | `string?` | Nhãn/enum phương thức theo bảng |
| `PaymentTime` | `DateTime?` | Thời điểm settlement Order; có giá trị chưa đủ chứng minh Paid |
| `Status` | `int?` | Trạng thái theo bảng, xem mục 3; Order phải phân loại bằng evidence |
| `Notes` | `string?` | Ghi chú Order |
| `IsPristineDraft` | `bool?` | Dấu đơn nháp rỗng đủ điều kiện đặc thù; hiện là bool nullable |
| `VoidedAtUtc` | `DateTime?` | Mốc Void UTC |
| `VoidedByUserId` | `int?` | Người Void, không tự suy diễn FK từ tên cột |
| `VoidReason` | `string?` | Lý do Void có audit |

### tblOrder_cancelled — Lịch sử hủy Order legacy

Nguồn: `Models/tblOrder_cancelled.cs`, class `tblOrder_cancelled`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `int` | Mã định danh của bảng |
| `IdOrder` | `int?` | Mã Order |
| `CancelledBy` | `int?` | Người hủy Order |
| `Description` | `string?` | Mô tả |
| `CancelledTime` | `DateTime?` | Thời điểm hủy Order; cột SQL CancellDate |

### tblOrder_detail — Dòng món và snapshot giá bán/giá gốc/giá vốn

Nguồn: `Models/tblOrder_detail.cs`, class `tblOrder_detail`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `int` | Mã định danh của bảng |
| `IdOrder` | `int` | Mã Order |
| `IdMenuItem` | `int?` | Mã món ăn |
| `IdCombo` | `int?` | Mã Combo; chưa thấy entity Combo tương ứng |
| `Quantity` | `int?` | Số lượng món danh mục hoặc dòng bán theo bảng |
| `PriceSale` | `int?` | Đơn giá sale danh mục hoặc giá bán snapshot của dòng Order |
| `OriginalPrice` | `int?` | Đơn giá gốc snapshot của món |
| `Amount` | `int` | Số tiền của bản ghi; xem nghiệp vụ bảng |
| `UnitCostSnapshot` | `decimal?` | Giá vốn một đơn vị snapshot, decimal(10,0), NULL khi chưa biết |
| `CostSnapshotAtUtc` | `DateTime?` | Thời điểm chụp giá vốn UTC |

### tblOrderPromotion — Khuyến mãi đã chụp trên một Order

Nguồn: `Models/tblOrderPromotion.cs`, class `tblOrderPromotion`; PK: `IdOrder`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdOrder` | `int` | Mã Order |
| `IdPromotion` | `int` | Mã chương trình khuyến mãi |
| `IdBranchSnapshot` | `int` | Chi nhánh snapshot của khuyến mãi đơn |
| `PromotionCodeSnapshot` | `string` | Mã khuyến mãi đã chốt |
| `PromotionNameSnapshot` | `string` | Tên khuyến mãi đã chốt |
| `DiscountTypeSnapshot` | `PromotionDiscountType` | Snapshot loại giảm |
| `PercentValueSnapshot` | `decimal?` | Snapshot tỷ lệ phần trăm |
| `FixedAmountSnapshot` | `int?` | Snapshot mức giảm cố định |
| `MinOrderAmountSnapshot` | `int` | Snapshot tiền tối thiểu |
| `MaxDiscountAmountSnapshot` | `int?` | Snapshot trần giảm |
| `EligibleAmount` | `int` | Tiền đủ điều kiện giảm |
| `DiscountAmount` | `int` | Số tiền giảm khuyến mãi thực tế |
| `AppliedAtUtc` | `DateTime` | Thời điểm áp dụng mã UTC |
| `QuoteExpiresAtUtc` | `DateTime` | Hạn báo giá khuyến mãi UTC |
| `ConfirmedAtUtc` | `DateTime?` | Thời điểm xác nhận UTC; ý nghĩa theo bảng |
| `RowVersion` | `byte[]` | Token concurrency SQL Server, không phải thời gian |

### tblPaymentTender — Receipt Cash/ATM TEST demo cũ

Nguồn: `Models/tblPaymentTender.cs`, class `tblPaymentTender`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `Guid` | Mã định danh của bảng |
| `IdOrder` | `int` | Mã Order |
| `RequestKey` | `Guid` | Khóa chống gửi lặp yêu cầu |
| `Reference` | `string` | Tham chiếu khoản Tender |
| `Method` | `TenderMethod` | Phương thức Tender demo |
| `State` | `TenderState` | Enum trạng thái của đúng loại bảng, xem mục 3 |
| `IsTest` | `bool` | Khoản thu mô phỏng |
| `Amount` | `int` | Số tiền của bản ghi; xem nghiệp vụ bảng |
| `GoodsSnapshot` | `int` | Snapshot tổng tiền món |
| `PromotionSnapshot` | `int` | Snapshot tiền giảm khuyến mãi |
| `RedeemSnapshot` | `int` | Snapshot tiền đổi điểm |
| `PointsSnapshot` | `int` | Snapshot điểm đổi |
| `PayableSnapshot` | `int` | Snapshot nghĩa vụ phải trả sau giảm giá/điểm |
| `CreatedByUserId` | `int` | Tài khoản tạo khoản thu |
| `CreatedAtUtc` | `DateTime` | Thời điểm tạo UTC |
| `SucceededAtUtc` | `DateTime?` | Mốc khoản Tender thành công UTC |
| `RefundedAtUtc` | `DateTime?` | Mốc khóa do hoàn tiền của receipt UTC |
| `IsDisputed` | `bool` | Cờ tranh chấp |
| `RowVersion` | `byte[]` | Token concurrency SQL Server, không phải thời gian |

### tblPaymentMethodAdjustment — Audit đổi phương thức Tender cũ

Nguồn: `Models/tblPaymentTender.cs`, class `tblPaymentMethodAdjustment`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `Guid` | Mã định danh của bảng |
| `PaymentId` | `Guid` | Receipt Tender liên quan |
| `IdOrder` | `int` | Mã Order |
| `RequestKey` | `Guid` | Khóa chống gửi lặp yêu cầu |
| `Revision` | `int` | Phiên bản lịch sử điều chỉnh |
| `BeforeMethod` | `TenderMethod` | Phương thức trước điều chỉnh |
| `AfterMethod` | `TenderMethod` | Phương thức sau điều chỉnh |
| `Amount` | `int` | Số tiền của bản ghi; xem nghiệp vụ bảng |
| `ActorId` | `int` | Người thực hiện |
| `CreatedAtUtc` | `DateTime` | Thời điểm tạo UTC |
| `Reason` | `string` | Lý do hủy/điều chỉnh/hoàn theo bảng |
| `EvidenceReference` | `string?` | Tham chiếu bằng chứng điều chỉnh Tender |
| `BeforeState` | `TenderState` | Trạng thái trước điều chỉnh |
| `AfterState` | `TenderState` | Trạng thái sau điều chỉnh |

### tblPointHistory — Biến động điểm thành viên

Nguồn: `Models/tblPointHistory.cs`, class `tblPointHistory`; PK: `IdHistory`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdHistory` | `int` | Mã lịch sử điểm |
| `IdCard` | `int` | Mã thẻ thành viên |
| `ChangeType` | `string` | Loại biến động điểm Earn/Use |
| `Points` | `int` | Số dư điểm thẻ hoặc số điểm biến động theo bảng |
| `ReferenceId` | `int?` | Tham chiếu Order trong lịch sử điểm; không thấy FK Order khai báo |
| `CreatedDate` | `DateTime` | Ngày tạo kiểu lịch sử; có đường ghi local |

### tblPromotion — Chương trình khuyến mãi

Nguồn: `Models/tblPromotion.cs`, class `tblPromotion`; PK: `IdPromotion`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdPromotion` | `int` | Mã chương trình khuyến mãi |
| `Code` | `string` | Mã khuyến mãi |
| `Name` | `string` | Tên chương trình/người gửi theo bảng |
| `Description` | `string?` | Mô tả |
| `DiscountType` | `PromotionDiscountType` | Loại giảm phần trăm hoặc số tiền |
| `PercentValue` | `decimal?` | Tỷ lệ phần trăm giảm |
| `FixedAmount` | `int?` | Số tiền giảm cố định |
| `MinOrderAmount` | `int` | Tiền món tối thiểu áp dụng |
| `MaxDiscountAmount` | `int?` | Trần số tiền giảm |
| `MaxUsesPerCustomer` | `int?` | Hạn mức lượt mỗi khách |
| `MaxTotalUses` | `int?` | Hạn mức lượt toàn chương trình |
| `ApplyToAllBranches` | `bool` | Áp dụng toàn chuỗi hay danh sách chi nhánh |
| `StartAtUtc` | `DateTime` | Bắt đầu chương trình UTC |
| `EndAtUtc` | `DateTime` | Kết thúc chương trình UTC |
| `IsActive` | `bool` | Cờ hoạt động |
| `CreatedAtUtc` | `DateTime` | Thời điểm tạo UTC |
| `UpdatedAtUtc` | `DateTime?` | Thời điểm cập nhật UTC |
| `RowVersion` | `byte[]` | Token concurrency SQL Server, không phải thời gian |

### tblPromotionBranch — Phạm vi chi nhánh của chương trình

Nguồn: `Models/tblPromotionBranch.cs`, class `tblPromotionBranch`; PK: `IdPromotion, IdBranch`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdPromotion` | `int` | Mã chương trình khuyến mãi |
| `IdBranch` | `int` | Mã chi nhánh |

### tblPromotionUsage — Lượt khuyến mãi đang giữ/đã dùng/giải phóng

Nguồn: `Models/tblPromotionUsage.cs`, class `tblPromotionUsage`; PK: `IdOrder, IdPromotion`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdOrder` | `int` | Mã Order |
| `IdPromotion` | `int` | Mã chương trình khuyến mãi |
| `IdCustomer` | `int` | Mã hồ sơ khách |
| `State` | `PromotionUsageState` | Enum trạng thái của đúng loại bảng, xem mục 3 |
| `CreatedAtUtc` | `DateTime` | Thời điểm tạo UTC |
| `UpdatedAtUtc` | `DateTime` | Thời điểm cập nhật UTC |

### tblRestaurant_info — Thông tin nhà hàng dùng website/email

Nguồn: `Models/tblRestaurantInfo.cs`, class `tblRestaurantInfo`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `int` | Mã định danh của bảng |
| `ResName` | `string` | Tên nhà hàng |
| `Hotline1` | `string?` | Số liên hệ thứ nhất |
| `Hotline2` | `string?` | Số liên hệ thứ hai |
| `Email` | `string?` | Email liên hệ; RestaurantInfo map cột Emai |
| `Logo` | `string?` | Đường dẫn logo |
| `OpeningDay` | `string?` | Ngày hoạt động |
| `OpenTime` | `TimeSpan?` | Giờ mở cửa |
| `CloseTime` | `TimeSpan?` | Giờ đóng cửa |
| `SortDescription` | `string?` | Mô tả ngắn, tên legacy |
| `LogDescription` | `string?` | Mô tả dài; tên legacy, không phải application log |

### tblRole — Vai trò tài khoản

Nguồn: `Models/tblRole.cs`, class `tblRole`; PK: `IdRole`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdRole` | `int` | Mã vai trò |
| `RoleName` | `string` | Tên vai trò |
| `Description` | `string?` | Mô tả |

### tblRolePermission — Grant theo vai trò

Nguồn: `Models/tblRolePermission.cs`, class `tblRolePermission`; PK: `IdRole, PermissionKey`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdRole` | `int` | Mã vai trò |
| `PermissionKey` | `string` | Mã quyền trong PermissionCatalog |
| `IsAllowed` | `bool` | Cho phép quyền thao tác |

### tblSlider — Banner trang chủ

Nguồn: `Models/tblSlider.cs`, class `tblSlider`; PK: `IdSlider`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdSlider` | `int` | Mã banner |
| `ImagePath` | `string` | Đường dẫn ảnh banner |
| `Title` | `string?` | Tiêu đề/tên nội dung |
| `Description` | `string?` | Mô tả |
| `IsActive` | `bool` | Cờ hoạt động |
| `DisplayOrder` | `int?` | Thứ tự banner |
| `CreatedDate` | `DateTime` | Ngày tạo kiểu lịch sử; có đường ghi local |

### tblTables — Bàn vật lý

Nguồn: `Models/tblTable.cs`, class `tblTable`; PK: `IdTable`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdTable` | `int` | Mã bàn; không mặc định mọi trường tên này đều có FK |
| `TableName` | `string?` | Tên/mã hiển thị bàn |
| `IdArea` | `int?` | Mã khu vực |
| `IdType` | `int?` | Mã loại bàn |
| `IdStatus` | `int?` | Mã trạng thái danh mục; phân biệt theo bảng |
| `isActive` | `bool` | Cờ hoạt động |
| `Description` | `string?` | Mô tả |

### tblTable_status — Danh mục trạng thái bàn

Nguồn: `Models/tblTable_status.cs`, class `tblTable_status`; PK: `IdStatus`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdStatus` | `int` | Mã trạng thái danh mục; phân biệt theo bảng |
| `StatusName` | `string?` | Tên trạng thái danh mục |
| `isActive` | `bool` | Cờ hoạt động |
| `Description` | `string?` | Mô tả |

### tblTable_type — Loại bàn và sức chứa

Nguồn: `Models/tblTable_type.cs`, class `tblTable_type`; PK: `IdType`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdType` | `int` | Mã loại bàn |
| `TypeName` | `string?` | Tên loại bàn |
| `MaxSeats` | `int?` | Sức chứa bàn theo loại |
| `isActive` | `bool` | Cờ hoạt động |
| `Description` | `string?` | Mô tả |

### tblUser — Tài khoản đăng nhập

Nguồn: `Models/tblUser.cs`, class `tblUser`; PK: `IdUser`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdUser` | `int` | Mã tài khoản |
| `UserName` | `string` | Tên đăng nhập |
| `Password` | `string` | Chuỗi hash mật khẩu; chỉ mô tả cột, không đọc/ghi giá trị |
| `LastName` | `string?` | Họ/đệm |
| `FirstName` | `string?` | Tên người dùng |
| `Avatar` | `string?` | Đường dẫn ảnh đại diện |
| `PhoneNumber` | `string?` | Điện thoại liên hệ |
| `IdRole` | `int` | Mã vai trò |
| `LastLogin` | `DateTime?` | Lần đăng nhập gần nhất |
| `IsActive` | `bool` | Cờ hoạt động |
| `Description` | `string?` | Mô tả |

### tblUserBranch — Phân công nhân viên nhiều chi nhánh

Nguồn: `Models/tblUserBranch.cs`, class `tblUserBranch`; PK: `IdUser, IdBranch`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `IdUser` | `int` | Mã tài khoản |
| `IdBranch` | `int` | Mã chi nhánh |
| `IsActive` | `bool` | Cờ hoạt động |
| `AssignedAtUtc` | `DateTime` | Thời điểm phân công UTC |

### tblVnpayPayment — Attempt VNPAY gắn receipt Ledger

Nguồn: `Models/VnpayPayment.cs`, class `VnpayPayment`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `Guid` | Mã định danh của bảng |
| `OrderPaymentId` | `Guid` | Receipt Ledger liên kết |
| `IdOrder` | `int` | Mã Order |
| `CustomerUserId` | `int` | Tài khoản khởi tạo; tại quầy có thể là nhân viên |
| `TxnRef` | `string` | Mã tham chiếu attempt VNPAY unique |
| `TmnCode` | `string` | Mã merchant VNPAY; không phải HashSecret |
| `Environment` | `string` | Môi trường provider |
| `OrderInfo` | `string` | Mô tả giao dịch provider |
| `TransactionNo` | `string?` | Mã giao dịch VNPAY |
| `Amount` | `int` | Số tiền của bản ghi; xem nghiệp vụ bảng |
| `Currency` | `string` | Loại tiền; ràng buộc VND trong Ledger/VNPAY |
| `State` | `VnpayState` | Enum trạng thái của đúng loại bảng, xem mục 3 |
| `CreatedAtUtc` | `DateTime` | Thời điểm tạo UTC |
| `ExpiresAtUtc` | `DateTime` | Hạn attempt UTC |
| `ConfirmedAtUtc` | `DateTime?` | Thời điểm xác nhận UTC; ý nghĩa theo bảng |
| `IpnReceivedAtUtc` | `DateTime?` | Mốc nhận bằng chứng VNPAY; còn dùng cho QueryDR/SandboxReturn theo nguồn audit |
| `ResponseCode` | `string?` | Mã phản hồi VNPAY |
| `TransactionStatus` | `string?` | Mã trạng thái provider VNPAY |
| `ReviewReason` | `string?` | Mã/lý do cần kiểm tra giao dịch |
| `RowVersion` | `byte[]` | Token concurrency SQL Server, không phải thời gian |

### tblVnpayIpnEvent — Audit bằng chứng provider theo nguồn

Nguồn: `Models/VnpayPayment.cs`, class `VnpayIpnEvent`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `Guid` | Mã định danh của bảng |
| `VnpayPaymentId` | `Guid` | Attempt VNPAY liên quan |
| `Fingerprint` | `string` | Dấu vân tay chống xử lý bằng chứng trùng |
| `AmountMinor` | `long` | Số tiền đơn vị nhỏ VNPAY, không phải VND trực tiếp |
| `TransactionNo` | `string?` | Mã giao dịch VNPAY |
| `ResponseCode` | `string` | Mã phản hồi VNPAY |
| `TransactionStatus` | `string` | Mã trạng thái provider VNPAY |
| `ReceivedAtUtc` | `DateTime` | Thời điểm nhận bằng chứng UTC |
| `Outcome` | `string` | Kết quả xử lý bằng chứng/audit |

### tblVnpayRefund — Yêu cầu và kết quả Refund VNPAY

Nguồn: `Models/VnpayRefund.cs`, class `VnpayRefund`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `Guid` | Mã định danh của bảng |
| `RequestKey` | `Guid` | Khóa chống gửi lặp yêu cầu |
| `RequestId` | `string` | Mã yêu cầu provider |
| `VnpayPaymentId` | `Guid` | Attempt VNPAY liên quan |
| `OrderPaymentId` | `Guid` | Receipt Ledger liên kết |
| `IdOrder` | `int` | Mã Order |
| `Amount` | `int` | Số tiền của bản ghi; xem nghiệp vụ bảng |
| `CapturedSnapshot` | `int` | Số tiền đã thu snapshot làm giới hạn hoàn |
| `TransactionType` | `string` | Loại hoàn VNPAY 02 toàn phần / 03 một phần |
| `Reason` | `string` | Lý do hủy/điều chỉnh/hoàn theo bảng |
| `ActorId` | `int` | Người thực hiện |
| `CreatedAtUtc` | `DateTime` | Thời điểm tạo UTC |
| `State` | `VnpayRefundState` | Enum trạng thái của đúng loại bảng, xem mục 3 |
| `CompletedAtUtc` | `DateTime?` | Thời điểm hoàn tất UTC |
| `ResponseCode` | `string?` | Mã phản hồi VNPAY |
| `TransactionStatus` | `string?` | Mã trạng thái provider VNPAY |
| `ProviderTransactionNo` | `string?` | Mã giao dịch hoàn phía VNPAY |
| `RowVersion` | `byte[]` | Token concurrency SQL Server, không phải thời gian |

### tblVnpayRefundAudit — Audit hoàn và bút toán giảm doanh thu

Nguồn: `Models/VnpayRefund.cs`, class `VnpayRefundAudit`; PK: `Id`.

| Cột/property | CLR | Ý nghĩa |
|---|---|---|
| `Id` | `Guid` | Mã định danh của bảng |
| `RefundId` | `Guid` | Mã yêu cầu hoàn |
| `Fingerprint` | `string` | Dấu vân tay chống xử lý bằng chứng trùng |
| `Outcome` | `string` | Kết quả xử lý bằng chứng/audit |
| `AmountDelta` | `int` | Biến động tiền audit; âm khi hoàn thành công |
| `RecordedAtUtc` | `DateTime` | Thời điểm ghi audit UTC |

## 6. Bộ khung Command Ledger riêng — chưa tích hợp website chính

Nguồn: Services/CommandLedger/CommandLedgerEntry.cs và CommandLedgerDbContext.cs. Hai bảng dưới đây thuộc DbContext riêng, không nằm trong 41 entity của KDContext. Không thấy Program.cs đăng ký hoặc Controller gọi executor; chưa có cơ sở giới thiệu như audit chung đã hoạt động cho mọi nghiệp vụ.

| Bảng | Cột và ý nghĩa | Khóa |
|---|---|---|
| CommandLedgerEntry | Id: mã long; Environment: môi trường; BusinessNamespace: phạm vi lệnh; CommandId: GUID chống lặp; Action/Step: hành động/bước; ActorKind/ActorId: loại/người thực hiện; AuthorityRevision: phiên bản thẩm quyền; TargetType/TargetId: đối tượng; PayloadVersion/PayloadDigest: phiên bản/hash payload; CorrelationId: liên kết trace; ResultTargetId/ResultVersion: kết quả bền vững; RecordedAtUtc: DateTimeOffset UTC | PK Id; unique Environment/BusinessNamespace/CommandId |
| CommandAuditChange | CommandLedgerEntryId: lệnh cha; Sequence: thứ tự; CorrelationId: trace; TargetType/TargetId: đối tượng; Field: enum trường thay đổi; Before/After: giá trị long nullable trước/sau | PK (CommandLedgerEntryId,Sequence); FK lệnh cha NoAction |

Executor/SqlCommandLedgerStore có transaction và khóa ứng dụng SQL; CanonicalPayload chuẩn hóa payload, Context chặn sửa/xóa audit. Sự có mặt của khung này không chứng minh nó đang bảo vệ các endpoint kinh doanh.

## 7. Bản đồ mở code theo file

Mỗi hàng dưới đây chỉ tới mã tự xây dựng. Entity đã giải thích ở mục 5; file mapping ở dưới. Danh sách method là các điểm mở nhanh, không thay thế toàn bộ nội dung file. Một file tồn tại nhưng chưa thấy caller được ghi riêng; không gán tính năng runtime chỉ từ tên file.

### Controllers

| Đường dẫn | Vai trò | Class/method hoặc chức năng liên quan |
|---|---|---|
| `Controllers/AboutController.cs` | Giới thiệu nhà hàng qua dữ liệu hiện có | `Index` |
| `Controllers/AccountController.cs` | Đăng nhập/đăng ký/hồ sơ/đổi mật khẩu/thẻ | `Login, Register, Profile, EnrollMembership, ChangePassword, Logout, AccessDenied` |
| `Controllers/CartController.cs` | Cart, Draft, Checkout, tạo Booking/Order và thanh toán khách | `Index, PreviewPromotion, AddToCart, RemoveFromCart, UpdateQuantity, PlaceOrder, BookingCheckout, ApplyDraftPromotion; xem thêm trong file` |
| `Controllers/ContactController.cs` | Liên hệ khách / xử lý liên hệ ở Area Admin | `Index` |
| `Controllers/HomeController.cs` | Trang chủ/địa điểm; bản Area Admin là thống kê/CSV | `Index, Privacy, Menu, StoreLocator, Error` |
| `Controllers/MenuController.cs` | Khách xem món/đánh giá; bản Area Admin quản lý navigation | `Index, Details, CreateReview` |
| `Controllers/ReservationsController.cs` | Danh sách/chi tiết/hủy Booking của chính khách | `Index, Details, Cancel` |
| `Controllers/VnpayController.cs` | Khởi tạo/Return/IPN/Query VNPAY website | `Index, Start, Ipn, Return, ReturnQuery, Query` |

### Areas/Admin/Controllers

| Đường dẫn | Vai trò | Class/method hoặc chức năng liên quan |
|---|---|---|
| `Areas/Admin/Controllers/BookController.cs` | POS, khách vãng lai và lịch sử | `Index, History, CreateWalkIn` |
| `Areas/Admin/Controllers/BookingsController.cs` | Booking, phân bàn/check-in, Order/món/thu tiền/Void/finish/hóa đơn | `CancelInternalTestOrder3043, Index, Counter, CounterQuote, Create, AssignTable, CheckIn, CompleteOrder; xem thêm trong file` |
| `Areas/Admin/Controllers/BookingWorkflowController.cs` | Confirmation/Outbox và hoàn demo theo quyền | `Index, RetryEmail, ProcessRefund` |
| `Areas/Admin/Controllers/BranchController.cs` | Quản lý chi nhánh có scope | `Index, Create, Edit, ToggleStatus, Delete` |
| `Areas/Admin/Controllers/ContactController.cs` | Liên hệ khách / xử lý liên hệ ở Area Admin | `Index, ToggleRead, Delete` |
| `Areas/Admin/Controllers/CustomerController.cs` | Hồ sơ khách và thẻ/lịch sử | `Index, Create, Edit, Details, ToggleStatus` |
| `Areas/Admin/Controllers/EmployeeController.cs` | Tài khoản nhân viên, role/trạng thái | `Index, Create, Edit, Details, ToggleStatus` |
| `Areas/Admin/Controllers/HomeController.cs` | Trang chủ/địa điểm; bản Area Admin là thống kê/CSV | `HomeController, Index, Export, Csv, Normalize` |
| `Areas/Admin/Controllers/MenuCategoryController.cs` | Nhóm món | `Index, Create, Update, Delete` |
| `Areas/Admin/Controllers/MenuController.cs` | Khách xem món/đánh giá; bản Area Admin quản lý navigation | `Index, Create, Edit, Delete, IsActive` |
| `Areas/Admin/Controllers/MenuItemController.cs` | Danh mục món, giá và ảnh | `Index, Create, Edit, Delete, IsActive` |
| `Areas/Admin/Controllers/MenuReviewController.cs` | Duyệt/ẩn/xóa review | `Index, ToggleStatus, Delete` |
| `Areas/Admin/Controllers/MomoPaymentsController.cs` | Danh sách/đối soát MoMo có phân quyền | `MomoPaymentsController, Index, Reconcile` |
| `Areas/Admin/Controllers/PaymentDeskController.cs` | Cash/ATM TEST demo và audit cũ | `Index, Collect, Resolve, Adjust` |
| `Areas/Admin/Controllers/PaymentLedgerController.cs` | Thu nhiều khoản, Adjustment và QR VNPAY | `Index, Confirm, Adjust, Vnpay, VnpayQr, VnpayQuery` |
| `Areas/Admin/Controllers/PromotionController.cs` | CRUD/phạm vi/hạn mức chương trình | `OnActionExecutionAsync, Index, Details, Create, Edit, ToggleStatus, Delete` |
| `Areas/Admin/Controllers/RestaurantInfoController.cs` | Thông tin nhà hàng legacy | `Index, Save` |
| `Areas/Admin/Controllers/RoleController.cs` | Grant quyền theo Role | `Index, Edit` |
| `Areas/Admin/Controllers/SliderController.cs` | Banner | `Index, Create, Edit, Delete, IsActive` |
| `Areas/Admin/Controllers/TablesController.cs` | Danh sách bàn/khu vực và cập nhật có policy | `Index, UpdateStatus, Create, Edit, CreateArea` |
| `Areas/Admin/Controllers/UserBranchController.cs` | Phân công/thu hồi chi nhánh | `Index, Edit` |
| `Areas/Admin/Controllers/VnpayTransactionsController.cs` | Giao dịch/QueryDR/Refund VNPAY Admin | `Index, Details, Query, Refund` |

### Services

| Đường dẫn | Vai trò | Class/method hoặc chức năng liên quan |
|---|---|---|
| `Services/BookingAccess.cs` | Truy vấn Booking theo ownership khách | `GrantCreated, Own, CanReadAsync` |
| `Services/BookingBranchAccess.cs` | Giới hạn chi nhánh cho nghiệp vụ Booking/Admin | `ScopedBranches, ReadableBranches, GetAuthorizedUserIdAsync` |
| `Services/BookingCancellationPolicy.cs` | Chính sách khách yêu cầu/No-show trước phục vụ | `CanRequest` |
| `Services/BookingEmailDispatcher.cs` | Claim/gửi/cập nhật Outbox; chứa BookingEmailWorker | `DispatchOneAsync, RetryAsync` |
| `Services/BookingFinancialEvidence.cs` | Kiểm chứng tiền/receipt/points, phân loại Order | `BookingFinancialEvidence, PointEntry` |
| `Services/BookingNotificationService.cs` | Facade enqueue email, không gửi SMTP trong transaction | `SendTableAssignmentEmailAsync, SendBookingCancelledEmailAsync` |
| `Services/BookingOperations.cs` | Phân loại/lọc danh sách công việc Booking | `Prioritize, Filter` |
| `Services/BookingOrderCreation.cs` | Stage Order đầu/bổ sung đúng transaction | `BookingOrderCreation` |
| `Services/BookingOrderGuards.cs` | Vòng đời Booking và trạng thái sẵn sàng tài chính | `GetBookingLifecycle, CanEditBooking, GetOrderReadiness, CanEditOrder, CanStartPayment, HasOutstandingObligations, CanCreateAdditionalOrder, CanFinishBooking` |
| `Services/BookingOrderIdentity.cs` | Chọn đúng Order của Booking, chặn liên kết sai | `ResolveAsync` |
| `Services/BookingReadModels.cs` | Projection Booking/Order cho khách | `OrdersAsync, State` |
| `Services/BookingSelfCancelDecision.cs` | Contract quyết định policy và exception có mã | `BookingSelfCancelDecision, BookingSelfCancelDeniedException` |
| `Services/BookingSelfCancellationService.cs` | Policy và transaction khách tự hủy | `DenialAsync, EvaluateAsync, CancelAsync` |
| `Services/BookingWorkflowJournal.cs` | Confirmation + Outbox snapshot nguyên tử | `ConfirmAsync, EnqueueAsync, EnsureRefundAsync, ReceiptMatches, LateReceiptAsync` |
| `Services/CommandLedger/CanonicalPayload.cs` | Chuẩn hóa và hash payload lệnh, khung chưa gắn web | `Digest` |
| `Services/CommandLedger/CommandLedgerDbContext.cs` | Mapping hai bảng command/audit riêng | `CommandLedgerDbContext, SaveChanges, SaveChangesAsync` |
| `Services/CommandLedger/CommandLedgerEntry.cs` | Entity lệnh và typed audit, không phải receipt | `Create` |
| `Services/CommandLedger/CommandLedgerExecutor.cs` | Orchestrator transaction/idempotency lệnh | `ExecuteAsync, ResolveAsync` |
| `Services/CommandLedger/LedgerContracts.cs` | Contract/enum/action/typed change của khung command | `CommandKey, LedgerIdentifier, AuditTarget, TypedChange` |
| `Services/CommandLedger/SqlCommandLedgerStore.cs` | SQL transaction/store và khóa lệnh | `BeginAsync, FindAsync, SaveAsync, RollbackAsync, CommitAsync, DisposeAsync` |
| `Services/IBookingNotificationService.cs` | Contract enqueue thông báo Booking | `IBookingNotificationService` |
| `Services/IEmailSender.cs` | Contract sender/kết quả gửi email | `IEmailSender, EmailDeliveryResult` |
| `Services/IMembershipService.cs` | Contract nghiệp vụ thẻ/điểm | `IMembershipService` |
| `Services/IMomoPaymentService.cs` | Contract giao tiếp MoMo | `IMomoPaymentService` |
| `Services/InternalTestOrder3043Cancellation.cs` | Ngoại lệ nội bộ có guard ID cụ thể, không phải policy chung | `CancelAsync` |
| `Services/IStatisticsPaymentSchema.cs` | Contract nhận diện schema thanh toán cho thống kê | `IStatisticsPaymentSchema` |
| `Services/MembershipService.cs` | Thẻ, số dư, đổi/tích điểm và history | `CalculateEarnablePoints, ConvertPointsToAmount, ConvertAmountToPoints, GetCardByCustomerIdAsync, EnrollCustomerAsync, RedeemPointsAsync, AwardPointsAsync` |
| `Services/Models/MomoPaymentModels.cs` | DTO request/response/callback MoMo | `MomoPaymentRequest, MomoPaymentResult, MomoQueryResult, MomoCreatePaymentResponse` |
| `Services/Models/MomoResultCodes.cs` | Phân loại mã kết quả MoMo | `IsSuccess, IsFinalFailure` |
| `Services/MomoPaymentService.cs` | Giao tiếp MoMo, ký/xác minh protocol | `ConfigurationError, ValidateCallback, CreatePaymentAsync, QueryPaymentAsync` |
| `Services/MomoSettlementService.cs` | Settlement chung và kiểm tra/đối soát MoMo | `MomoSettlementService, PaymentStoreAvailableAsync, IsClosed, HasOutstandingAsync, Matches, FindVerifiedAsync, ProcessAsync, ReconcileAsync; xem thêm trong file` |
| `Services/OrderAccess.cs` | Quyền sở hữu Order kể cả grant Session khách | `GrantCreatedOrder, RevokeAccountOrdersAsync, CanAccessAsync` |
| `Services/OrderItemEditGuard.cs` | Điều kiện sửa món | `OpenAsync, BlockReasonAsync, CommitAsync, DisposeAsync` |
| `Services/OrderMoneyDisplay.cs` | Projection tiền, không sửa snapshot để hiển thị | `BuildAsync` |
| `Services/OrderPaymentService.cs` | Receipt Ledger, partial settlement và Adjustment | `ConfirmAsync, AdjustAsync, ReadAsync` |
| `Services/OrderPromotionService.cs` | Áp/hủy mã trên Order và picker dùng chung | `ApplyAsync, RemoveAsync, RequireEditable, AssertEligibleProgram, PickerAsync` |
| `Services/OrderVoidPolicy.cs` | Pristine draft/Void và audit hợp lệ | `OrderVoidPolicy` |
| `Services/PaymentAdjustmentPolicy.cs` | Quyền, trạng thái và deadline 60 phút | `Evaluate` |
| `Services/PaymentDemoGate.cs` | Giới hạn môi trường/target demo Tender | `Allows, Outcome` |
| `Services/PaymentLedgerStore.cs` | Kiểm tra schema Ledger, đọc dấu Ledger | `AvailableAsync, Available, IsLedgerAsync, RequireLegacyAsync, HasObligationAsync` |
| `Services/PaymentLedgerSummary.cs` | Tổng phải thu/đã thu/giữ/còn thu và invariants | `Calculate` |
| `Services/PaymentSchemaVerificationCache.cs` | Cache inspection thành công theo store/connection/model, không cache DbContext | `VerifyAsync` |
| `Services/PaymentTransaction.cs` | Transaction và SQL lock Booking/Order/Card | `BeginAsync, LockOrderAsync, LockCardAsync` |
| `Services/PromotionCatalogService.cs` | CRUD, trạng thái và quote khuyến mãi | `ToUtc, ToLocal, Status, SaveAsync, SetActiveAsync, DeleteUnusedAsync, OffersAsync, QuoteAsync` |
| `Services/PromotionCustomerIdentity.cs` | Xác minh danh tính khách dùng mã | `RequireAsync` |
| `Services/PromotionSchema.cs` | Kiểm tra schema khuyến mãi trước sử dụng | `ReadAsync, RequireAsync` |
| `Services/PromotionUsageService.cs` | Hạn mức, giữ/đổi/giải phóng lượt | `CheckAvailableAsync, AssertLimitCanChangeAsync, AssertTotalCanChangeAsync, SummaryAsync, ReserveAsync, ReleaseAsync` |
| `Services/RestaurantStatisticsService.cs` | Truy vấn doanh thu/cost/lợi nhuận và bảng/chart | `Orders, Paid, InPeriod, TotalsAsync, Items, OrderRows, Daily, Methods; xem thêm trong file` |
| `Services/SmtpEmailSender.cs` | SMTP sender hiện có và phân loại kết quả | `SmtpEmailSender, SendEmailAsync, SendOutboxAsync` |
| `Services/StatisticsDateRange.cs` | Khoảng ngày và kỳ so sánh | `VietnamToday, Resolve, ToUtc` |
| `Services/TableAvailability.cs` | Một policy khoảng lịch/thực tế và tính lại trạng thái bàn | `Fits, ReadAsync, AvailableAsync, EffectiveStatus, RefreshAsync` |
| `Services/TenderPaymentService.cs` | Thu Cash/ATM TEST và điều chỉnh demo cũ | `CollectAsync, ResolveAsync, AdjustAsync` |
| `Services/TenderReadModels.cs` | DTO/bằng chứng Tender | `SummaryAsync` |
| `Services/TenderStore.cs` | Kiểm tra schema Tender | `AvailableAsync, Occupies, Matches, HasObligationAsync` |
| `Services/UserBranchService.cs` | Lưu phân công nhiều branch có version/guard | `Version, SaveAsync` |
| `Services/VnpayPaymentService.cs` | Attempt, settlement chung IPN/QueryDR/SandboxReturn và QR | `ReadAsync, StartAsync, StartCounterAsync, IpnAsync, AcceptSandboxReturnAsync, ReadCounterAsync, QueryCounterAsync, ReadReturnAsync; xem thêm trong file` |
| `Services/VnpayProtocol.cs` | URL/chữ ký/validation VNPAY | `Configuration, OutboundConfiguration, Canonical, Signature, BuildUrl, Verify` |
| `Services/VnpayQueryDrClient.cs` | HTTP QueryDR, xác minh phản hồi và limiter | `QueryAsync, TryBegin` |
| `Services/VnpayRefundClient.cs` | Protocol/HTTP Refund Sandbox, không retry mù | `ValidateConfiguration, SendAsync` |
| `Services/VnpayRefundService.cs` | Hạn mức/authorization/intent/kết quả hoàn | `RefundAsync, AssertEligible` |
| `Services/VnpayRefundStore.cs` | Schema Refund | `AvailableAsync, RequireAsync, Calculate` |
| `Services/VnpayStore.cs` | Schema VNPAY | `AvailableAsync, RequireAsync, EvidenceAsync, Matches` |

### Security

| Đường dẫn | Vai trò | Class/method hoặc chức năng liên quan |
|---|---|---|
| `Security/AccessControl.cs` | Quyền mặc định từ chối và branch scope hiện thời | `CurrentAsync, IsSuperAdmin, AllowedAsync, RouteAsync, LandingAsync, BranchesAsync` |
| `Security/AccountCookieEvents.cs` | Kiểm tra cookie/tài khoản/phiên | `Stamp, ValidatePrincipal` |
| `Security/AccountSessions.cs` | Session ID và epoch thu hồi trong cache | `CreateAsync, ValidAsync, RevokeUserAsync, RevokeAsync` |
| `Security/AdminAccessFilter.cs` | Chặn endpoint Area Admin không có quyền | `OnActionExecutionAsync` |
| `Security/AdminResourceAccess.cs` | Kiểm tra tài nguyên theo Order/Booking/branch | `AllowedAsync` |
| `Security/PermissionAuthorizeAttribute.cs` | Attribute yêu cầu quyền | `OnAuthorizationAsync` |
| `Security/PermissionCatalog.cs` | Danh mục module/action và trần quyền Role | `Known, GlobalOnly, RoleAllows, RoleAllowsPermission, Required` |
| `Security/PermissionPolicy.cs` | Authorization requirement/handler | `PermissionRequirement, PermissionHandler` |
| `Security/PermissionTagHelper.cs` | Ẩn/hiện UI theo quyền; không thay kiểm tra server | `ProcessAsync` |

### Utilities

| Đường dẫn | Vai trò | Class/method hoặc chức năng liên quan |
|---|---|---|
| `Utilities/BookingSchedule.cs` | Giờ Việt Nam, slot 30 phút, lịch 120 phút/early/no-show | `VietnamTime, RequireFuture, Appointment, Intersects, Overlaps, GetDefaultSlots` |
| `Utilities/BookingStatusHelper.cs` | Nhãn trạng thái Booking cho UI | `GetStatusName, GetBadgeClass, GetStatusKey` |
| `Utilities/Function.cs` | Helper tiện ích dùng chung; không phải nghiệp vụ độc lập | `TitleSlugGenerationAlias` |
| `Utilities/OrderMoney.cs` | Tính tiền snapshot, kiểm tra âm/tràn/khớp dòng | `CatalogPrice, SnapshotPrice, NonNegative, Product, Line, Sum, CartTotal, DetailTotal; xem thêm trong file` |
| `Utilities/OrderRevenue.cs` | Biểu thức nhận diện doanh thu/bằng chứng legacy | `RecordedAmount` |
| `Utilities/OrderSummaryHelper.cs` | Tổng hợp thông tin đơn | `FromOrder, FromBooking` |
| `Utilities/PermissionKeys.cs` | Hằng mã quyền | `Label` |
| `Utilities/PromotionMoney.cs` | Công thức/kiểm tra snapshot giảm giá | `Discount, AssertSnapshot, ConfirmForPayment, MatchesPayment` |
| `Utilities/RoleNames.cs` | Tên Role và nhóm nhân viên hợp lệ | `IsEmployee, IsKnown` |

### Options

| Đường dẫn | Vai trò | Class/method hoặc chức năng liên quan |
|---|---|---|
| `Options/BookingWorkflowOptions.cs` | Options bind từ section cấu hình BookingWorkflow; không chứa giá trị secret trong báo cáo | `BookingWorkflowOptions` |
| `Options/MomoOptions.cs` | Options bind từ section cấu hình Momo; không chứa giá trị secret trong báo cáo | `MomoOptions` |
| `Options/PaymentLedgerOptions.cs` | Options bind từ section cấu hình PaymentLedger; không chứa giá trị secret trong báo cáo | `PaymentLedgerOptions` |
| `Options/SmtpOptions.cs` | Options bind từ section cấu hình Smtp; không chứa giá trị secret trong báo cáo | `SmtpOptions` |
| `Options/VnpayOptions.cs` | Options bind từ section cấu hình Vnpay; không chứa giá trị secret trong báo cáo | `VnpayOptions, VnpayEndpointOptions` |

### Data

| Đường dẫn | Vai trò | Class/method hoặc chức năng liên quan |
|---|---|---|
| `Data/DbSeeder.cs` | Khởi tạo dữ liệu chỉ khi được bật, không chạy trong audit | `SeedAsync` |
| `Data/KDContextDesignFactory.cs` | DbContext cho EF design-time | `CreateDbContext` |

### Extensions

| Đường dẫn | Vai trò | Class/method hoặc chức năng liên quan |
|---|---|---|
| `Extensions/SessionExtensions.cs` | Lưu/đọc đối tượng JSON trong Session | `SetObjectAsJson` |

### ViewComponents

| Đường dẫn | Vai trò | Class/method hoặc chức năng liên quan |
|---|---|---|
| `ViewComponents/MenuItemViewComponent.cs` | Truy vấn và render component MenuItem | `InvokeAsync` |
| `ViewComponents/MenuTopViewComponent.cs` | Truy vấn và render component MenuTop | `InvokeAsync` |
| `ViewComponents/SliderViewComponent.cs` | Truy vấn và render component Slider | `InvokeAsync` |

### ViewModels

| Đường dẫn | Vai trò | Class/method hoặc chức năng liên quan |
|---|---|---|
| `ViewModels/AdminDashboardViewModel.cs` | Contract/form/projection AdminDashboard; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `CurrencyFormat` |
| `ViewModels/BookingCheckoutDraft.cs` | Contract/form/projection BookingCheckoutDraft; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `BookingCheckoutDraft` |
| `ViewModels/BookingManagementViewModel.cs` | Contract/form/projection BookingManagement; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `BookingManagementViewModel, BookingCardViewModel, BookingOrderItemViewModel, BookingInProgressViewModel` |
| `ViewModels/BookingReadViewModels.cs` | Contract/form/projection BookingRead; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `BookingConfirmationViewModel, BookingOrderReadViewModel, BookingPaymentAttemptViewModel, CustomerBookingHistoryViewModel` |
| `ViewModels/BookingWorkflowViewModel.cs` | Contract/form/projection BookingWorkflow; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `BookingWorkflowViewModel` |
| `ViewModels/BranchManagementViewModel.cs` | Contract/form/projection BranchManagement; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `BranchDashboardViewModel, BranchListItemViewModel, BranchFormModel` |
| `ViewModels/CartPageViewModel.cs` | Contract/form/projection CartPage; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `CartPageViewModel` |
| `ViewModels/ContactViewModels.cs` | Contract/form/projection Contact; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `ContactFormViewModel, ContactAdminListItemViewModel, ContactAdminIndexViewModel` |
| `ViewModels/CounterBookingViewModel.cs` | Contract/form/projection CounterBooking; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `CounterBookingViewModel` |
| `ViewModels/CustomerManagementViewModel.cs` | Contract/form/projection CustomerManagement; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `CustomerManagementViewModel, CustomerListItemViewModel, CustomerFormModel, CustomerDetailsViewModel` |
| `ViewModels/EmployeeManagementViewModel.cs` | Contract/form/projection EmployeeManagement; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `EmployeeManagementViewModel, EmployeeListItemViewModel, EmployeeFormModel, EmployeeDetailsViewModel` |
| `ViewModels/LoginViewModel.cs` | Contract/form/projection Login; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `LoginViewModel` |
| `ViewModels/MembershipCheckoutViewModel.cs` | Contract/form/projection MembershipCheckout; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `MembershipCheckoutViewModel` |
| `ViewModels/MenuDetailViewModel.cs` | Contract/form/projection MenuDetail; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `MenuDetailViewModel, MenuReviewViewModel, RatingBucketViewModel, MenuReviewAdminListItemViewModel` |
| `ViewModels/MenuManagementViewModel.cs` | Contract/form/projection MenuManagement; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `MenuManagementViewModel, MenuCategorySummaryViewModel, MenuItemRowViewModel, MenuCategoryFormModel` |
| `ViewModels/MenuPageViewModel.cs` | Contract/form/projection MenuPage; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `MenuPageViewModel` |
| `ViewModels/MomoReconciliationViewModel.cs` | Contract/form/projection MomoReconciliation; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `MomoReconciliationViewModel, MomoReconciliationRow` |
| `ViewModels/OrderMoneySummaryViewModel.cs` | Contract/form/projection OrderMoneySummary; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `OrderMoneySummaryViewModel` |
| `ViewModels/PaymentDeskViewModel.cs` | Contract/form/projection PaymentDesk; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `Method` |
| `ViewModels/PaymentLedgerPageViewModel.cs` | Contract/form/projection PaymentLedgerPage; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `Actor, Method` |
| `ViewModels/ProfileViewModel.cs` | Contract/form/projection Profile; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `ProfileViewModel, PointHistoryItem` |
| `ViewModels/PromotionManagementViewModel.cs` | Contract/form/projection PromotionManagement; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `Validate` |
| `ViewModels/RegisterViewModel.cs` | Contract/form/projection Register; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `RegisterViewModel` |
| `ViewModels/RestaurantInfoViewModel.cs` | Contract/form/projection RestaurantInfo; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `RestaurantInfoViewModel` |
| `ViewModels/RestaurantStatisticsViewModel.cs` | Contract/form/projection RestaurantStatistics; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `Money` |
| `ViewModels/RolePermissionManagementViewModel.cs` | Contract/form/projection RolePermissionManagement; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `RolePermissionManagementViewModel, RolePermissionCardViewModel, RolePermissionFormModel` |
| `ViewModels/StoreLocatorViewModel.cs` | Contract/form/projection StoreLocator; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `StoreLocatorViewModel, StoreBranchViewModel` |
| `ViewModels/TableManagementViewModel.cs` | Contract/form/projection TableManagement; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `TableManagementViewModel, TableCardViewModel, TableStatusOption, BranchGroupViewModel` |
| `ViewModels/UserBranchViewModel.cs` | Contract/form/projection UserBranch; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `UserBranchEmployeeRow, UserBranchEditModel` |
| `ViewModels/VnpayAdminViewModels.cs` | Contract/form/projection VnpayAdmin; không phải bảng EF, có mặt chưa chứng minh mọi lớp còn được sử dụng | `VnpayAdminRow, VnpayAdminList, VnpayAdminDetail` |

### Các partial DbContext

| Đường dẫn | Vai trò | Chức năng liên quan |
|---|---|---|
| `Models/KDContext.BookingWorkflow.cs` | Mapping confirmation/outbox/refund demo | Entity/PK/FK/CHECK/index và bảo vệ ghi nêu tại mục 4–5 |
| `Models/KDContext.CostSnapshots.cs` | SaveChanges bảo vệ Ledger và chụp giá vốn dòng mới | Entity/PK/FK/CHECK/index và bảo vệ ghi nêu tại mục 4–5 |
| `Models/KDContext.cs` | DbSet và mapping cơ sở | Entity/PK/FK/CHECK/index và bảo vệ ghi nêu tại mục 4–5 |
| `Models/KDContext.PaymentLedger.cs` | Receipt/Adjustment mapping, CHECK và bất biến | Entity/PK/FK/CHECK/index và bảo vệ ghi nêu tại mục 4–5 |
| `Models/KDContext.PaymentLedgerProtection.cs` | Guard các ghi receipt/audit trong SaveChanges | Entity/PK/FK/CHECK/index và bảo vệ ghi nêu tại mục 4–5 |
| `Models/KDContext.Promotions.cs` | Mapping chương trình/phạm vi/snapshot/usage | Entity/PK/FK/CHECK/index và bảo vệ ghi nêu tại mục 4–5 |
| `Models/KDContext.Tenders.cs` | Mapping Tender và method audit demo | Entity/PK/FK/CHECK/index và bảo vệ ghi nêu tại mục 4–5 |
| `Models/KDContext.UserBranches.cs` | Mapping User–Branch composite PK/default/index/FK | Entity/PK/FK/CHECK/index và bảo vệ ghi nêu tại mục 4–5 |
| `Models/KDContext.Vnpay.cs` | Mapping attempt/provider evidence | Entity/PK/FK/CHECK/index và bảo vệ ghi nêu tại mục 4–5 |
| `Models/KDContext.VnpayRefund.cs` | Mapping refund/audit và bảo vệ transition | Entity/PK/FK/CHECK/index và bảo vệ ghi nêu tại mục 4–5 |

### Views và Partial Views

Tên file dưới đây là file thực tế. Quy ước Index: danh sách/tổng quan; Create/Edit: form; Details: chi tiết. Mỗi nhóm tương ứng Controller cùng tên, trừ ngoại lệ được ghi rõ. CSS/JS trong View phục vụ hiển thị/tương tác, không thay guard phía server.

| Đường dẫn | Vai trò | Chức năng liên quan |
|---|---|---|
| `Areas/Admin/Views/` | `_ViewImports.cshtml`, `_ViewStart.cshtml` | _ViewStart chọn Layout; _ViewImports namespace/TagHelper |
| `Areas/Admin/Views/Book/` | `History.cshtml`, `Index.cshtml`, `InvoiceHistory.cshtml` | POS/lịch sử; InvoiceHistory là View, cần caller tương ứng chứ không mặc định route theo tên file |
| `Areas/Admin/Views/BookingWorkflow/` | `Index.cshtml` | Confirmation, email audit và refund demo |
| `Areas/Admin/Views/Bookings/` | `_BookingActionModals.cshtml`, `Counter.cshtml`, `CurrentOrder.cshtml`, `Details.cshtml`, `History.cshtml`, `Index.cshtml`, `Invoice.cshtml` | Quản lý Booking/Counter/CurrentOrder/Invoice và modal thao tác |
| `Areas/Admin/Views/Branch/` | `Create.cshtml`, `Edit.cshtml`, `Index.cshtml` | Render Branch theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/Contact/` | `Index.cshtml` | Render Contact theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/Customer/` | `Create.cshtml`, `Details.cshtml`, `Edit.cshtml`, `Index.cshtml` | Render Customer theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/Employee/` | `_EmployeeForm.cshtml`, `Create.cshtml`, `Details.cshtml`, `Edit.cshtml`, `Index.cshtml` | Render Employee theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/Home/` | `_DashboardStyles.cshtml`, `Index.cshtml`, `ReportError.cshtml` | Website Home hoặc Dashboard/ReportError/_DashboardStyles của Admin |
| `Areas/Admin/Views/Menu/` | `Create.cshtml`, `Edit.cshtml`, `Index.cshtml` | Render Menu theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/MenuCategory/` | `Index.cshtml` | Render MenuCategory theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/MenuItem/` | `Create.cshtml`, `Edit.cshtml`, `Index.cshtml` | Render MenuItem theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/MenuReview/` | `Index.cshtml` | Render MenuReview theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/MomoPayments/` | `Index.cshtml` | Render MomoPayments theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/PaymentDesk/` | `Index.cshtml` | Render PaymentDesk theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/PaymentLedger/` | `_EntryLink.cshtml`, `Index.cshtml`, `VnpayQr.cshtml` | Ledger/split/Adjustment và QR; _EntryLink là liên kết từ màn nghiệp vụ |
| `Areas/Admin/Views/Promotion/` | `Details.cshtml`, `Form.cshtml`, `Index.cshtml`, `Unavailable.cshtml` | Chương trình, form/chi tiết và schema unavailable |
| `Areas/Admin/Views/RestaurantInfo/` | `Index.cshtml` | Render RestaurantInfo theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/Role/` | `Edit.cshtml`, `Index.cshtml` | Render Role theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/Shared/` | `_Layout.cshtml` | Layout, validation và partial tiền/khuyến mãi/đơn/Tender dùng lại |
| `Areas/Admin/Views/Slider/` | `Create.cshtml`, `Edit.cshtml`, `Index.cshtml` | Render Slider theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/Tables/` | `Index.cshtml` | Quản lý bàn và khu vực trên một Index |
| `Areas/Admin/Views/UserBranch/` | `Edit.cshtml`, `Index.cshtml` | Render UserBranch theo Controller/ViewComponent tương ứng |
| `Areas/Admin/Views/VnpayTransactions/` | `Details.cshtml`, `Index.cshtml` | Danh sách/chi tiết/đối soát/refund theo quyền |
| `Views/` | `_ViewImports.cshtml`, `_ViewStart.cshtml` | _ViewStart chọn Layout; _ViewImports namespace/TagHelper |
| `Views/About/` | `Index.cshtml` | Render About theo Controller/ViewComponent tương ứng |
| `Views/Account/` | `AccessDenied.cshtml`, `Login.cshtml`, `Profile.cshtml`, `Register.cshtml` | Tài khoản và thông báo từ chối |
| `Views/Cart/` | `BookingCheckout.cshtml`, `BookingConfirmation.cshtml`, `Checkout.cshtml`, `Index.cshtml`, `Success.cshtml` | Giỏ hàng/Checkout gốc, wrapper BookingCheckout, tiếp nhận Booking và Success |
| `Views/Contact/` | `Index.cshtml` | Render Contact theo Controller/ViewComponent tương ứng |
| `Views/Home/` | `Index.cshtml`, `Menu.cshtml`, `Privacy.cshtml`, `StoreLocator.cshtml` | Website Home hoặc Dashboard/ReportError/_DashboardStyles của Admin |
| `Views/Menu/` | `Details.cshtml`, `Index.cshtml` | Render Menu theo Controller/ViewComponent tương ứng |
| `Views/Reservations/` | `_SelfCancel.cshtml`, `Details.cshtml`, `Index.cshtml` | Booking của khách và partial tự hủy |
| `Views/Shared/` | `_BookingOrders.cshtml`, `_Layout.cshtml`, `_OrderMoneySummary.cshtml`, `_OrderPromotionPicker.cshtml`, `_TenderHistory.cshtml`, `_ValidationScriptsPartial.cshtml`, `Error.cshtml` | Layout, validation và partial tiền/khuyến mãi/đơn/Tender dùng lại |
| `Views/Shared/Components/MenuItem/` | `Default.cshtml` | Default.cshtml nhận dữ liệu từ MenuItemViewComponent |
| `Views/Shared/Components/MenuTop/` | `Default.cshtml` | Default.cshtml nhận dữ liệu từ MenuTopViewComponent |
| `Views/Shared/Components/Slider/` | `Default.cshtml` | Default.cshtml nhận dữ liệu từ SliderViewComponent |
| `Views/User/` | `Login.cshtml` | Login.cshtml tồn tại nhưng chưa thấy UserController; đăng nhập chính là Account |
| `Views/Vnpay/` | `Index.cshtml`, `Return.cshtml` | Khởi tạo và kết quả provider theo evidence |

### Migration, SQL và chương trình kiểm tra

- Mỗi migration chính có Up/Down; file .Designer.cs cùng tên lưu metadata mô hình tại thời điểm đó. Snapshot là mốc thiết kế gần nhất, không phải bản kiểm kê database đã triển khai.
- Các SQL dưới docs/sql và launcher docs/deployment là công cụ triển khai/chuẩn bị môi trường; không được thực thi trong khảo sát. Không đọc lại các báo cáo nội bộ để thay thế bằng chứng source.

| File migration chính | Vai trò theo thao tác được khai báo |
|---|---|---|
| `Migrations/20250530144258_FixMenuItemModel.cs` | CreateTable, CreateIndex; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20251228122211_AddUserRoleTables.cs` | CreateTable, CreateIndex; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20251228173515_AddTableManagementEntities.cs` | CreateTable, CreateIndex, AddForeignKey; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20260105124419_AddRolePermissions.cs` | CreateTable; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20260105135803_AddRestaurantInfoEntity.cs` | CreateTable; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20260112165330_AddCustomerEmail.cs` | ; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20260112221439_AddMembershipLoyaltySupport.cs` | DropColumn, CreateTable, CreateIndex, AddForeignKey; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20261114163919_AddMomoPaymentRequests.cs` | CreateTable, CreateIndex; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20261117113258_AddOrderOriginalPriceSnapshot.cs` | ; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20261119220000_AddBookingCancellation.cs` | CreateTable, CreateIndex; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20261119230000_AddBookingServiceFinish.cs` | CreateIndex, AddForeignKey; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20261120090000_AddBookingServiceStart.cs` | ; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20261120100000_AddOrderVoidAudit.cs` | ; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20261123035539_AddPromotionManagement.cs` | CreateTable, CreateIndex; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20261127170542_AddPromotionPerCustomerUsage.cs` | CreateTable, AddCheckConstraint, CreateIndex; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20261129063301_AddDemoTendersAndMethodAudit.cs` | CreateTable, CreateIndex; tên nghiệp vụ ở mục 4.1 |
| `Migrations/20261129074656_AddPromotionTotalLimitAndTenderAuditIntegrity.cs` | DropForeignKey, AddUniqueConstraint, AddCheckConstraint, CreateIndex, AddForeignKey; tên nghiệp vụ ở mục 4.1 |

| Project kiểm tra/host tự xây dựng | Vai trò; không được chạy lần này |
|---|---|
| `Tests/BookingCancellationAuditChecks/BookingCancellationAuditChecks.csproj` | Checks theo phạm vi BookingCancellationAuditChecks; đọc tên không chứng minh các ca đã PASS |
| `Tests/BookingRefactorChecks/BookingRefactorChecks.csproj` | Checks theo phạm vi BookingRefactorChecks; đọc tên không chứng minh các ca đã PASS |
| `Tests/BookingWorkflowChecks/BookingWorkflowChecks.csproj` | Checks theo phạm vi BookingWorkflowChecks; đọc tên không chứng minh các ca đã PASS |
| `Tests/CommandLedgerChecks/CommandLedgerChecks.csproj` | Checks theo phạm vi CommandLedgerChecks; đọc tên không chứng minh các ca đã PASS |
| `Tests/InternalTestOrder3043Checks/InternalTestOrder3043Checks.csproj` | Checks theo phạm vi InternalTestOrder3043Checks; đọc tên không chứng minh các ca đã PASS |
| `Tests/PaymentAdjustmentPhase31/PaymentAdjustmentPhase31.csproj` | Checks theo phạm vi PaymentAdjustmentPhase31; đọc tên không chứng minh các ca đã PASS |
| `Tests/PaymentChecks/PaymentChecks.csproj` | Checks theo phạm vi PaymentChecks; đọc tên không chứng minh các ca đã PASS |
| `Tests/PaymentLedgerBrowserHost/PaymentLedgerBrowserHost.csproj` | Host cô lập phục vụ kiểm thử/nhập cấu hình, không phải website Production |
| `Tests/PaymentLedgerPhase1Checks/PaymentLedgerPhase1Checks.csproj` | Checks theo phạm vi PaymentLedgerPhase1Checks; đọc tên không chứng minh các ca đã PASS |
| `Tests/PaymentLedgerUiChecks/PaymentLedgerUiChecks.csproj` | Checks theo phạm vi PaymentLedgerUiChecks; đọc tên không chứng minh các ca đã PASS |
| `Tests/PromotionCoreChecks/PromotionCoreChecks.csproj` | Checks theo phạm vi PromotionCoreChecks; đọc tên không chứng minh các ca đã PASS |
| `Tests/PromotionCustomerChecks/PromotionCustomerChecks.csproj` | Checks theo phạm vi PromotionCustomerChecks; đọc tên không chứng minh các ca đã PASS |
| `Tests/StatisticsChecks/StatisticsChecks.csproj` | Checks theo phạm vi StatisticsChecks; đọc tên không chứng minh các ca đã PASS |
| `Tests/VnpayAdminLocalHost/VnpayAdminLocalHost.csproj` | Host cô lập phục vụ kiểm thử/nhập cấu hình, không phải website Production |
| `Tests/VnpayLocalDbAcceptance/VnpayLocalDbAcceptance.csproj` | Checks theo phạm vi VnpayLocalDbAcceptance; đọc tên không chứng minh các ca đã PASS |
| `Tests/VnpayPhase2Checks/VnpayPhase2Checks.csproj` | Checks theo phạm vi VnpayPhase2Checks; đọc tên không chứng minh các ca đã PASS |
| `Tests/VnpayRefundChecks/VnpayRefundChecks.csproj` | Checks theo phạm vi VnpayRefundChecks; đọc tên không chứng minh các ca đã PASS |
| `Tests/VnpaySandboxHost/VnpaySandboxHost.csproj` | Host cô lập phục vụ kiểm thử/nhập cấu hình, không phải website Production |

## 8. Thứ tự demo đề xuất cho báo cáo tiến độ

Dùng tài khoản/dữ liệu demo đã được chủ dự án chuẩn bị. Các bước dưới đây là **hướng dẫn**, không phải thao tác đã thực hiện trong lần audit. Chỉ demo provider khi cấu hình và dữ liệu đã được xác nhận; không dùng đơn thật để thử hoàn/hủy.

| Bước | Thao tác giao diện | Nội dung giải thích | File/class.method nên mở | Bảng liên quan |
|---|---|---|---|---|
| 1 | Trang chủ → Menu → chi tiết món | MVC, danh mục active, giá bán/sale, đánh giá chờ duyệt | `Controllers/MenuController.cs`: Index, Details, CreateReview; View cùng tên | MenuItem, MenuCategory, MenuReview, Slider |
| 2 | Đăng nhập, xem hồ sơ/thẻ | Cookie + hash, quyền khách khác nhân viên, một hồ sơ/thẻ | `Controllers/AccountController.cs`: Login, Profile, EnrollMembership; `Security/AccessControl.cs` | User, Role, Customer, MembershipCard |
| 3 | Thêm món, nhập thông tin đặt bàn → Tiếp tục | Cart/Draft chỉ nằm Session, chưa phải Booking/Order đã ghi | `Controllers/CartController.cs`: PlaceOrder, ProcessBookingDraft, BookingCheckout; `ViewModels/BookingCheckoutDraft.cs` | Chưa ghi Booking ở bước Draft; đọc món/branch |
| 4 | Checkout: mã, điểm, chọn trả tại nhà hàng → Đặt bàn | Giá bán snapshot; giảm khuyến mãi riêng điểm; lựa chọn Cash không phải receipt đã thu | CartController.SubmitBooking/ConfirmPayment; OrderPromotionService; OrderMoney | Booking, Order, Order_detail, OrderPromotion/Usage |
| 5 | Admin Booking → tìm bàn → xếp bàn | Lịch 120 phút, bàn đúng branch/sức chứa, confirmation và email cùng transaction | `Areas/Admin/Controllers/BookingsController.cs`: AvailableTables, AssignTable; TableAvailability.Fits; BookingWorkflowJournal.ConfirmAsync | Booking, Tables, Confirmation, EmailOutbox |
| 6 | Khách mở lại Booking, xem tự hủy; nhân viên check-in | Confirmation khóa tự hủy; check-in không phụ thuộc thư đã gửi | BookingSelfCancellationService.EvaluateAsync; BookingsController.CheckIn | Confirmation, Booking, Order/payment evidence |
| 7 | CurrentOrder → thêm/sửa món hợp lệ | POS, snapshot, đơn đã trả bất biến, nhiều Order theo Booking | BookingsController.AddMenuItem/UpdateOrderItem/CreateAdditionalOrder; BookingOrderGuards | Order, Order_detail, MenuItem |
| 8 | Ledger: thu một phần Cash, phần còn BankTransfer | Tổng phải thu/đã thu/hold/còn thu; đủ mới Paid; không cộng điểm mỗi phần | PaymentLedgerController.Confirm; OrderPaymentService.ConfirmAsync; PaymentLedgerSummary.Calculate | OrderPayment, Order, PointHistory, PromotionUsage |
| 9 | Nếu đủ điều kiện: tạo VNPAY QR với phần tiền còn thiếu | Chữ ký, provider evidence, receipt thành công khác Paid toàn đơn; Return giữ trang kết quả | PaymentLedgerController.Vnpay/VnpayQr; VnpayPaymentService.StartCounterAsync/AcceptVerifiedAsync; VnpayController.Return | OrderPayment, VnpayPayment, VnpayIpnEvent |
| 10 | Receipt Cash/Bank đủ điều kiện → điều chỉnh | 60 phút tính từ receipt gốc, append audit, tổng tiền giữ nguyên | OrderPaymentService.AdjustAsync; PaymentAdjustmentPolicy.Evaluate | OrderPaymentAdjustment, receipt gốc |
| 11 | Invoice → FinishBooking; chuyển bàn khi đang phục vụ nếu cần minh họa | Paid không trả bàn; Finish kiểm tra mọi Order; chuyển bàn có lock và refresh | BookingsController.Invoice/FinishBooking/AssignTable; TableAvailability.RefreshAsync | Booking, Tables, Order/Details |
| 12 | Dashboard, lọc kỳ/chi nhánh, CSV | Doanh thu hợp lệ, refund đã xác minh; cost thiếu phải hiện chưa đủ, không lãi giả | Admin.HomeController.Index/Export; RestaurantStatisticsService.BuildAsync; RestaurantStatisticsViewModel | Order, Details, receipts, Refund/Audit |
| 13 | Tài khoản bị giới hạn mở URL branch khác | Chứng minh kiểm tra server, không chỉ ẩn menu | AccessControl.RouteAsync/BranchesAsync; AdminResourceAccess; BookingAccess/OrderAccess | UserBranch, RolePermission, tài nguyên Booking/Order |
| 14 | Chỉ xem audit hủy/hoàn có sẵn hoặc giải thích code | Void không xóa chứng từ; hoàn demo khác VNPAY; hoàn có điểm hiện bị chặn | BookingsController.History; VnpayTransactionsController.Details; VnpayRefundService.RefundAsync | BookingCancellation, Order_cancelled, Refund/Audit |

Tên bảng rút gọn trong bảng demo tương ứng entity ở mục 5, ví dụ Tables = `tblTables`, Order_detail = `tblOrder_detail`. Không có yêu cầu tự thực hiện Refund, gọi provider hay gửi email trong buổi audit.

## 9. Câu hỏi dễ bị hỏi và giới hạn phải nói đúng

| Câu hỏi | Trả lời dựa trên source |
|---|---|
| Vì sao chọn MVC? | Tách route/HTTP ở Controller, dữ liệu ở Entity/DbContext, dữ liệu màn hình ở ViewModel, hiển thị Razor; Service chứa quy tắc dùng lại. Không khẳng định đã áp dụng mọi tầng Clean Architecture. |
| Booking đã thanh toán có phải đã xác nhận bàn? | Không. Payment evidence, confirmation xếp bàn và lifecycle phục vụ là ba nhóm chứng cứ khác nhau. |
| Bàn đã đặt lúc 12h có dùng lúc 14h được không? | Có thể lập lịch liền nhau theo 120 phút; chưa được check-in khi khách trước vẫn phục vụ. Không còn buffer dọn bàn. |
| PaymentTime hoặc Status=1 là đủ Paid? | Không. `BookingFinancialEvidence` đối chiếu snapshot, receipt, điểm và audit; có cả draft Status=1 chưa trả. |
| Vì sao có cả Order và OrderPayment? | Order lưu nghĩa vụ/tổng đã chốt; OrderPayment ghi từng khoản thu. Nhiều receipt có thể thanh toán một Order. |
| Vì sao giá bán và giá vốn phải snapshot? | Danh mục có thể đổi. Đơn cũ phải giữ giá bán, mức giảm và giá vốn đã biết tại lúc ghi dòng; thiếu dữ liệu cũ thì báo thiếu. |
| Có quản lý kho hoàn chỉnh không? | Chưa thấy nhập/xuất/tồn nguyên liệu hoặc định mức; mới có số lượng món và giá vốn danh mục/snapshot. |
| Return có xác nhận tiền không? | Bình thường không; SandboxDemo Development cho phép Return có chữ ký hợp lệ qua cùng settlement, có nguồn audit riêng. Không dùng ngoại lệ đó để khẳng định sẵn sàng Production. |
| SQL lock và RowVersion khác nhau? | Lock/transaction bảo vệ đọc-kiểm tra-ghi nhiều bản ghi; RowVersion phát hiện cập nhật đè một bản ghi. Unique key và idempotency còn ngăn gửi lại/callback trùng. Không phải mọi CRUD đều có cùng mức khóa. |
| Email Sent nghĩa là khách đã nhận? | Chỉ là SMTP chấp nhận. Còn mailbox/spam và trạng thái Unknown/NeedsReview; không được tự gán Sent. |
| Lợi nhuận báo cáo là gì? | Lợi nhuận gộp doanh thu hợp lệ trừ giá vốn snapshot; không có đầy đủ chi phí để kết luận lợi nhuận ròng. |
| Vì sao không tự cho lại lượt mã/điểm sau refund? | Lịch sử tài chính bất biến, policy riêng; refund có điểm đang bị chặn, không tự sửa promotion để làm đẹp số liệu. |

### 9.1. Phân loại tiến độ thực tế

| Phạm vi | Kết luận từ source | Chưa thể khẳng định |
|---|---|---|
| Booking/Draft/Checkout, quản lý bàn/POS, nhiều Order | Có Controller, policy, mapping và View; quy tắc thời gian dùng chung | Runtime tất cả nhánh, khả năng chịu tải và dữ liệu legacy thực tế |
| Cash/Bank Ledger, split, Adjustment | Có backend/UI, transaction/idempotency/audit; Adjustment cần Paid đầy đủ | Tài khoản hiện tại có grant gì, mọi đơn cũ có đủ snapshot không |
| VNPAY/MoMo | Có giao tiếp provider và đường xử lý bằng chứng; VNPAY giới hạn Sandbox trong các gate đã đọc | IPN public, 403, credential hiệu lực, giao dịch ngân hàng thực tế |
| Refund | Có VNPAY intent/audit/hạn mức; refund demo MoMo tách riêng | Thu hồi/hoàn điểm chưa chốt; không hứa refund cho mọi phương thức |
| Email | Có Outbox 1/2, worker, SMTP/retry có giới hạn | Inbox thực tế; không có sự kiện 3; chuyển bàn chưa có thư thay thế |
| Khuyến mãi/điểm | Có giới hạn lượt/snapshot và settlement chống trùng | Không phải mọi kết hợp provider/points đều được mở; guard có thể chặn |
| Phân quyền/chi nhánh | Có kiểm tra Role + grant + resource/branch; Super Admin ID riêng | Grant/phân công dữ liệu thật, mọi cấu hình process đang chạy |
| Báo cáo | Có ViewModel/Service/View/CSV, cost nullable và nguồn thu có xác minh | Hiệu năng SQL trên dữ liệu lớn, đầy đủ chi phí vận hành |
| Kho/Combo/kế toán tổng hợp | Chưa thấy phân hệ nghiệp vụ hoàn chỉnh | Không đưa vào danh sách chức năng đã hoàn thành |
| Command Ledger | Có khung code/DbContext/checks riêng | Chưa tích hợp vào request website chính |

### 9.2. Rủi ro và phần chưa xác minh của lần khảo sát

1. **Model/migration lệch phạm vi:** Context hiện có mapping mới hơn snapshot; chưa xem schema/historical NULL của DB. Không tự cam kết build/runtime/triển khai tương thích.
2. **State legacy:** nullable trên Order và dữ liệu thiếu snapshot có thể dẫn đến Unknown/chặn nghiệp vụ. `IsPristineDraft` hiện là `bool?`, không được dùng lại kết luận cũ rằng luôn bool non-nullable.
3. **Session/cache trong bộ nhớ:** mất Draft/cart/session theo vòng đời process; cơ chế chống submit Draft không tự bảo đảm giữa nhiều instance. Payment receipt dùng khóa bền vững riêng.
4. **Audit bất biến ở application:** EF SaveChanges/after-save guards bảo vệ đường ghi qua ứng dụng; không đồng nghĩa có trigger/quyền SQL ngăn mọi lệnh trực tiếp sửa audit. Không kiểm tra quyền SQL trong lần này.
5. **Danh mục cũ có Delete/Cascade:** một số CRUD xóa vật lý và mapping cascade/SetNull vẫn tồn tại; không nói toàn hệ thống đã soft-delete hoặc mọi bảng tài chính tự miễn nhiễm thao tác quản trị SQL.
6. **Table policy và dữ liệu thiếu:** lịch sai định dạng bị chặn an toàn; thiếu Type/MaxSeats có nhánh chấp nhận sức chứa; đến muộn cần người xử lý, không có scheduler tự giải quyết.
7. **Provider/email phụ thuộc ngoài ứng dụng:** không kết nối/nghe callback/gửi thư để chứng minh. Không đưa secret, raw request hoặc cấu hình xác thực vào báo cáo này.

**Kết quả công việc của lần audit:** chỉ tạo tài liệu `BAO_CAO_TIEN_DO.md`. Không sửa source/config/frontend, không kết nối SQL Server, không ghi dữ liệu, không build/test/migration, không chạy Worker hoặc gọi provider. Bản đồ file và chỉ dẫn demo dùng để ôn tập; việc nghiệm thu thực tế cần thực hiện riêng với dữ liệu/tài khoản được cho phép.
