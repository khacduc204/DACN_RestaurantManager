# KD_RESTAURANT — FINAL SYSTEM AUDIT (GĐ1 + GĐ2.3)

> **Cập nhật GĐ2.3 — 10/12/2026:** mục 1–9,12–14 giữ bằng chứng khảo sát GĐ1 ngày 09/12. **Mục 10–11 đã cập nhật inventory/Data Dictionary/FK hiện tại; mục 15 là kết luận bổ sung và phương án Deploy chờ duyệt.** Không coi các số dòng/config cũ là kết quả hiện tại. GĐ2.2 đã bỏ Function.cs/SlugGenerator; Hotfix đã đổi hai cột ghi chú sang Unicode và hoàn thiện hủy Booking trước check-in.

Ngày khảo sát: **09/12/2026 (Asia/Bangkok)**. Repository gốc: `D:/DACN/KD_Restaurant/KD_Restaurant`.
Phạm vi: đọc source, cấu hình đã che giá trị nhạy cảm, metadata và SELECT tổng hợp trên SQL Server thật. **Chỉ tạo tài liệu này; không sửa source/config/schema/dữ liệu, không build/test, không gọi provider, không restart hoặc dừng website.**

## 1. Kết luận và giới hạn bằng chứng

- **GĐ1 hoàn thành khảo sát; chưa đủ điều kiện deploy Production hoặc xóa hàng loạt.** Có đường xử lý nghiệp vụ thực tế, nhưng audit source không thay cho nghiệm thu runtime.
- HEAD được đọc: `e8e1e813507493201110f2fa3759c3fb0c8f67d0`; checkpoint cleanup `411f0af2cd675e04dd8d1ec2c6d6e183f722068a`. Working tree **không sạch**, còn staged cleanup với hàng chục nghìn file artifact bị gỡ cùng source sửa/untracked. Không reset, checkout hay commit. Snapshot GitHub `8f4425d` là mốc người dùng cung cấp, không được coi là cùng toàn bộ working tree hiện tại; không truy cập/thay đổi remote trong GĐ1.
- SQL đích xác minh từ `SERVERPROPERTY`/`DB_NAME()`: **KHACDUC204\\SQLEXPRESS / KD_Restaurant**, SQL Server **16.0.1000.6 Express x64**, compatibility **160**, ONLINE, recovery **SIMPLE**, collation **SQL_Latin1_General_CP1_CI_AS**.
- Có **53 bảng, 488 cột, 53 PK, 74 FK (77 cặp cột), 69 CHECK, 117 index có tên**; 81 index UNIQUE bao gồm PK/alternate key. Không cộng các nhóm này như các tập rời nhau.
- Metadata partition cho tổng **861 dòng trên tất cả bảng** (bao gồm danh mục, audit, bảng hệ thống ứng dụng); đây không phải số đơn. Các số được đọc ở nhiều SELECT, không phải snapshot transaction đồng thời.
- **74/74 FK không có orphan** theo truy vấn anti-join; FK/CHECK đều enabled/trusted. Không thấy open user transaction hay blocking request trong mẫu DMV tại thời điểm đọc. Không thể kết luận SQL sẽ không timeout ở thời điểm khác.
- **70/125 dòng OrderDetail thiếu UnitCostSnapshot**. Không được tự backfill bằng giá vốn hiện tại hay coi NULL là 0; lợi nhuận lịch sử chỉ có thể báo phần biết giá vốn.
- **2 MoMo Pending** nằm trên Order đã Void; **3 VNPAY Pending Sandbox**. Phải giữ dấu vết và financial guards, không đổi Failed chỉ để dọn.
- Có **5 nhóm FK trùng cặp bảng/cột nhưng khác ON DELETE**; đây là lệch thiết kế cần quyết định riêng, không phải constraint dư thừa tương đương.
- `__EFMigrationsHistory` chỉ có **1** bản ghi trong khi source có nhiều migration và nhiều SQL additive. **Không chạy Update-Database/Migrate/EnsureCreated lên DB này để “đồng bộ”.**

Nguồn: các bộ `sys.tables/columns/types/indexes/index_columns/foreign_keys/foreign_key_columns/check_constraints/sql_modules/sql_expression_dependencies`, `sys.dm_db_partition_stats`, `sys.database_files`, `sys.dm_db_log_space_usage`, DMV request/transaction và SELECT aggregate được đọc trong lượt này. Data Dictionary phụ lục là cấu trúc SQL thật; không suy ra kiểu SQL chỉ từ tên thuộc tính C#.

## 2. Kiến trúc, khởi động và dependency

Ứng dụng **ASP.NET Core MVC monolith**, Razor server-rendered; Admin dùng Area, khách hàng dùng controller root. EF Core SQL Server qua `KDContext` partial; service thực hiện nghiệp vụ, ViewModel/DTO là contract giao diện. Không tìm thấy kiến trúc microservice hoặc một SPA độc lập.


| Đường dẫn | Vai trò / bằng chứng |
| --- | --- |
| Program.cs:40–49 | Nạp BranchAccess; khóa deployment target và SuperAdminUserIds=[11]. Di chuyển hosting cần cấu hình được duyệt, không xóa guard. |
| Program.cs:128–193 | Startup schema verification và chế độ StartupReadOnly; SandboxDemo bị chặn ngoài Development + Sandbox. |
| Program.cs:195–239 | HSTS/HTTPS, static files, routing, culture, session, auth/authz; Seeder chỉ chạy theo flag. |
| Controllers/; Areas/Admin/Controllers/ | HTTP action → kiểm tra identity/ModelState → service/DbContext → View/JSON/redirect. MVC routing làm action vẫn có thể truy cập dù không có link. |
| Models/KDContext*.cs; Models/ | Entity, Fluent mapping, FK/CHECK/index và SaveChanges protection; không phải mọi mapping đều đã có bảng thực tế. |
| Services/; Utilities/ | Tài chính, tạo đơn, availability, provider client, money/time helper. Có raw SQL metadata/lock, không chỉ LINQ. |
| ViewModels/; Views/; Areas/Admin/Views/ | Contract và Razor; partial dùng chung khách/Admin cần rà soát trước khi xóa DTO/property. |
| Security/; Utilities/PermissionKeys.cs | Cookie/session, owner, policy, permission module + action và branch scope. |
| Extensions/; middleware AI | Session JSON và đồng bộ SQL–session; session chứa cart/draft, không thay thế quyền truy cập DB. |
| Resources/; customer-localization.js | Resource VI/EN ở tầng hiển thị; không dịch dữ liệu món/Combo do người dùng nhập. |
| wwwroot/ | Asset, font, ảnh món/banner/upload, CSS/JS khách/Admin; không xóa bằng suy luận không có C# reference. |
| Migrations/; docs/sql/ | Migration cũ và DDL additive có target/tiền điều kiện; là tài liệu triển khai, không chạy nguyên loạt. |
| Tests/ | 20 csproj gồm check runner, SQL/HTTP harness và host demo; không đồng nghĩa 20 bộ unit test độc lập. |
| .agents/skills/; AGENTS.md; CONFIGURATION.md | Hướng dẫn làm việc/cấu hình; KEEP, không phải artifact. |

### Công nghệ và phiên bản có bằng chứng


| Thành phần | Phiên bản / cách dùng |
| --- | --- |
| TargetFramework | net8.0; Nullable/ImplicitUsings bật (KD_Restaurant.csproj). |
| EF Core SQL Server / Design | 9.0.5 / 9.0.5; Design PrivateAssets=all. EF9 chạy trên target net8 không tự nó là lỗi build. |
| Razor RuntimeCompilation | 8.0.5; được đăng ký trong Program, cần xét giới hạn Development khi triển khai. |
| CodeGeneration.Design | 8.0.7; phục vụ scaffolding, REVIEW dependency publish, chưa có căn cứ xóa ngay. |
| QRCoder | 1.6.0; Admin/PaymentLedgerController.VnpayQr:101 tạo QR tại quầy — KEEP. |
| SlugGenerator | 2.0.2; Utilities/Function.cs:9–11 bọc GenerateSlug. Chưa tìm thấy caller của wrapper trong source đã quét — REVIEW. |
| Frontend | Bootstrap, Bootstrap Icons, Swiper, AOS, GLightbox, Isotope; Admin thêm charts/Quill/TinyMCE. Layout có tham chiếu trực tiếp, không kết luận unused từ việc một trang không dùng. |
| Runtime cài trên máy | Có Microsoft.NETCore.App và ASP.NETCore.App 8.0.34 cùng runtime 10.x; đây là inventory máy, không chứng minh process đang chạy runtime 10. |
| SQL Server | 2022 family (major16), Express; bản đang đọc 16.0.1000.6, compatibility160. |

### Cách request thực tế đi qua hệ thống

Browser → middleware culture/session/cookie → authorization/permission/branch → Controller → service có guard → KDContext/SQL transaction → DTO/ViewModel → Razor/JSON → JS/toast/redirect. Callback provider là đường vào khác, phải xác minh chữ ký trước settlement; không sử dụng trạng thái nút làm bằng chứng tiền.

DI chính cần KEEP: `OrderPaymentService`, `VnpayPaymentService`, QueryDR/Refund typed HttpClient, `DeliveryOrderService`, `MembershipService`, Promotion services, `BookingWorkflowJournal`, `BookingSelfCancellationService`, `BookingEmailDispatcher` + Hosted `BookingEmailWorker`, AI services/tools/gates, weather HttpClient, AccessControl. Chi tiết phương thức ở phụ lục source.

Dependency gián tiếp đã xét: Razor partial/layout và tag helper; route convention/attribute; DI; fetch/form action; raw SQL tên bảng; AutoInclude; reflection. `Security/AdminResourceAccess.cs:21–22` đọc property ViewModel bằng reflection để xét scope: không đổi tên/xóa property chỉ dựa “không có reference trực tiếp”. `tblOrder.Delivery`, Promotion và ComboComponents có AutoInclude; Admin Delivery đã dùng `IgnoreAutoIncludes()` trong truy vấn ngược để tránh cycle. Chưa thực thi lại EF query trong GĐ1.

## 3. Nghiệp vụ AS-IS và dữ liệu viết báo cáo


| Phân hệ / người dùng | Luồng và quy tắc có code | Điểm mở source / bảng |
| --- | --- | --- |
| Danh mục, Combo / khách và Admin | Hiển thị catalog độc lập điều kiện được mua; kiểm tra branch, active, toàn bộ thành phần và OrderTypeScope khi đặt. Typed ID phân biệt món/Combo; Combo là một dòng thu tiền + component snapshot. | MenuController.Index/Details; ComboCatalog.ForDisplay/Available; Models/KDContext.Combos.cs; tblMenuItem/tblCombo/tblComboItem/tblComboBranch. |
| Giỏ hàng / khách | Session giữ dòng hàng; add/update/remove kiểm tra lại giá/phạm vi tại backend; không tự xóa Combo sai phạm vi khi đổi hình thức. | CartController.AddCombo:184, AddToCart:197, UpdateQuantity:253; CartItem; ComboCatalog. |
| Booking Draft/Checkout / khách | Chưa xác nhận thì CheckoutCompleted=0; request key bền trong SQL chống tạo lặp. POS/IB không tự ghi Paid; VNPAY thành công phải có bằng chứng. Booking kỹ thuật không vào lịch sử/vận hành chính thức. | CartController.BookingCheckout:290, SubmitBooking:409; BookingCheckoutLifecycle.ValidateAsync/CompleteAsync; tblBooking.CheckoutCompleted/CheckoutRequestKey, tblOrder. |
| Xếp bàn và phục vụ / nhân viên | Booking hoàn tất checkout mới vào vận hành. AssignTable ghi confirmation + Event1 trong transaction; CheckIn mới bắt đầu phục vụ. Paid không đồng nghĩa FinishBooking. | BookingsController.AssignTable:436, CheckIn:523, FinishBooking:784; BookingWorkflowJournal.ConfirmAsync:10; tblBookingConfirmation/Outbox. |
| Lịch bàn / nhân viên và checkout | 120 phút dự kiến; sớm15, muộn15, bước30 phút. Khoảng nửa mở; 12:00 và14:00 có thể xếp cùng bàn. Booking chưa check-in hết120 phút không còn chiếm bàn; đang phục vụ thì giữ đến Finish. Không có thời gian dọn15 phút. | Utilities/BookingSchedule.cs; TableAvailability.Fits:10, EffectiveStatus:47, ReservationExpired:55, CanCheckIn:60; tblBooking.ServiceStartedAtUtc/EndedAtUtc. |
| Walk-in/chuyển bàn | Kiểm tra bàn thực tế, branch, capacity, active và xung đột; khóa SQL chống nhân viên đồng thời. Chuyển khi phục vụ phải giữ occupancy thực tế bàn mới, tính lại bàn cũ. | BookController.CreateWalkIn:148; BookingsController.AssignTable; PaymentTransaction.LockTableAsync:28. |
| Hủy / khách và nhân viên | Owner + trạng thái + confirmation + tài chính. Failed/Canceled đã xác minh, không thu tiền có thể tự hủy; Pending/Unknown/receipt/refund vẫn chặn. Có lịch sử Ledger không đủ để cấm tuyệt đối. | BookingSelfCancellationService.EvaluateAsync:14/CancelAsync:84; BookingLedgerCancellation.TerminalUnpaid:8; BookingCancellationPolicy.CanRequest:9. |
| POS/split payment / nhân viên | Cash, BankTransfer, VNPAY theo từng khoản trên cùng Order; held intent chiếm hạn mức; chỉ đủ verified collection mới Paid. Không tính promotion/điểm lại từng khoản. | PaymentLedgerController.Index:19/Confirm:85/Vnpay:92; OrderPaymentService.ConfirmAsync:35; PaymentLedgerSummary; tblOrderPayment. |
| Adjustment / nhân viên có quyền | Cash ↔ BankTransfer trong60 phút từ receipt gốc; yêu cầu lý do, guard branch/status/provider; giữ receipt và audit, không đổi tổng thực thu. | OrderPaymentService.AdjustAsync:86; PaymentAdjustmentPolicy.Evaluate:11; tblOrderPaymentAdjustment. |
| VNPAY / khách và nhân viên | Intent snapshot + HMAC-SHA512 + đối chiếu TmnCode/TxnRef/amount/state; shared settlement, idempotency và late callback. Production dùng IPN/QueryDR. Return settlement chỉ Development + SandboxDemo + Sandbox. | VnpayController.Start:25/Ipn:41/Return:53/Query:127; VnpayPaymentService; VnpayProtocol; tblVnpayPayment/tblVnpayIpnEvent/Ledger. |
| Refund / nhân viên có quyền | Reserve tiền trước HTTP, Pending/Unknown giữ hạn mức và không tự retry; chỉ provider-success xác minh mới refunded/doanh thu giảm. Chặn Order có lịch sử tích/đổi điểm theo policy hiện tại; không tự suy diễn quy tắc thu hồi điểm. | VnpayRefundService.RefundAsync:32/AssertEligible:82; RefundClient; tblVnpayRefund/RefundAudit. Service hiện khóa Environment=Sandbox — chưa sẵn Production Refund. |
| Delivery / khách và Admin | OrderType=2 không Booking/bàn/check-in. COD chưa thu khi tạo/giao; Collect thực thu mới receipt. Giao và trả tiền độc lập. Scheduled trong30 ngày, theo giờ hoạt động, phút00/30. | DeliveryOrderService.QuoteAsync:80/CreateAsync:128/TransitionAsync:170; DeliveryPolicy; Admin Delivery.Collect:48; tblOrderDelivery/Event/BranchDeliverySetting. |
| Promotion và Loyalty | ProductScope1=món,2=Combo,3=cả hai; OrderTypeScope độc lập. EligibleAmount giới hạn giảm. Phí giao miễn theo tiền món sau promotion trước đổi điểm; đổi/tích điểm không bao gồm phí giao. Quota Reserved/Redeemed/Released. | OrderPromotionService; PromotionMoney; PromotionUsageService.Reserve/Redeem/Release; MembershipService; tblOrderPromotion/Usage/PointHistory. |
| Void / nhân viên có quyền | Không xóa receipt/transaction. Void nội bộ không khẳng định provider thất bại. Development exceptions demo có audit nhận dạng chặt, cần bảo toàn lịch sử trước khi loại bỏ đường gọi. | OrderVoidPolicy; InternalTestOrder3043Cancellation.HasAuditShape/CancelAsync:97; BookingsController.CancelInternalTestOrder3043:44. |
| Email / hệ thống | Outbox commit cùng nghiệp vụ, Worker poll claim/send/save, giới hạn retry/lease/cutoff; SMTP failure không rollback việc phân bàn. Chỉ Event1 xác nhận và Event2 hủy. | BookingEmailDispatcher.DispatchOneAsync:30/RetryAsync:80; BookingEmailWorker cùng file; SmtpEmailSender.SendOutboxAsync:14. |
| AI / Customer đăng nhập | Chat tiếng Việt/ngữ cảnh/history; tools allowlist đọc dữ liệu thật và chỉ đề xuất thao tác; xác nhận qua Action với owner/session/expiry/RowVersion/idempotency. Booking/Delivery đi checkout hiện có, không AI tự thanh toán. | AiChatController.Send:58/ConfirmAction:43; AiChatService.SendAsync:53; AiActions.ProposeAsync:124/ConfirmAsync:241; tblAiConversation/Message/Action. |
| Báo cáo / Admin theo branch | Kết hợp legacy verified payment và Ledger theo nhánh loại trừ, trừ verified refund, snapshot giá vốn nullable. Không đếm component Combo như doanh thu riêng. | RestaurantStatisticsService.Paid:39/TotalsAsync:172; Utilities/OrderRevenue.cs; Admin/HomeController.Index:27/Export:73. |
| Quản trị | CRUD chi nhánh, menu/category/món/Combo/slider/thông tin nhà hàng; tài khoản, quyền chức năng và phân công branch; contact/review. | Areas/Admin/Controllers/*; Security/PermissionCatalog.cs; tblUser/Role/RolePermission/UserBranch. |
| Locator/thời tiết/UI | Tọa độ branch từ DB/helper, Leaflet/OSRM; weather Open-Meteo cache15 phút theo vị trí, timeout3s/fallback không giả thời tiết. Light/Dark, VI/EN là presentation. | HomeController.StoreLocator:71/Weather:43; BranchCoordinates.Resolve; HomeWeatherClient.ReadAsync:34; customer-theme/localization.js. |

**Không xác nhận là đã có:** kho nguyên liệu/phiếu nhập-xuất/định mức trừ kho (không có mô hình bảng tương ứng trong DB hiện tại), GPS/tài xế/vận chuyển bên thứ ba, MoMo Delivery, AI tự thanh toán. Giá vốn món/Combo không đồng nghĩa quản lý tồn kho. Không có CHECK/trigger SQL nào tự bảo đảm toàn bộ thuật toán service khi ai đó cập nhật DB trực tiếp.

### Tác nhân và quyền

SQL có Role1 Admin,2 Customer,3 Manager,4 Staff; 97 dòng role-permission,4 phân công UserBranch. `Security/PermissionCatalog.cs` ánh xạ module + thao tác (create/edit/delete/confirm/cancel/settle/void/finish/reconcile/invoice/promote/export/adjust/refund); `AccessControl` kiểm active user và branch, SuperAdmin cấu hình riêng. Không diễn giải “Staff được làm tất cả”; quyền cụ thể phải đọc dữ liệu grant và policy action. Customer phải own Booking/Order/Conversation.

### Công thức và trình tự để viết Use Case / Sequence / State Diagram

- **Payable = Goods − Promotion − Redeem + DeliveryFee**; nhánh nhà hàng DeliveryFee=0. Component Combo không cộng thêm Goods. Partial receipts không chạy lại quota/points như đơn mới.
- **Booking:** Draft checkout kỹ thuật → checkout hoàn tất/chờ nhà hàng → AssignTable có confirmation → CheckIn/Serving → Finish; hủy có guard. Lịch sử SQL IdStatus1/2/3/4 xem phụ lục, không đánh đồng trạng thái Booking với Table.
- **Checkout online:** owner + requestKey → lock/revalidation → kỹ thuật Booking/Order + intent → cổng → callback verified → lock + ledger → hoàn tất booking nếu còn hợp lệ → kết quả; thất bại xác minh quay đúng checkout, chưa rõ thì giữ hạn mức.
- **Delivery:** AwaitingAcceptance → Accepted → Preparing → OutForDelivery → Delivered; Cancelled/Failed chỉ từ transition được cho phép. Thu COD hoặc verified VNPAY là trục độc lập; giao xong chưa đủ tiền không tự Paid.
- **Financial:** intent Pending → Confirmed hoặc Failed/Cancelled/NeedsReview; Refund riêng Pending/Unknown/Succeeded/Failed. “Đã đóng demo” khác “đã đối soát thất bại”.
- **AI:** câu hỏi lọc PII + lịch sử owner → Gemini/tools allowlist → ActionPreview → người dùng bấm xác nhận → validate giỏ/checkout + transaction/session recovery → kết quả; tải history không thực thi Action.
- **Concurrency:** `PaymentTransaction.cs:11–42` Serializable, UPDLOCK/HOLDLOCK; khóa Booking/Order/Table và membership liên quan; RowVersion + unique request keys là các lớp bổ sung. Không tuyên bố tất cả thứ tự khóa đã được stress-test trong audit này.

## 4. SQL inventory, chất lượng dữ liệu và đối chiếu EF

Data file **72MiB**, phần dùng do FILEPROPERTY báo **32,63MiB**; log file **8MiB**, DMV log dùng khoảng **2,17MiB (27,19%)**. Tổng file cấp phát **80MiB**. Tổng reserved/used của các bảng/index từ partition: **7.912/2.296KiB**, không bằng file-used vì có allocation/metadata khác. Không shrink hay cleanup log trong audit.


| Kiểm tra SELECT | Kết quả | Phân loại / diễn giải |
| --- | --- | --- |
| Trùng UserName; Customer.IdUser; Membership.IdCustomer; CheckoutRequestKey; OrderPayment.RequestKey | 0 nhóm trùng trong từng truy vấn | KEEP; không chứng minh mọi kiểu trùng nội dung đều không tồn tại. |
| Orphan theo74 FK | 0 | KEEP; không bao gồm mọi logical reference/JSON/session. |
| Delivery có IdBooking; DineIn thiếu IdBooking; Booking kỹ thuật bị gán bàn | Đều0 | KEEP; không tạo Booking giả cho Delivery. |
| Technical CheckoutCompleted=0 | 0 tại thời điểm SELECT | Không xóa cột/luồng chỉ vì đang không có draft. |
| Order Void | 12 | KEEP lịch sử; không tự coi12đơn là test hoặc xóa. |
| Booking/Order Note chứa marker test được kiểm | 0 | REVIEW: marker không đầy đủ để chứng minh dữ liệu là thật hay giả. |
| Missing UnitCostSnapshot | 70 | REVIEW: dữ liệu lịch sử thiếu cost; không CLEAN_DATA bằng backfill. |
| Delivery | 4: Delivered3, Cancelled1 | KEEP; trạng thái giao không suy ra thu đủ tiền. |
| VNPAY Sandbox | 22: Pending3 (1.375.000đ), Succeeded8 (3.061.000đ), Failed11 (1.847.000đ) | KEEP/REVIEW Pending; tổng intent không là doanh thu. |
| Ledger | 28: CashConfirmed6; VnpayPending3; VnpayConfirmed8; VnpayFailed11 | KEEP; các tổng nhiều bảng là cùng giao dịch, không cộng hai lần. |
| Outbox | 25: PendingEvent1=4, PendingEvent2=6; SentEvent1=10, SentEvent2=5 | REVIEW Pending; không retry/send trong audit, không kết luận tất cả vượtcutoff. |
| Refund VNPAY / Refund demo | 0 / 0 | KEEP; schema và financial guards vẫn được dùng. |

### EF / SQL / migration drift có bằng chứng

- `KDContext*.cs` khai báo **51 DbSet** (không bao gồm context CommandLedger riêng). SQL có thêm danh mục/bảng legacy/tooling; số lượng không phải quan hệ một-một.
- Mapping `Models/KDContext.Tenders.cs` và `ConfigureTenders` trong `Models/KDContext.cs:60` vẫn tồn tại cho `tblPaymentTender` và `tblPaymentMethodAdjustment`, nhưng **hai bảng không có trên SQL đích**. `TenderStore.AvailableAsync/InspectAsync` kiểm metadata; `PaymentDeskController` còn route và DI `TenderPaymentService`. Đây là compatibility/test-tender riêng, khác `tblOrderPaymentAdjustment` đang dùng. Không tạo bảng hoặc xóa code trong GĐ1.
- `tblFeedback` chưa thấy DbSet/luồng hiện hành; `tblOrders_status` tuy không có DbSet riêng vẫn **được FK tblOrder tham chiếu**, phải giữ cho đến khi có thiết kế thay thế.
- Lịch sử migration duy nhất: `20261117113258_AddOrderOriginalPriceSnapshot`, ProductVersion9.0.5. Source migration từ2025–2026 và `docs/sql` không đồng nghĩa đã chạy theo EF. Chưa thực thi dựng runtime EF model hay model-diff trên fixture trong lượt audit; không khẳng định mọi nullable/type/index trùng tuyệt đối.
- **5 nhóm FK song song dưới đây không tương đương vì khác delete action**; xóa một cái có thể làm thay đổi bảo vệ xóa parent. Cần so sánh model mục tiêu và nghiệp vụ trước DDL riêng:


| Quan hệ | FK và delete action |
| --- | --- |
| tblArea.IdBranch>tblBranch.IdBranch | FK_Area_Branch=NO_ACTION; FK_tblArea_tblBranch_IdBranch=CASCADE |
| tblBooking.IdTable>tblTables.IdTable | FK_tblBooking_tblTables=NO_ACTION; FK_tblBooking_tblTables_IdTable=SET_NULL |
| tblTables.IdArea>tblArea.IdArea | FK_tblTables_tblArea=NO_ACTION; FK_tblTables_tblArea_IdArea=SET_NULL |
| tblTables.IdStatus>tblTable_status.IdStatus | FK_tblTables_tblTable_status=NO_ACTION; FK_tblTables_tblTable_status_IdStatus=SET_NULL |
| tblTables.IdType>tblTable_type.IdType | FK_tblTables_tblTable_type_IdType=SET_NULL; FK_tblTables_tbTable_type=NO_ACTION |

SQL có **7 stored procedure +1 scalar function** đều thuộc database diagram; **không thấy business view/trigger/function/procedure khác** trong catalog được quyền đọc. Không thấy trigger SQL append-only; tính bất biến chủ yếu ở EF SaveChanges/service/SQL constraint, tài khoản DB có quyền DML trực tiếp không bị cơ chế EF bảo vệ.

## 5. Phân loại tinh gọn — chưa thực hiện xóa

Mọi REMOVE_CANDIDATE là đề xuất có điều kiện cho GĐ2, không phải kết luận có thể xóa ngay. Bảng rỗng, thiếu menu link hoặc thiếu reference C# trực tiếp không đủ chứng cứ.


| Loại / đối tượng | Bằng chứng và dependency | Ảnh hưởng / rollback trước khi làm |
| --- | --- | --- |
| KEEP — source nghiệp vụ, Tests, Skills, assets, SQL scripts | Controller/Razor/DI/rawSQL/mapping sử dụng; test fixture cần cho hồi quy; docs/sql ghi điều kiện DDL. | Không xóa. Checkpoint source và backup riêng giữ tái hiện. |
| KEEP — Ledger/VNPAY/Refund/Promotion/PointHistory/MoMo lịch sử | FK và financialclassifier/late callback/stats cần lịch sử; có22VNPAY/28Ledger/2MoMo. | Không drop/truncate/xóa row; archive cũng cần thiết kế read/history. |
| REMOVE_CANDIDATE — Services/CommandLedger/* khỏi sản phẩm deploy | Context riêng ghi rõ future caller; không DI main, không bảng CommandLedgerEntry/CommandAuditChange trong DB; tham chiếu chủ yếu nội bộ + Tests/CommandLedgerChecks. | Không phải PaymentLedger. Chỉ loại sau chốt bỏ tính năng tương lai; lưu checkpoint/module/test nguyên vẹn để rollback, build+test riêng GĐ2. |
| REVIEW — Utilities/Function.cs và SlugGenerator | Wrapper là reference package đã tìm; chưa thấy caller trong Controller/View đã quét. Reflection/route không tự chứng minh wrapper được gọi. | Chưa xóa package. GĐ2 dò toàn repo/scaffolding, bỏ wrapper/package cùng PR nếu đủ căn cứ; restore package/version và file từ checkpoint. |
| REVIEW — BookingNotificationService facade/IBookingNotificationService | Methods chỉ thấy definition; activejournal enqueue trực tiếp, nhưng DI/constructor vẫn giữ facade. Facade còn guard confirmation và không SMTP trực tiếp. | Chỉ bỏ dependency/facade sau kiểm caller+DI+integration; rollback source. Không xóa Journal/Dispatcher/IEmailSender. |
| REVIEW — TenderPaymentService/TenderStore/PaymentDesk/mapping/test-tender | Bảng tender không triển khai, nhưng endpoint/mapping/DI còn. Legacy compatibility không đồng nghĩa code chết. | Phân biệt tblOrderPaymentAdjustment hiện hành. Inventorycaller trước; không drop bảng khác; rollback source+config nếu sau này gỡ. |
| REVIEW — tblFeedback | 0dòng, chưa thấy DbSet/route; có cột feedback legacy, không FK trong catalog. | Không drop chỉ vì rỗng. Cần xác nhận không client/reportngoài, lưu CREATE và backup; DDL riêng mới được duyệt. |
| KEEP/REVIEW — tblOrders_status, sysdiagrams, sp_*diagram*, fn_diagramobjects | Order cònFKstatus;2diagram có giá trị ERD và7proc/phụthuộc; không có bằng chứng dư thừa với mục tiêu đồ án. | KEEP mặc định; chỉ xem xét exportdiagram trước nếu sau này bỏ tooling; restore definition+data từ backup. |
| REVIEW —5cặpFKsong song | Cùng cột nhưng delete behavior khác, toàn bộ trusted. | Không tự xóa. Chốt constraint mục tiêu; recreate exact trusted FK là rollback, không dùng NOCHECK. |
| CLEAN_DATA — artifacts/log/bin/obj/publish xác minh ngoài source | Nhóm có thể tái tạo; workingtree đã có cleanup staged, chưa audit từng74kdeletion trong GĐ1. | GĐ2 kiểm manifest/checkpoint, loại trừ upload/backups/fixture/docsnghiệpvụ; khôi phục source bằng Git, artifact bằng build; không xóa .git. |
| REVIEW — demo/duplicate data ngoài unique key | 12 Void không đồng nghĩa12demo; tên/Note không xác định ownership; FKorphan0. | Chưa có danh sách CLEAN_DATA row nào đủ căn cứ. Muốn dọn phải allowlist IDs, owner xác nhận, backup+transaction+audit; preserve receipts. |
| REVIEW — bootstrap/plugins/CSS/assets | Layout tham chiếu vendor, Razor/JS/runtimeURL/upload dùng gián tiếp; chưa coveragebrowser. | Không xóa vendor/themeảnh chỉ do grep. Duyệt usage manifest rồi kiểm UI thủ công; rollback asset từ checkpoint. |
| REVIEW — Design/RuntimeCompilation packages | Design PrivateAssetsall và runtimecompilationđượcProgram đăng ký; hỗ trợscaffold/runtimeRazor. | Chốt pipeline publish/precompiletrước, không gỡ làm hỏng Razor; rollbackcsproj/DI bằng checkpoint. |

## 6. Audit và phương án loại bỏ MoMo

Quét first-party source/config/resource/docs/test (loại bin/obj/.git/vendor/lib/minified) có **213 file chứa chuỗi MoMo**; đây là phạm vi ảnh hưởng, không phải số file nên xóa.

### Phần riêng và phần dùng chung


| Nhóm | Đường dẫn / dependency thực tế | Xử lý GĐ2 đề xuất |
| --- | --- | --- |
| Provider riêng | Services/MomoPaymentService.cs; IMomoPaymentService.cs; Services/Models/MomoPaymentModels.cs/MomoResultCodes.cs; Options/MomoOptions.cs. | Chặn tạo intent mới bằng flag hiện có trước. Chưa gỡ callback/queryclient khi còn2 Pending. |
| HTTP/customer | CartController.ConfirmPayment:777, ReconcilePayment:972, MomoReturn:1014, MomoNotify:1038; Checkout method parsing/labels. | Gỡ lựa chọn mới có localization/JS đầy đủ; giữ history/oldcallbackđượcverify cho giao dịch cũ đến khi chốt đối soát. |
| Admin | MomoPaymentsController.Index:18/Reconcile:41; Views/MomoPayments; PermissionCatalog mapping. | Không coi không có sidebarlink là không truy cập được. Sau đối soát có thể read-only lịch sử; quyềncallback/branchkhông nới. |
| Shared settlement — KEEP | MomoSettlementService.MarkOrderPaidAsync:225 được VnpayPaymentService và OrderPaymentService gọi; DeliveryOrderService cũng phụ thuộc. | Không xóa class/DI wholesale. GĐ2 tách/đặt tên core settlement adapter có test, chỉ gỡ riêng provider logic sau. |
| Shared guard/classification — KEEP | BookingFinancialEvidence, BookingLedgerCancellation, OrderItemEditGuard, OrderPromotion, cancellation/Void, Vnpay/Refund, statistics. | Dữ liệu MoMo cũ vẫn tham gia xác định tiền/NeedsReview/legacyrevenue. Giữ hàm đọc lịch sử hoặc adaptertươngđương. |
| EF/DB — KEEP lịch sử | Models/tblMomoPayment.cs; KDContext mapping/SaveChanges; tblMomoPayment FKOrder/uniqueproof; BookingRefundRequest cóFKpayment. | Không drop/truncate/chuyển trạng thái tùy tiện; haiPendingcầnđườngđốisoát. |
| UI/assets/resources/docs/test | Views/Cart/Checkout, _BookingOrders, _OrderMoneySummary; Momo reconciliation VM; VI/EN; icon/providerJS; Tests/PaymentChecks và SQL fixtures. | Loại đúng option mới. Sharedmoneyview/DTO/methodlabelhistory và regressionkhông xóa; doc đánh dấu discontinued. |

**Bằng chứng SQL cần giữ:** Payment1 / Order3043: Pending0,303.000đ, ResultCodeNULL, chưa TransId; Payment2 / Order4043: Pending0,481.500đ, ResultCodeNULL, chưa TransId. Cả hai Order có Void marker, header chưa Paid. Không đủ dữ liệu SQL để suy ra provider đã thất bại; không gọi MoMo trong audit. Cơ chế demo exception `InternalTestOrder3043Cancellation` phải tiếp tục phân biệt đóng nghiệp vụ và kết quả thu tiền; không coi là receipt thành công hoặc khoản refund.

**Thứ tự gỡ an toàn:** (1) backup/checkpoint + chốt dữ liệu Pending; (2) tắt tạo MoMo mới ở cấu hình được duyệt, gỡ option frontend; (3) giữ callback/read/reconcile theo quyền và kiểm late callback; (4) tách settlement dùng chung khỏi tên MoMo nhưng bảo toàn thuật toán; (5) chỉ xóa provider-specific DI/DTO/options/routes sau chứng minh không còn cần, cập nhật test/docs; (6) giữ DB/audit lịch sử và classifier đọc. Không cần drop bảng MoMo để “loại bỏ MoMo khỏi chức năng mới”. Rollback từng bước bằng checkpoint+featureflag, không phục hồi nguyên DB đè lên giao dịch mới.

## 7. Production readiness và bảo mật

**Kết luận: BLOCKED cho Production.** Cấu hình đang dùng là localhost/Sandbox demo, chưa có bằng chứng vận hành hosting.


| Mức / nội dung | Bằng chứng | Việc cần làm sau duyệt |
| --- | --- | --- |
| BLOCKER — runtime support | net8.0 + EF9. Tại09/12/2026, cả.NET8và9đãhếthỗtrợ10/11/2026 theoMicrosoft. | Lập hạng mục nâng LTS được hỗ trợ (ví dụ.NET10) riêng, không trộn cleanup; chạy hồi quy khi nâng. |
| BLOCKER — SQL host/identity cố định | Program40–49 DeploymentTarget máy KHACDUC204,SuperAdmin11; localWindowsIntegratedSQL. | Thiết kế config theohost, leastprivilegeSQL/TLS; không dùng SQLlogin tùytiện hoặc bỏ targetguard. Chưa chứng minh hostingmiễnphí cóSQLServerphùhợp. |
| BLOCKER — credentials và lịch sử Git | Scan724 file first-party thấy credentialliteral trong2appsettings local; index đã stagegỡ2 file nhưng filevẫnởdisk. Không in giá trị. Chưa scan toàn Git history trong GĐ1. | Ignore/localSecrets/env, giữsample; xác minh history từngrepo trướcpush. Người dùng giữkey demo không đồng nghĩa antoànProduction; thu hồi/đổikeyphơi lộ trướcpublicProduction. |
| BLOCKER — VNPAY demo/callback | Developmentconfig bậtSandboxDemo/AllowLocalhostSandboxReturn; Returnlocalhost,IPNURLrỗng; QueryDR/Refundbật trongDevelopmentJSON. | PublicHTTPSReturn/IPN và policyProduction; không đemReturnsettlementdemo sangprod; QueryDRIP phảiđúngmáygọi; HTTP403không đượcfakePaid. |
| BLOCKER — Refund production | VnpayRefundService.RefundAsync cóEnvironment==Sandbox guard. | Chưa cóProductionRefundapproved/integrationtest; không chỉ đổikey/Environment rồi coihoạtđộng. |
| REVIEW — SQLpatch/performance | 16.0.1000.6; mẫuDMVkhôngblocking/openusertransaction. Dữ liệu80MiBkhông đủkếtluậnRAM/I/O/timeout. | Đo peakstartup/worker/metadata vàwait/RAM nếu táidiễn; khôngKILL/tăngtimeout/shrink; kiểmpatchtheoenginehost. |
| REVIEW — TLS/proxy/cookie | HSTSngoàiDev+HTTPSredirection; CookieSameSiteLax,SecureSameAsRequest; chưa thấy explicitForwardedHeaders/knownproxies chính. | Trustproxyallowlist và XForwardedProto đúng; cookieuploadauthHTTPS; không trustheadersmọinguồn. |
| REVIEW — DataProtection/session | Chưa explicitPersistKeys; DistributedMemoryCache thựcchấtinmemory, cart/draft/AIgateprocesslocal. | Volume keyring bảo vệquyền, sharedsessionnếumultiinstance; coldstartfreehost cóthểmấtcart/login. CheckoutRequestKeySQLgiúprecover nhưngkhôngthaymọisession. |
| REVIEW — uploads | MenuItemController128–135 vàSlider57–67 lưuPath.GetFileName vàoFileMode.Create; chưa thấyallowlistextension/size/signature tạiđườngghi; cónguycơghiđèfilecùngtên. | Hạngmụcsecurityriêng: validateextension/MIME/signature/size,GUIDfilename,leastprivilege/persistentstorage; đừngxóaảnhcũ. KhôngkếtluậnRCEchỉtừupload. |
| KEEP/REVIEW — account security | IPasswordHasher đượcAccountController dùng; cookieStamp hashpassword/role/user; Permissions vàactiveuserDB; Adminbranchscope. | KhôngghiPlaintextpassword hoặccachebỏinvalidation; auditmigration/seed demo password trướcProduction. |
| REVIEW — SMTP/Outbox | Workerregistered,DevJSONEnabledtrue/cutoff2026-12-02T03:20:56.6018791Z;10PendingSQL. | Hiệu lựcJSON không chứng minhprocess dùngđúngvaluehaySMTPdelivery; khôngbật/retryhàngloạt. Nghiệmthucontrolledrecipient/cutoffriêng. |
| REVIEW — Gemini | GeminiOptions modeldefaultgemini-3.5-flash-lite,APIkeyngoàifrontend,typed HttpClient20s,RemoveAllLoggers; PIIregex/allowlist. | Chưa gọiprovider/kiểmmodelởaudit; khôngkhẳngđịnhmodelđangđượchỗtrợ. PIIregexkhông phảibảođảm100%; testredaction/quota/rate. |
| REVIEW — externalfrontend/maps/weather | GoogleFonts/CDNởlayout; Leafletselfhost, OSMtilevàrouting.openstreetmap.de; OpenMeteocache15 phút/timeout3s. | KiểmCSP,availability,attribution/serviceusagepolicy; vịtríbrowsergửidịchvụroutingcầnthôngbáoriêngtư,khôngtưởngAPIhoàn toànlocal. |
| REVIEW — initializer/schema | Seederflagfalse ởDev/ProdJSON; PaymentDemo.VerifySchemaOnStartuptrue ởDev; startupmetadatafailclosed; migrationhistorykhôngđồngbộ. | Giữverification,khôngautoseed/migrateprod; deploymentDDLreview/manualbackup. CachechỉVerifiedsuccess,cókhóaEFmodel/connection; khôngchứaDbContext/transaction. |
| BLOCKER — freehosting vận hành | Không cóhost/SLA/storage/SQLsupportđãxácminh. AppcóWorkerSMTP,session,uploads,SQLvàcallback. | Freehostchỉdemođượcđánhgiácụthể,spindown/ephemeral không phù hợpđảm bảocallback/worker24x7. KhôngđoánRAM/giáhost. |

Cấu hình được đọc chỉ xác nhận **JSON hiện tại**, không dump environment/User Secrets của process, không đọc secretvalue ra báo cáo, không xác minh SMTP/Gemini/VNPAY kết nối thực tế. `MomoOptions.NewPaymentsEnabled` defaulttrue nhưng ProductionJSONfalse; nếu root/Development không đặtfalse thì không được tuyên bố đã loại MoMo. `AllowedHosts=*` cần host policy khi deploy. Ví dụconfig chứa IPQueryDR cố định cũng cần thay theo nơi thực sự gọi, không xem là dữ liệu dùng mọihost.

Nguồn hiện hành cho phần vòng đời/hosting: [.NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) (đọc09/12/2026, cập nhật08/12/2026); [ASP.NET Core Data Protection configuration](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview); [Render free services](https://render.com/docs/free) (nhà cung cấp nêu freeinstance không dành Production); [Azure SQL free offer](https://learn.microsoft.com/en-us/azure/azure-sql/database/free-tier) (cần kiểm eligibility, quota và tương thích chứ không mặc định cóSQLServerhostmiễnphí).

## 8. Kiểm thử: inventory và khoảng trống

**Không chạy build, test, SQL mutation hoặc browser automation trong GĐ1.** PASS ở báo cáo cũ không được diễn giải là PASS HEAD/workingtree này. Các cờ SQL/HTTP dưới đây là dấu hiệu source có SqlClient/HTTP harness, không chứng minh đã chạy hay luôn dùngfixturean toàn.


| Project | Số fileC# | Có SQL/HTTP harness | JS check hiện có |
| --- | --- | --- | --- |
| Tests/AiFoundationChecks/AiFoundationChecks.csproj | 10 | SQL / — | WidgetChecks.js, WidgetFlowChecks.js |
| Tests/BookingCancellationAuditChecks/BookingCancellationAuditChecks.csproj | 3 | — / HTTP | — |
| Tests/BookingRefactorChecks/BookingRefactorChecks.csproj | 22 | SQL / HTTP | BranchCoordinatesJsChecks.js, BranchWeatherJsChecks.js, CustomerLocalizationJsChecks.js, CustomerThemeJsChecks.js, HomeFiveJsChecks.js, HomePresentationJsChecks.js, StoreLocatorJsChecks.js |
| Tests/BookingWorkflowChecks/BookingWorkflowChecks.csproj | 10 | SQL / HTTP | — |
| Tests/ComboChecks/ComboChecks.csproj | 7 | SQL / — | ComboWarningUiChecks.js |
| Tests/CommandLedgerChecks/CommandLedgerChecks.csproj | 3 | SQL / — | — |
| Tests/InternalTestOrder3043Checks/InternalTestOrder3043Checks.csproj | 2 | SQL / — | — |
| Tests/PaymentAdjustmentPhase31/PaymentAdjustmentPhase31.csproj | 4 | SQL / — | — |
| Tests/PaymentChecks/PaymentChecks.csproj | 34 | SQL / HTTP | — |
| Tests/PaymentLedgerBrowserHost/PaymentLedgerBrowserHost.csproj | 2 | SQL / — | — |
| Tests/PaymentLedgerPhase1Checks/PaymentLedgerPhase1Checks.csproj | 6 | SQL / HTTP | — |
| Tests/PaymentLedgerUiChecks/PaymentLedgerUiChecks.csproj | 2 | SQL / HTTP | — |
| Tests/PromotionCoreChecks/PromotionCoreChecks.csproj | 8 | SQL / HTTP | — |
| Tests/PromotionCustomerChecks/PromotionCustomerChecks.csproj | 5 | SQL / — | — |
| Tests/StatisticsChecks/StatisticsChecks.csproj | 4 | SQL / HTTP | — |
| Tests/VnpayAdminLocalHost/VnpayAdminLocalHost.csproj | 2 | SQL / — | — |
| Tests/VnpayLocalDbAcceptance/VnpayLocalDbAcceptance.csproj | 3 | SQL / — | — |
| Tests/VnpayPhase2Checks/VnpayPhase2Checks.csproj | 6 | SQL / HTTP | BookingCheckoutReturnChecks.js |
| Tests/VnpayRefundChecks/VnpayRefundChecks.csproj | 5 | SQL / — | — |
| Tests/VnpaySandboxHost/VnpaySandboxHost.csproj | 5 | SQL / — | — |


| Nhóm | MANUAL trên website | AUTOMATED cần giữ/chạy GĐ2–GĐ3 | Khoảng trống / lưu ý |
| --- | --- | --- | --- |
| UI/home/localization | VI/EN,Light/Dark,menu/mobile,weather/locator,headerfooter | Theme/Localization/Home/Weather/StoreLocatorJS | Không đủ build để khẳng định contrast/responsive/accessibility. |
| Cart/Combo | TấtcảCombo vẫnhiểnthị; addđúng/saiscope,đổihìnhthức,cảnhbáotên | ComboChecks,CartHTTP,scope 1/2/3,eligibleamount/cost | Backendkhôngtinclient ID/giá; thứtựđổibranch/scopephảitest. |
| Booking lifecycle | Newcheckout,onlinecancel→POSchủđộng,chọnlạiphươngthức,history | LifecycleSQL/HTTP,request key / restart,double click,late callback | Không tạobookingthật; fixturevàmockprovider bắtbuộc cho callback. |
| Bàn/Walk-in | 120 phút,booking12/14,overrun,expiredunstarted,move/Finish | TableAvailability/BookingRefactor/Workflow SQLlocking | HaiNVassign/checkin đồngthờikhôngthểchứngminhbằngmanualđơnluồng. |
| DeliveryCOD/VNPAY | Lịch/branch/fee,historyowner,transition,thuCODđộclập | Deliverytests đangnằmsharedrunners; EFInclude thựcSQL,latecancelcallback | Không gọiprovider/tạoreceiptthật; state+moneyđộclập cầnassertSQL. |
| Ledger/Adjustment/Refund | SplitCash+IB+VNPAY,receipt/history,60 phút,RefundUI | PaymentLedgerPhase1/Adjustment31/VnpayRefund/PaymentChecks | RefundUnknown/hold/double click/concurrentIPN/QueryDR/Adjustment cầnSQLreal. |
| Promotion/Loyalty/thốngkê | Scope/quota/redemption,fee/discount,báocáodoanhthu | PromotionCore/Customer/Statistics SQL/HTTP | 70 dòng thiếu cost phảihiểnthịunknown,khôngassertprofitgiả. |
| AI | Naturalchat/history/Actionmộtlần/checkout/Combo names | AiFoundation SQL/HTTP helpers,WidgetChecks/WidgetFlowChecks | Không gọiGeminitrừduyệt; PII/injection/expiry/sessionrestore cầnmock+SQL. |
| Security | Ownerkhác,rolebranchkhác,forbiddenUI | Antiforgery,forgedIDs/requestkeys/RowVersion,rolechanges | Khôngchỉẩnbutton; fieldreflection trongAdminResourceAccess cầntest. |
| Email/startup | Chỉxemadminoutbox/log; khôngretrycuộckiểmthử | Poll/claim/recovery/lease/idempotency bằngcaptureSMTP;schema metadata thựcSQL | KhôngkiểmSMTPthậtGĐ1; cầncontrolledtest riêng. |
| Deploy | Người dùngtựcheckbrowserHTTPS | Startupread-only,configguard,missingsecret,noautoSeed,health/loadmeasurement | Chưatest cleanclone/publish/hostfree/coldstart hoặcdisasterrestore. |

Các project host như VnpaySandboxHost/PaymentLedgerBrowserHost không được tự chạy chỉ vì nằm Tests: có thể bind host hoặc gọi provider theo config. Kiểm fixture allowlist và no-network trước từng lệnh. No full regression GĐ1.

## 9. Đề xuất GĐ2 theo thứ tự an toàn; backup/rollback

1. **Chốt baseline:** kiểm manifest staged/untracked hiện tại; đối chiếu repo gốc với snapshot sạch; user duyệt phạm vi source. Không commit hàng chục nghìn thay đổi một cách mù quáng; không mang secrets vào Git.
2. **Backup trước mọi thay đổi DB sau này:** xác minh đúng server/database; `BACKUP DATABASE ... WITH COPY_ONLY,CHECKSUM` ra file riêng; `RESTORE VERIFYONLY ... WITH CHECKSUM`; lưu quyền/DDL/index/FK scripts và inventory. GĐ1 chưa tạo backup hoặc chạy các lệnh này.
3. **MoMo ngừng tạo mới trước, lịch sử sau:** duyệt config/UI removal; giữ2 Pending/callback/audit; tách core settlement bằng test sau. Không sửaprovider statusgiả hoặcdropbảng.
4. **Tinh gọn source có chứng cứ:** CommandLedger prototype/facade/tender/slug wrapper chỉ xử lý sau chốt sử dụng. Mỗi nhóm một checkpoint, caller+route+DI+Razor+rawSQL checks và testliênquan; khônggộpxóanghiệpvụ.
5. **Schema drift:** dựng DB cô lập từ schema thật + scripts được duyệt; so EF relationalmodel/cột/constraint/index. Quyết định5 nhómFKvàtenderlegacyriêng; khôngautoMigrationmainDB.
6. **Security/deploy:** secrets/history, runtimeLTS,SQLpatch/TLS/target,upload,DataProtection/session/volume,proxy/HTTPS,public IPN,SMTP/AIquota. Không thaycredentialsđangdemo nếu chưa duyệt; chặnProduction đếnkhichốt.
7. **Nghiệm thu cuối:** buildRelease/Razor; test chọn theo dependency và SQL fixture; checklistmanualmodule; cuối mới full regressionnếu đượcduyệt. Khiđạt mới đóngbăngsource và viếtWord/diagram từ dữliệubên dưới.
8. **Deploy thử riêng:** no autoSeed, no autohistoricalmail, no realpayment; read-only startup/schema verify trước. Host/freeplanphảiđượcxácminhkhôngđoán.

Rollback source: checkpoint + manifest/filehash, restore đúng file/commit riêng, không reset mất workingtree. Rollback config: bản local bảo mật ngoài Git, không đưa secret vào tài liệu. Rollback DDL additive: transaction fail rollback; sau commit không drop cột/bảng đã có giao dịch mới, dùng forward-fix hoặc kế hoạch restore được duyệt. Rollback data: chỉ allowlist IDs được duyệt + audit, snapshot trước/sau; full restore chỉ vào DB mới kiểm chứng, không ghi đè hoạt động đang phục vụ. SIMPLE recovery không mặc định hỗ trợ point-in-time bằng logchain; VERIFYONLY không thay thế một lần testrestore côlập.

## 10. Phụ lục A — inventory và Data Dictionary SQL hiện tại

**Cập nhật GĐ2.3, 10/12/2026**, truy vấn read-only trên KHACDUC204\\SQLEXPRESS / KD_Restaurant. Dữ liệu đang hoạt động; các SELECT không nằm trong một snapshot transaction chung. Số dòng có thể khác giữa các thời điểm; không suy ra số đơn từ tổng tất cả bảng. Bảng thống kê dưới đây thay thế inventory GĐ1.

53 bảng / 488 cột / 53 PK / 74 FK (77 cặp cột) / 69 CHECK / 41 DEFAULT / 6 UNIQUE constraints; 117 index có tên, trong đó 81 UNIQUE (đã bao gồm PK và UNIQUE constraints). Toàn bộ FK/CHECK trusted, enabled; 74/74 anti-join FK không tìm thấy orphan. Tổng partition rows 903, reserved 7912 KiB, used 2336 KiB.

Files: data 72 MiB, FILEPROPERTY-used 33,1875 MiB; log 8 MiB, file-used 0,484375 MiB. Tổng cấp phát 80 MiB. Đây là phép đo thời điểm, không phải peak RAM/I/O hoặc dự báo dung lượng hosting. Không shrink.


| Bảng | Dòng | Reserved KiB | Used KiB | Vai trò |
| --- | --- | --- | --- | --- |
| dbo.__EFMigrationsHistory | 1 | 72 | 16 | Lịch sử EF migrations đã ghi nhận; không đại diện toàn bộ DDL additive. |
| dbo.BookingCancellation | 19 | 144 | 32 | Audit hủy Booking; giữ người xử lý, lý do và bằng chứng. |
| dbo.sysdiagrams | 2 | 600 | 440 | Hai sơ đồ SQL Server phục vụ thiết kế/ERD. |
| dbo.tblAiAction | 9 | 144 | 72 | Đề xuất thao tác AI và trạng thái xác nhận/idempotency. |
| dbo.tblAiConversation | 12 | 144 | 32 | Hội thoại AI theo tài khoản. |
| dbo.tblAiMessage | 115 | 216 | 96 | Tin nhắn, vai trò và lịch sử AI. |
| dbo.tblArea | 5 | 72 | 16 | Khu vực thuộc chi nhánh. |
| dbo.tblBooking | 79 | 288 | 88 | Lịch hẹn, khách, bàn, vòng đời checkout và phục vụ. |
| dbo.tblBooking_status | 4 | 72 | 16 | Danh mục trạng thái Booking. |
| dbo.tblBookingConfirmation | 16 | 216 | 48 | Bằng chứng xác nhận/xếp bàn đầu tiên. |
| dbo.tblBookingEmailOutbox | 31 | 344 | 216 | Email xác nhận/hủy, snapshot người nhận, lease/retry/audit. |
| dbo.tblBookingRefundRequest | 0 | 0 | 0 | Yêu cầu hoàn demo của Booking; không phải Refund VNPAY. |
| dbo.tblBranch | 2 | 72 | 16 | Chi nhánh, liên hệ, tọa độ và trạng thái. |
| dbo.tblBranchDeliverySetting | 2 | 72 | 16 | Bật giao hàng, phí cố định, ngưỡng miễn phí theo chi nhánh. |
| dbo.tblCombo | 2 | 72 | 16 | Combo, giá bán, trạng thái và OrderTypeScope. |
| dbo.tblComboBranch | 0 | 144 | 32 | Phạm vi chi nhánh Combo; rỗng không có nghĩa module bỏ. |
| dbo.tblComboItem | 6 | 144 | 32 | Cấu thành Combo từ món và số lượng. |
| dbo.tblContact | 2 | 72 | 16 | Liên hệ khách gửi. |
| dbo.tblCustomer | 42 | 200 | 40 | Hồ sơ khách và liên kết tài khoản. |
| dbo.tblFeedback | 0 | 0 | 0 | Bảng feedback legacy; chưa tìm thấy DbSet/luồng nghiệp vụ hiện hành tương ứng. |
| dbo.tblMembershipCard | 5 | 216 | 48 | Thẻ thành viên và điểm. |
| dbo.tblMenu | 5 | 72 | 16 | Cấu trúc menu/navigation. |
| dbo.tblMenuCategory | 4 | 72 | 16 | Danh mục món. |
| dbo.tblMenuItem | 8 | 72 | 16 | Món lẻ, giá/giá sale/giá vốn và khả dụng. |
| dbo.tblMenuReview | 6 | 72 | 16 | Đánh giá món. |
| dbo.tblMomoPayment | 2 | 288 | 64 | Intent/bằng chứng MoMo và lịch sử đối soát. |
| dbo.tblOrder | 78 | 72 | 40 | Đơn nhà hàng/giao hàng; header tài chính và audit Void. |
| dbo.tblOrder_cancelled | 26 | 72 | 16 | Audit hủy dòng/đơn theo model hiện có; giữ lịch sử. |
| dbo.tblOrder_detail | 128 | 144 | 32 | Dòng tính tiền món hoặc Combo; snapshot giá/giá vốn. |
| dbo.tblOrderComboComponent | 30 | 144 | 32 | Snapshot thành phần Combo khi bán; không tính thêm doanh thu. |
| dbo.tblOrderDelivery | 5 | 144 | 32 | Thông tin nhận hàng, lịch, phí snapshot và trạng thái giao. |
| dbo.tblOrderDeliveryEvent | 18 | 288 | 64 | Audit chuyển trạng thái giao hàng. |
| dbo.tblOrderPayment | 31 | 360 | 80 | Payment Ledger: từng khoản thu/intent và bằng chứng. |
| dbo.tblOrderPaymentAdjustment | 1 | 432 | 96 | Audit đổi Cash ↔ BankTransfer, không sửa receipt gốc. |
| dbo.tblOrderPromotion | 1 | 216 | 48 | Snapshot khuyến mãi và phạm vi tại thời điểm áp dụng. |
| dbo.tblOrders_status | 1 | 72 | 16 | Danh mục trạng thái Order legacy, còn FK từ tblOrder. |
| dbo.tblPointHistory | 17 | 72 | 16 | Lịch sử tích/đổi/khôi phục điểm và tham chiếu nghiệp vụ. |
| dbo.tblPromotion | 2 | 144 | 32 | Chương trình, quota và hai phạm vi sản phẩm/hình thức phục vụ. |
| dbo.tblPromotionBranch | 0 | 0 | 0 | Phạm vi chi nhánh khuyến mãi. |
| dbo.tblPromotionUsage | 1 | 288 | 64 | Giữ chỗ/tiêu thụ/giải phóng lượt khuyến mãi. |
| dbo.tblRestaurant_info | 1 | 144 | 32 | Thông tin nhà hàng. |
| dbo.tblRole | 4 | 72 | 16 | Vai trò. |
| dbo.tblRolePermission | 97 | 72 | 16 | Quyền chức năng theo vai trò. |
| dbo.tblSlider | 3 | 72 | 16 | Banner động, trạng thái và thứ tự. |
| dbo.tblTable_status | 3 | 72 | 16 | Ba trạng thái bàn. |
| dbo.tblTable_type | 4 | 72 | 16 | Loại bàn/sức chứa. |
| dbo.tblTables | 9 | 144 | 32 | Bàn, khu vực, loại, trạng thái lưu. |
| dbo.tblUser | 13 | 144 | 32 | Tài khoản, hash mật khẩu, vai trò và trạng thái. |
| dbo.tblUserBranch | 4 | 144 | 32 | Phân công chi nhánh. |
| dbo.tblVnpayIpnEvent | 22 | 144 | 32 | Audit bằng chứng callback VNPAY; không được tạo IPN giả. |
| dbo.tblVnpayPayment | 25 | 504 | 112 | Intent/bằng chứng VNPAY gắn receipt và Order. |
| dbo.tblVnpayRefund | 0 | 0 | 0 | Yêu cầu Refund và reservation số tiền. |
| dbo.tblVnpayRefundAudit | 0 | 0 | 0 | Audit Refund; chỉ thành công xác minh mới giảm doanh thu. |

### dbo.__EFMigrationsHistory

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | MigrationId | nvarchar(150) | NO | PK#1 | — |
| 2 | ProductVersion | nvarchar(32) | NO | — | — |

### dbo.BookingCancellation

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | BookingId | int | NO | PK#1; FK_BookingCancellation_tblBooking_BookingId → dbo.tblBooking.IdBooking | — |
| 2 | CancelledByUserId | int | NO | FK_BookingCancellation_tblUser_CancelledByUserId → dbo.tblUser.IdUser | — |
| 3 | CancelledAtUtc | datetime2(7) | NO | — | — |
| 4 | Reason | nvarchar(255) | YES | — | — |

### dbo.sysdiagrams

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | name | nvarchar(128) | NO | — | — |
| 2 | principal_id | int | NO | — | — |
| 3 | diagram_id | int | NO | PK#1; IDENTITY | — |
| 4 | version | int | YES | — | — |
| 5 | definition | varbinary(max) | YES | — | — |

### dbo.tblAiAction

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | uniqueidentifier | NO | PK#1 | — |
| 2 | ConversationId | uniqueidentifier | NO | FK_tblAiAction_tblAiConversation_ConversationId → dbo.tblAiConversation.Id | — |
| 3 | ActionType | tinyint | NO | — | — |
| 4 | PayloadJson | nvarchar(max) | NO | — | — |
| 5 | Status | tinyint | NO | — | — |
| 6 | CreatedAtUtc | datetime2(7) | NO | — | — |
| 7 | ExpiresAtUtc | datetime2(7) | NO | — | — |
| 8 | ResultReference | nvarchar(200) | YES | — | — |
| 9 | RowVersion | timestamp | NO | — | — |

### dbo.tblAiConversation

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | uniqueidentifier | NO | PK#1 | — |
| 2 | IdUser | int | NO | FK_tblAiConversation_tblUser_IdUser → dbo.tblUser.IdUser | — |
| 3 | Title | nvarchar(200) | NO | — | — |
| 4 | CreatedAtUtc | datetime2(7) | NO | — | — |
| 5 | UpdatedAtUtc | datetime2(7) | NO | — | — |
| 6 | IsArchived | bit | NO | — | — |
| 7 | RowVersion | timestamp | NO | — | — |

### dbo.tblAiMessage

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | bigint | NO | PK#1; IDENTITY | — |
| 2 | ConversationId | uniqueidentifier | NO | FK_tblAiMessage_tblAiConversation_ConversationId → dbo.tblAiConversation.Id | — |
| 3 | Role | tinyint | NO | — | — |
| 4 | Content | nvarchar(max) | NO | — | — |
| 5 | CreatedAtUtc | datetime2(7) | NO | — | — |
| 6 | ClientRequestId | uniqueidentifier | YES | — | — |
| 7 | Model | nvarchar(100) | YES | — | — |
| 8 | InputTokens | int | YES | — | — |
| 9 | OutputTokens | int | YES | — | — |

### dbo.tblArea

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdArea | int | NO | PK#1; IDENTITY | — |
| 2 | AreaName | nvarchar(100) | NO | — | — |
| 3 | IdBranch | int | YES | FK_tblArea_tblBranch_IdBranch → dbo.tblBranch.IdBranch; FK_Area_Branch → dbo.tblBranch.IdBranch | — |
| 4 | isActive | bit | NO | — | ((1)) |
| 5 | Description | nvarchar(255) | YES | — | — |

### dbo.tblBooking

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdBooking | int | NO | PK#1; IDENTITY | — |
| 2 | IdCustomer | int | YES | FK_tblBooking_tblCustomer → dbo.tblCustomer.IdCustomer | — |
| 3 | IdBranch | int | YES | — | — |
| 4 | IdTable | int | YES | FK_tblBooking_tblTables_IdTable → dbo.tblTables.IdTable; FK_tblBooking_tblTables → dbo.tblTables.IdTable | — |
| 5 | BookingDate | datetime | YES | — | — |
| 6 | TimeSlot | nvarchar(50) | YES | — | — |
| 7 | Email | nvarchar(250) | YES | — | — |
| 8 | NumberGuests | int | YES | — | — |
| 9 | PrePayment | int | YES | — | — |
| 10 | IdStatus | int | YES | FK_tblBooking_tblBooking_status → dbo.tblBooking_status.IdStatus | — |
| 11 | isActive | bit | NO | — | ((1)) |
| 12 | Note | nvarchar(255) | YES | — | — |
| 13 | ServiceStartedAtUtc | datetime2(7) | YES | — | — |
| 14 | ServiceEndedAtUtc | datetime2(7) | YES | — | — |
| 15 | FinishedByUserId | int | YES | FK_tblBooking_tblUser_FinishedByUserId → dbo.tblUser.IdUser | — |
| 16 | CheckoutCompleted | bit | NO | — | ((1)) |
| 17 | CheckoutRequestKey | uniqueidentifier | YES | — | — |

### dbo.tblBooking_status

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdStatus | int | NO | PK#1 | — |
| 2 | StatusName | nvarchar(50) | NO | — | — |
| 3 | isActive | bit | NO | — | ((1)) |
| 4 | Description | varchar(255) | YES | — | — |

### dbo.tblBookingConfirmation

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | BookingId | int | NO | PK#1; FK_tblBookingConfirmation_Booking → dbo.tblBooking.IdBooking | — |
| 2 | FirstTableId | int | NO | FK_tblBookingConfirmation_Table → dbo.tblTables.IdTable | — |
| 3 | ConfirmedByUserId | int | NO | FK_tblBookingConfirmation_User → dbo.tblUser.IdUser | — |
| 4 | ConfirmedAtUtc | datetime2(7) | NO | — | — |

### dbo.tblBookingEmailOutbox

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | uniqueidentifier | NO | PK#1 | — |
| 2 | BookingId | int | NO | FK_tblBookingEmailOutbox_Booking → dbo.tblBooking.IdBooking | — |
| 3 | EventType | tinyint | NO | — | — |
| 4 | Recipient | nvarchar(254) | NO | — | — |
| 5 | Subject | nvarchar(255) | NO | — | — |
| 6 | HtmlBody | nvarchar(max) | NO | — | — |
| 7 | CreatedAtUtc | datetime2(7) | NO | — | — |
| 8 | Status | tinyint | NO | — | — |
| 9 | AttemptCount | int | NO | — | — |
| 10 | LastAttemptAtUtc | datetime2(7) | YES | — | — |
| 11 | SentAtUtc | datetime2(7) | YES | — | — |
| 12 | LockedUntilUtc | datetime2(7) | YES | — | — |
| 13 | LastErrorCode | nvarchar(100) | YES | — | — |
| 14 | RowVersion | timestamp | NO | — | — |

### dbo.tblBookingRefundRequest

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | uniqueidentifier | NO | PK#1 | — |
| 2 | BookingId | int | NO | FK_tblBookingRefundRequest_Booking → dbo.tblBooking.IdBooking | — |
| 3 | MomoPaymentId | bigint | NO | FK_tblBookingRefundRequest_Payment → dbo.tblMomoPayment.Id | — |
| 4 | RequestedAmount | bigint | NO | — | — |
| 5 | CapturedAmountSnapshot | bigint | NO | — | — |
| 6 | RequestedAtUtc | datetime2(7) | NO | — | — |
| 7 | RequestedByUserId | int | YES | FK_tblBookingRefundRequest_Requester → dbo.tblUser.IdUser | — |
| 8 | RequestSource | tinyint | NO | — | — |
| 9 | GuestGrantFingerprint | binary(32) | YES | — | — |
| 10 | Status | tinyint | NO | — | — |
| 11 | ProcessedAtUtc | datetime2(7) | YES | — | — |
| 12 | ProcessedByUserId | int | YES | FK_tblBookingRefundRequest_Processor → dbo.tblUser.IdUser | — |
| 13 | Note | nvarchar(500) | YES | — | — |
| 14 | RowVersion | timestamp | NO | — | — |

### dbo.tblBranch

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdBranch | int | NO | PK#1; IDENTITY | — |
| 2 | BranchName | nvarchar(150) | NO | — | — |
| 3 | Address | nvarchar(255) | YES | — | — |
| 4 | PhoneNumber | varchar(10) | YES | — | — |
| 5 | Latitude | float | YES | — | — |
| 6 | Longitude | float | YES | — | — |
| 7 | Email | varchar(100) | YES | — | — |
| 8 | isActive | bit | NO | — | ((1)) |
| 9 | Description | nvarchar(255) | YES | — | — |

### dbo.tblBranchDeliverySetting

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdBranch | int | NO | PK#1; FK_tblBranchDeliverySetting_tblBranch_IdBranch → dbo.tblBranch.IdBranch | — |
| 2 | IsEnabled | bit | NO | — | (CONVERT([bit],(0))) |
| 3 | FlatFee | int | NO | — | ((0)) |
| 4 | FreeShippingThreshold | int | YES | — | — |
| 5 | UpdatedAtUtc | datetime2(7) | NO | — | (sysutcdatetime()) |
| 6 | RowVersion | timestamp | NO | — | — |

### dbo.tblCombo

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdCombo | int | NO | PK#1; IDENTITY | — |
| 2 | Name | nvarchar(200) | NO | — | — |
| 3 | Description | nvarchar(1000) | YES | — | — |
| 4 | Image | nvarchar(500) | YES | — | — |
| 5 | Price | int | NO | — | — |
| 6 | IsActive | bit | NO | — | ((1)) |
| 7 | ApplyToAllBranches | bit | NO | — | ((1)) |
| 8 | CreatedAtUtc | datetime2(7) | NO | — | (sysutcdatetime()) |
| 9 | UpdatedAtUtc | datetime2(7) | YES | — | — |
| 10 | RowVersion | timestamp | NO | — | — |
| 11 | OrderTypeScope | tinyint | NO | — | ((3)) |

### dbo.tblComboBranch

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdCombo | int | NO | PK#1; FK_tblComboBranch_Combo → dbo.tblCombo.IdCombo | — |
| 2 | IdBranch | int | NO | PK#2; FK_tblComboBranch_Branch → dbo.tblBranch.IdBranch | — |

### dbo.tblComboItem

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdCombo | int | NO | PK#1; FK_tblComboItem_Combo → dbo.tblCombo.IdCombo | — |
| 2 | IdMenuItem | int | NO | PK#2; FK_tblComboItem_Menu → dbo.tblMenuItem.IdMenuItem | — |
| 3 | Quantity | int | NO | — | — |

### dbo.tblContact

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdContact | int | NO | PK#1; IDENTITY | — |
| 2 | Name | nvarchar(150) | YES | — | — |
| 3 | Phone | nvarchar(50) | YES | — | — |
| 4 | Email | nvarchar(150) | YES | — | — |
| 5 | Message | nvarchar(max) | YES | — | — |
| 6 | IsRead | bit | NO | — | — |
| 7 | CreatedDate | datetime | YES | — | — |
| 8 | CreatedBy | nvarchar(150) | YES | — | — |
| 9 | ModifiedDate | datetime | YES | — | — |
| 10 | ModifiedBy | nvarchar(150) | YES | — | — |

### dbo.tblCustomer

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdCustomer | int | NO | PK#1; IDENTITY | — |
| 2 | IdUser | int | YES | FK_tblCustomer_tblUser → dbo.tblUser.IdUser | — |
| 3 | Email | nchar(250) | YES | — | — |
| 4 | FullName | nvarchar(50) | YES | — | — |
| 5 | Avatar | nvarchar(150) | YES | — | — |
| 6 | PhoneNumber | varchar(10) | YES | — | — |
| 7 | Address | nvarchar(255) | YES | — | — |
| 8 | LastLogin | datetime | YES | — | — |
| 9 | isActive | bit | NO | — | ((1)) |

### dbo.tblFeedback

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | int | NO | PK#1; IDENTITY | — |
| 2 | IdBooking | int | NO | — | — |
| 3 | NumStars | int | NO | — | ((5)) |
| 4 | Content | varchar(255) | YES | — | — |
| 5 | isApproved | tinyint | NO | — | ((0)) |

### dbo.tblMembershipCard

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdCard | int | NO | PK#1; IDENTITY | — |
| 2 | IdCustomer | int | NO | FK_MemberCard_Customer → dbo.tblCustomer.IdCustomer | — |
| 3 | CardNumber | nvarchar(20) | YES | — | — |
| 4 | Points | int | YES | — | ((0)) |
| 5 | Status | nvarchar(20) | YES | — | ('Active') |
| 6 | CreatedDate | datetime | YES | — | (getdate()) |

### dbo.tblMenu

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdMenu | int | NO | PK#1; IDENTITY | — |
| 2 | Title | nvarchar(150) | NO | — | — |
| 3 | Alias | nvarchar(150) | YES | — | — |
| 4 | Description | nvarchar(500) | YES | — | — |
| 5 | Levels | int | YES | — | — |
| 6 | ParentId | int | YES | — | — |
| 7 | Position | int | YES | — | — |
| 8 | CreatedDate | datetime | YES | — | — |
| 9 | CreatedBy | nvarchar(150) | YES | — | — |
| 10 | ModifiedDate | datetime | YES | — | — |
| 11 | ModifiedBy | nvarchar(150) | YES | — | — |
| 12 | IsActive | bit | YES | — | — |
| 13 | UrlPath | nvarchar(500) | NO | — | — |

### dbo.tblMenuCategory

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdCategory | int | NO | PK#1; IDENTITY | — |
| 2 | Title | nvarchar(150) | YES | — | — |
| 3 | Alias | nvarchar(150) | YES | — | — |
| 4 | Description | nvarchar(500) | YES | — | — |
| 5 | Image | nvarchar(500) | YES | — | — |
| 6 | IsActive | bit | YES | — | — |

### dbo.tblMenuItem

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdMenuItem | int | NO | PK#1; IDENTITY | — |
| 2 | Title | nvarchar(150) | YES | — | — |
| 3 | Alias | nvarchar(150) | YES | — | — |
| 4 | Description | nvarchar(500) | YES | — | — |
| 5 | Price | int | YES | — | — |
| 6 | Image | nvarchar(500) | YES | — | — |
| 7 | IdCategory | int | YES | FK__tblMenuIt__IdCat__02FC7413 → dbo.tblMenuCategory.IdCategory | — |
| 8 | CreatedDate | datetime | YES | — | — |
| 9 | CreatedBy | nvarchar(150) | YES | — | — |
| 10 | ModifiedDate | datetime | YES | — | — |
| 11 | ModifiedBy | nvarchar(150) | YES | — | — |
| 12 | IsActive | bit | NO | — | ((1)) |
| 13 | PriceCost | int | YES | — | — |
| 14 | PriceSale | int | YES | — | — |
| 15 | Quantity | int | YES | — | — |
| 16 | Star | int | YES | — | — |
| 17 | Detail | nvarchar(max) | YES | — | — |

### dbo.tblMenuReview

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdMenuReview | int | NO | PK#1; IDENTITY | — |
| 2 | IdMenuItem | int | YES | FK__tblMenuRe__IdMen__05D8E0BE → dbo.tblMenuItem.IdMenuItem | — |
| 3 | Name | nvarchar(150) | YES | — | — |
| 4 | Phone | nchar(10) | YES | — | — |
| 5 | Rating | int | YES | — | — |
| 6 | Detail | nvarchar(500) | YES | — | — |
| 7 | CreatedDate | datetime | YES | — | — |
| 8 | CreatedBy | nvarchar(150) | YES | — | — |
| 9 | Image | nvarchar(150) | YES | — | — |
| 10 | IsActive | bit | YES | — | — |

### dbo.tblMomoPayment

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | bigint | NO | PK#1; IDENTITY | — |
| 2 | IdOrder | int | NO | FK_tblMomoPayment_tblOrder_IdOrder → dbo.tblOrder.IdOrder | — |
| 3 | PartnerCode | nvarchar(50) | NO | — | — |
| 4 | RequestId | nvarchar(50) | NO | — | — |
| 5 | MomoOrderId | nvarchar(200) | NO | — | — |
| 6 | OrderInfo | nvarchar(255) | NO | — | — |
| 7 | ExtraData | nvarchar(1000) | NO | — | — |
| 8 | PaymentMethod | nvarchar(100) | NO | — | — |
| 9 | Amount | bigint | NO | — | — |
| 10 | OrderTotal | int | NO | — | — |
| 11 | RedeemPoints | int | NO | — | — |
| 12 | RedeemAmount | int | NO | — | — |
| 13 | State | int | NO | — | — |
| 14 | TransId | bigint | YES | — | — |
| 15 | ResultCode | int | YES | — | — |
| 16 | CreatedAt | datetime2(7) | NO | — | — |
| 17 | CompletedAt | datetime2(7) | YES | — | — |
| 18 | PayUrl | nvarchar(2048) | YES | — | — |

### dbo.tblOrder

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdOrder | int | NO | PK#1; IDENTITY | — |
| 2 | IdCustomer | int | YES | — | — |
| 3 | IdBooking | int | YES | FK_tblOrders_tblBooking → dbo.tblBooking.IdBooking | — |
| 4 | IdTable | int | YES | FK_tblOrders_tblTables → dbo.tblTables.IdTable | — |
| 5 | IdUser | int | YES | — | — |
| 6 | OrderDate | datetime | YES | — | — |
| 7 | TimeIn | datetime | YES | — | — |
| 8 | TimeOut | datetime | YES | — | — |
| 9 | TotalCost | int | YES | — | — |
| 10 | PointsEarned | int | YES | — | — |
| 11 | RedeemAmount | int | YES | — | — |
| 12 | OriginalAmount | int | YES | — | — |
| 13 | PointsRedeemed | int | YES | — | — |
| 14 | TotalAmount | int | YES | — | — |
| 15 | PaymentMethod | nvarchar(50) | YES | — | — |
| 16 | PaymentTime | datetime | YES | — | — |
| 17 | Status | int | YES | FK_tblOrders_tblOrders_status → dbo.tblOrders_status.IdStatus | — |
| 18 | Notes | nvarchar(255) | YES | — | — |
| 19 | IsPristineDraft | bit | YES | — | — |
| 20 | VoidedAtUtc | datetime2(7) | YES | — | — |
| 21 | VoidedByUserId | int | YES | — | — |
| 22 | VoidReason | nvarchar(500) | YES | — | — |
| 23 | OrderType | tinyint | NO | — | ((1)) |
| 24 | DeliveryFeeAmount | int | NO | — | ((0)) |

### dbo.tblOrder_cancelled

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | int | NO | PK#1; IDENTITY | — |
| 2 | IdOrder | int | NO | FK_tblOrder_cancelled_tblOrders → dbo.tblOrder.IdOrder | — |
| 3 | CancellReason | nvarchar(255) | YES | — | — |
| 4 | CancellDate | datetime | YES | — | — |
| 5 | CancelledBy | int | NO | FK_tblOrder_cancelled_tblUser → dbo.tblUser.IdUser | — |
| 6 | Description | nvarchar(500) | YES | — | — |

### dbo.tblOrder_detail

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | int | NO | PK#1; IDENTITY | — |
| 2 | IdOrder | int | YES | FK_tblOrders_detail_tblOrders → dbo.tblOrder.IdOrder | — |
| 3 | IdMenuItem | int | YES | FK_tblOrders_detail_tblMenuItem → dbo.tblMenuItem.IdMenuItem | — |
| 4 | IdCombo | int | YES | FK_tblOrder_detail_Combo → dbo.tblCombo.IdCombo | — |
| 5 | Quantity | int | NO | — | ((1)) |
| 6 | PriceSale | int | YES | — | — |
| 7 | Amount | int | YES | — | — |
| 8 | OriginalPrice | int | YES | — | — |
| 9 | UnitCostSnapshot | decimal(10,0) | YES | — | — |
| 10 | CostSnapshotAtUtc | datetime2(7) | YES | — | — |
| 11 | ComboNameSnapshot | nvarchar(200) | YES | — | — |

### dbo.tblOrderComboComponent

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | OrderDetailId | int | NO | PK#1; FK_tblOrderComboComponent_Detail → dbo.tblOrder_detail.Id | — |
| 2 | IdMenuItem | int | NO | PK#2; FK_tblOrderComboComponent_Menu → dbo.tblMenuItem.IdMenuItem | — |
| 3 | MenuItemNameSnapshot | nvarchar(200) | NO | — | — |
| 4 | QuantityPerCombo | int | NO | — | — |
| 5 | UnitCostSnapshot | decimal(10,0) | YES | — | — |

### dbo.tblOrderDelivery

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdOrder | int | NO | PK#1; FK_tblOrderDelivery_tblOrder_IdOrder → dbo.tblOrder.IdOrder | — |
| 2 | IdBranch | int | NO | FK_tblOrderDelivery_tblBranch_IdBranch → dbo.tblBranch.IdBranch | — |
| 3 | RecipientName | nvarchar(200) | NO | — | — |
| 4 | Phone | nvarchar(30) | NO | — | — |
| 5 | Address | nvarchar(1000) | NO | — | — |
| 6 | Note | nvarchar(1000) | YES | — | — |
| 7 | Mode | tinyint | NO | — | — |
| 8 | ScheduledForUtc | datetime2(7) | YES | — | — |
| 9 | PaymentChoice | tinyint | NO | — | — |
| 10 | State | tinyint | NO | — | — |
| 11 | FlatFeeSnapshot | int | NO | — | — |
| 12 | FreeShippingThresholdSnapshot | int | YES | — | — |
| 13 | FeeBasisSnapshot | int | NO | — | — |
| 14 | CreatedAtUtc | datetime2(7) | NO | — | (sysutcdatetime()) |
| 15 | UpdatedAtUtc | datetime2(7) | YES | — | — |
| 16 | RowVersion | timestamp | NO | — | — |

### dbo.tblOrderDeliveryEvent

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | bigint | NO | PK#1; IDENTITY | — |
| 2 | IdOrder | int | NO | FK_tblOrderDeliveryEvent_tblOrderDelivery_IdOrder → dbo.tblOrderDelivery.IdOrder | — |
| 3 | RequestKey | uniqueidentifier | NO | — | — |
| 4 | FromState | tinyint | YES | — | — |
| 5 | ToState | tinyint | NO | — | — |
| 6 | ActorUserId | int | YES | FK_tblOrderDeliveryEvent_tblUser_ActorUserId → dbo.tblUser.IdUser | — |
| 7 | OccurredAtUtc | datetime2(7) | NO | — | (sysutcdatetime()) |
| 8 | Reason | nvarchar(500) | YES | — | — |

### dbo.tblOrderPayment

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | uniqueidentifier | NO | PK#1 | — |
| 2 | IdOrder | int | NO | FK_tblOrderPayment_tblOrder_IdOrder → dbo.tblOrder.IdOrder | — |
| 3 | RequestIdempotencyKey | uniqueidentifier | NO | — | — |
| 4 | PaymentMethod | tinyint | NO | — | — |
| 5 | PaymentProvider | tinyint | NO | — | — |
| 6 | Status | tinyint | NO | — | — |
| 7 | Amount | int | NO | — | — |
| 8 | Currency | char(3) | NO | — | — |
| 9 | GoodsSnapshot | int | NO | — | — |
| 10 | PromotionSnapshot | int | NO | — | — |
| 11 | RedeemSnapshot | int | NO | — | — |
| 12 | PointsSnapshot | int | NO | — | — |
| 13 | PayableSnapshot | int | NO | — | — |
| 14 | ActorId | int | NO | FK_tblOrderPayment_tblUser_ActorId → dbo.tblUser.IdUser | — |
| 15 | CreatedAtUtc | datetime2(7) | NO | — | — |
| 16 | ConfirmedAtUtc | datetime2(7) | YES | — | — |
| 17 | Evidence | nvarchar(200) | YES | — | — |
| 18 | IsDisputed | bit | NO | — | — |
| 19 | RefundedAtUtc | datetime2(7) | YES | — | — |
| 20 | ReconciledAtUtc | datetime2(7) | YES | — | — |
| 21 | ClosedAtUtc | datetime2(7) | YES | — | — |
| 22 | RowVersion | timestamp | NO | — | — |
| 23 | DeliveryFeeSnapshot | int | NO | — | ((0)) |

### dbo.tblOrderPaymentAdjustment

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | uniqueidentifier | NO | PK#1 | — |
| 2 | IdOrderPayment | uniqueidentifier | NO | FK_tblOrderPaymentAdjustment_tblOrderPayment_IdOrderPayment_IdOrder → dbo.tblOrderPayment.Id | — |
| 3 | IdOrder | int | NO | FK_tblOrderPaymentAdjustment_tblOrderPayment_IdOrderPayment_IdOrder → dbo.tblOrderPayment.IdOrder | — |
| 4 | RequestIdempotencyKey | uniqueidentifier | NO | — | — |
| 5 | Revision | int | NO | — | — |
| 6 | BeforeMethod | tinyint | NO | — | — |
| 7 | AfterMethod | tinyint | NO | — | — |
| 8 | Amount | int | NO | — | — |
| 9 | ActorId | int | NO | FK_tblOrderPaymentAdjustment_tblUser_ActorId → dbo.tblUser.IdUser | — |
| 10 | AdjustedAtUtc | datetime2(7) | NO | — | — |
| 11 | OriginalConfirmedAtUtc | datetime2(7) | NO | — | — |
| 12 | Reason | nvarchar(500) | NO | — | — |
| 13 | Evidence | nvarchar(200) | NO | — | — |

### dbo.tblOrderPromotion

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdOrder | int | NO | PK#1; FK_tblOrderPromotion_tblOrder_IdOrder → dbo.tblOrder.IdOrder | — |
| 2 | IdPromotion | int | NO | FK_tblOrderPromotion_tblPromotion_IdPromotion → dbo.tblPromotion.IdPromotion | — |
| 3 | IdBranchSnapshot | int | NO | FK_tblOrderPromotion_tblBranch_IdBranchSnapshot → dbo.tblBranch.IdBranch | — |
| 4 | PromotionCodeSnapshot | nvarchar(50) | NO | — | — |
| 5 | PromotionNameSnapshot | nvarchar(200) | NO | — | — |
| 6 | DiscountTypeSnapshot | tinyint | NO | — | — |
| 7 | PercentValueSnapshot | decimal(5,2) | YES | — | — |
| 8 | FixedAmountSnapshot | int | YES | — | — |
| 9 | MinOrderAmountSnapshot | int | NO | — | — |
| 10 | MaxDiscountAmountSnapshot | int | YES | — | — |
| 11 | EligibleAmount | int | NO | — | — |
| 12 | DiscountAmount | int | NO | — | — |
| 13 | AppliedAtUtc | datetime2(7) | NO | — | — |
| 14 | QuoteExpiresAtUtc | datetime2(7) | NO | — | — |
| 15 | ConfirmedAtUtc | datetime2(7) | YES | — | — |
| 16 | RowVersion | timestamp | NO | — | — |
| 17 | ProductScopeSnapshot | tinyint | NO | — | ((1)) |
| 18 | OrderTypeScopeSnapshot | tinyint | NO | — | ((1)) |

### dbo.tblOrders_status

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdStatus | int | NO | PK#1; IDENTITY | — |
| 2 | StatusName | nvarchar(50) | YES | — | — |
| 3 | isActive | bit | NO | — | ((1)) |

### dbo.tblPointHistory

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdHistory | int | NO | PK#1; IDENTITY | — |
| 2 | IdCard | int | NO | FK__tblPointH__IdCar__79C80F94 → dbo.tblMembershipCard.IdCard | — |
| 3 | ChangeType | nvarchar(10) | YES | — | — |
| 4 | Points | int | YES | — | — |
| 5 | ReferenceId | int | YES | — | — |
| 6 | CreatedDate | datetime | YES | — | (getdate()) |

### dbo.tblPromotion

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdPromotion | int | NO | PK#1; IDENTITY | — |
| 2 | Code | nvarchar(50) | NO | — | — |
| 3 | Name | nvarchar(200) | NO | — | — |
| 4 | Description | nvarchar(1000) | YES | — | — |
| 5 | DiscountType | tinyint | NO | — | — |
| 6 | PercentValue | decimal(5,2) | YES | — | — |
| 7 | FixedAmount | int | YES | — | — |
| 8 | MinOrderAmount | int | NO | — | ((0)) |
| 9 | MaxDiscountAmount | int | YES | — | — |
| 10 | ApplyToAllBranches | bit | NO | — | — |
| 11 | StartAtUtc | datetime2(7) | NO | — | — |
| 12 | EndAtUtc | datetime2(7) | NO | — | — |
| 13 | IsActive | bit | NO | — | (CONVERT([bit],(1))) |
| 14 | CreatedAtUtc | datetime2(7) | NO | — | (sysutcdatetime()) |
| 15 | UpdatedAtUtc | datetime2(7) | YES | — | — |
| 16 | RowVersion | timestamp | NO | — | — |
| 17 | MaxUsesPerCustomer | int | YES | — | — |
| 18 | MaxTotalUses | int | YES | — | — |
| 19 | ProductScope | tinyint | NO | — | ((1)) |
| 20 | OrderTypeScope | tinyint | NO | — | ((1)) |

### dbo.tblPromotionBranch

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdPromotion | int | NO | PK#1; FK_tblPromotionBranch_tblPromotion_IdPromotion → dbo.tblPromotion.IdPromotion | — |
| 2 | IdBranch | int | NO | PK#2; FK_tblPromotionBranch_tblBranch_IdBranch → dbo.tblBranch.IdBranch | — |

### dbo.tblPromotionUsage

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdOrder | int | NO | PK#1; FK_tblPromotionUsage_tblOrder_IdOrder → dbo.tblOrder.IdOrder | — |
| 2 | IdPromotion | int | NO | PK#2; FK_tblPromotionUsage_tblPromotion_IdPromotion → dbo.tblPromotion.IdPromotion | — |
| 3 | IdCustomer | int | NO | FK_tblPromotionUsage_tblCustomer_IdCustomer → dbo.tblCustomer.IdCustomer | — |
| 4 | State | tinyint | NO | — | — |
| 5 | CreatedAtUtc | datetime2(7) | NO | — | — |
| 6 | UpdatedAtUtc | datetime2(7) | NO | — | — |

### dbo.tblRestaurant_info

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | int | NO | PK#1; IDENTITY | — |
| 2 | ResName | nvarchar(255) | NO | — | — |
| 3 | Hotline1 | varchar(15) | YES | — | — |
| 4 | Hotline2 | varchar(15) | YES | — | — |
| 5 | Emai | varchar(255) | YES | — | — |
| 6 | Logo | varchar(255) | YES | — | — |
| 7 | OpeningDay | nvarchar(50) | YES | — | — |
| 8 | OpenTime | time(7) | YES | — | — |
| 9 | CloseTime | time(7) | YES | — | — |
| 10 | SortDescription | nvarchar(255) | YES | — | — |
| 11 | LogDescription | ntext | YES | — | — |

### dbo.tblRole

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdRole | int | NO | PK#1 | — |
| 2 | RoleName | nvarchar(50) | NO | — | — |
| 3 | Description | nvarchar(255) | YES | — | — |

### dbo.tblRolePermission

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdRole | int | NO | PK#1; FK_tblRolePermission_tblRole → dbo.tblRole.IdRole | — |
| 2 | PermissionKey | nvarchar(100) | NO | PK#2 | — |
| 3 | IsAllowed | bit | NO | — | ((0)) |

### dbo.tblSlider

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdSlider | int | NO | PK#1; IDENTITY | — |
| 2 | ImagePath | nvarchar(255) | NO | — | — |
| 3 | Title | nvarchar(255) | YES | — | — |
| 4 | Description | nvarchar(max) | YES | — | — |
| 5 | IsActive | bit | YES | — | — |
| 6 | DisplayOrder | int | YES | — | — |
| 7 | CreatedDate | datetime | NO | — | — |

### dbo.tblTable_status

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdStatus | int | NO | PK#1; IDENTITY | — |
| 2 | StatusName | nvarchar(50) | NO | — | — |
| 3 | isActive | bit | NO | — | ((1)) |
| 4 | Description | nvarchar(255) | YES | — | — |

### dbo.tblTable_type

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdType | int | NO | PK#1; IDENTITY | — |
| 2 | TypeName | nvarchar(50) | NO | — | — |
| 3 | MaxSeats | int | NO | — | — |
| 4 | isActive | bit | NO | — | ((1)) |
| 5 | Description | nvarchar(255) | YES | — | — |

### dbo.tblTables

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdTable | int | NO | PK#1; IDENTITY | — |
| 2 | TableName | nvarchar(50) | NO | — | — |
| 3 | IdArea | int | YES | FK_tblTables_tblArea_IdArea → dbo.tblArea.IdArea; FK_tblTables_tblArea → dbo.tblArea.IdArea | — |
| 4 | IdType | int | YES | FK_tblTables_tblTable_type_IdType → dbo.tblTable_type.IdType; FK_tblTables_tbTable_type → dbo.tblTable_type.IdType | — |
| 5 | IdStatus | int | YES | FK_tblTables_tblTable_status_IdStatus → dbo.tblTable_status.IdStatus; FK_tblTables_tblTable_status → dbo.tblTable_status.IdStatus | — |
| 6 | isActive | bit | NO | — | ((1)) |
| 7 | Description | nvarchar(255) | YES | — | — |

### dbo.tblUser

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdUser | int | NO | PK#1; IDENTITY | — |
| 2 | UserName | nvarchar(50) | YES | — | — |
| 3 | Password | nvarchar(512) | NO | — | — |
| 4 | LastName | nvarchar(50) | YES | — | — |
| 5 | FirstName | nvarchar(50) | NO | — | — |
| 6 | Avatar | nvarchar(255) | YES | — | — |
| 7 | PhoneNumber | varchar(20) | YES | — | — |
| 8 | IdRole | int | YES | FK_tblUser_tblRole → dbo.tblRole.IdRole | — |
| 9 | LastLogin | datetime | YES | — | — |
| 10 | isActive | bit | NO | — | ((1)) |
| 11 | Description | nvarchar(255) | YES | — | — |

### dbo.tblUserBranch

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | IdUser | int | NO | PK#1; FK_tblUserBranch_tblUser → dbo.tblUser.IdUser | — |
| 2 | IdBranch | int | NO | PK#2; FK_tblUserBranch_tblBranch → dbo.tblBranch.IdBranch | — |
| 3 | IsActive | bit | NO | — | ((1)) |
| 4 | AssignedAtUtc | datetime2(7) | NO | — | (sysutcdatetime()) |

### dbo.tblVnpayIpnEvent

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | uniqueidentifier | NO | PK#1 | — |
| 2 | VnpayPaymentId | uniqueidentifier | NO | FK_tblVnpayIpnEvent_tblVnpayPayment_VnpayPaymentId → dbo.tblVnpayPayment.Id | — |
| 3 | Fingerprint | char(64) | NO | — | — |
| 4 | AmountMinor | bigint | NO | — | — |
| 5 | TransactionNo | nvarchar(20) | YES | — | — |
| 6 | ResponseCode | char(2) | NO | — | — |
| 7 | TransactionStatus | char(2) | NO | — | — |
| 8 | ReceivedAtUtc | datetime2(7) | NO | — | — |
| 9 | Outcome | nvarchar(100) | NO | — | — |

### dbo.tblVnpayPayment

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | uniqueidentifier | NO | PK#1 | — |
| 2 | OrderPaymentId | uniqueidentifier | NO | FK_tblVnpayPayment_tblOrderPayment_OrderPaymentId_IdOrder → dbo.tblOrderPayment.Id | — |
| 3 | IdOrder | int | NO | FK_tblVnpayPayment_tblOrderPayment_OrderPaymentId_IdOrder → dbo.tblOrderPayment.IdOrder | — |
| 4 | CustomerUserId | int | NO | FK_tblVnpayPayment_tblUser_CustomerUserId → dbo.tblUser.IdUser | — |
| 5 | TxnRef | nvarchar(32) | NO | — | — |
| 6 | TmnCode | nvarchar(8) | NO | — | — |
| 7 | Environment | nvarchar(10) | NO | — | — |
| 8 | OrderInfo | nvarchar(255) | NO | — | — |
| 9 | TransactionNo | nvarchar(20) | YES | — | — |
| 10 | Amount | int | NO | — | — |
| 11 | Currency | char(3) | NO | — | — |
| 12 | State | tinyint | NO | — | — |
| 13 | CreatedAtUtc | datetime2(7) | NO | — | — |
| 14 | ExpiresAtUtc | datetime2(7) | NO | — | — |
| 15 | ConfirmedAtUtc | datetime2(7) | YES | — | — |
| 16 | IpnReceivedAtUtc | datetime2(7) | YES | — | — |
| 17 | ResponseCode | char(2) | YES | — | — |
| 18 | TransactionStatus | char(2) | YES | — | — |
| 19 | ReviewReason | nvarchar(100) | YES | — | — |
| 20 | RowVersion | timestamp | NO | — | — |

### dbo.tblVnpayRefund

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | uniqueidentifier | NO | PK#1 | — |
| 2 | RequestKey | uniqueidentifier | NO | — | — |
| 3 | RequestId | nvarchar(32) | NO | — | — |
| 4 | VnpayPaymentId | uniqueidentifier | NO | FK_tblVnpayRefund_tblVnpayPayment_VnpayPaymentId → dbo.tblVnpayPayment.Id | — |
| 5 | OrderPaymentId | uniqueidentifier | NO | FK_tblVnpayRefund_tblOrderPayment_OrderPaymentId_IdOrder → dbo.tblOrderPayment.Id | — |
| 6 | IdOrder | int | NO | FK_tblVnpayRefund_tblOrderPayment_OrderPaymentId_IdOrder → dbo.tblOrderPayment.IdOrder | — |
| 7 | Amount | int | NO | — | — |
| 8 | CapturedSnapshot | int | NO | — | — |
| 9 | TransactionType | char(2) | NO | — | — |
| 10 | Reason | nvarchar(500) | NO | — | — |
| 11 | ActorId | int | NO | FK_tblVnpayRefund_tblUser_ActorId → dbo.tblUser.IdUser | — |
| 12 | CreatedAtUtc | datetime2(7) | NO | — | — |
| 13 | State | tinyint | NO | — | — |
| 14 | CompletedAtUtc | datetime2(7) | YES | — | — |
| 15 | ResponseCode | char(2) | YES | — | — |
| 16 | TransactionStatus | char(2) | YES | — | — |
| 17 | ProviderTransactionNo | nvarchar(20) | YES | — | — |
| 18 | RowVersion | timestamp | NO | — | — |

### dbo.tblVnpayRefundAudit

| # | Cột | Kiểu SQL | NULL? | PK / FK / thuộc tính | Default |
| --- | --- | --- | --- | --- | --- |
| 1 | Id | uniqueidentifier | NO | PK#1 | — |
| 2 | RefundId | uniqueidentifier | NO | FK_tblVnpayRefundAudit_tblVnpayRefund_RefundId → dbo.tblVnpayRefund.Id | — |
| 3 | Fingerprint | char(64) | NO | — | — |
| 4 | Outcome | nvarchar(40) | NO | — | — |
| 5 | AmountDelta | int | NO | — | — |
| 6 | RecordedAtUtc | datetime2(7) | NO | — | — |

## 11. Phụ lục B — indexes, CHECK, FK/cardinality và SQL objects

Metadata cập nhật read-only ngày 10/12/2026. PK nằm trong index inventory, không cộng lại. FILTER và thứ tự key giữ đúng SQL; INCLUDE không thuộc khóa. Không đo index usage đủ chu kỳ để đề xuất xóa index vì “ít dùng”.


| Bảng | Index | Loại / UNIQUE | Key theo thứ tự | INCLUDE | FILTER |
| --- | --- | --- | --- | --- | --- |
| dbo.tblOrder | PK__tblOrder__C38F3009D591CF92 | PK; CLUSTERED; UNIQUE | IdOrder ASC | — | — |
| dbo.tblBookingEmailOutbox | PK_tblBookingEmailOutbox | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblBookingEmailOutbox | UQ_tblBookingEmailOutbox_Event | NONCLUSTERED; UNIQUE | BookingId ASC, EventType ASC | — | — |
| dbo.tblBookingEmailOutbox | IX_tblBookingEmailOutbox_Status_Time | NONCLUSTERED; NONUNIQUE | Status ASC, CreatedAtUtc ASC | — | — |
| dbo.tblOrderPayment | PK_tblOrderPayment | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblOrderPayment | AK_tblOrderPayment_Id_IdOrder | NONCLUSTERED; UNIQUE | Id ASC, IdOrder ASC | — | — |
| dbo.tblOrderPayment | IX_tblOrderPayment_ActorId | NONCLUSTERED; NONUNIQUE | ActorId ASC | — | — |
| dbo.tblOrderPayment | IX_tblOrderPayment_IdOrder_Status | NONCLUSTERED; NONUNIQUE | IdOrder ASC, Status ASC | — | — |
| dbo.tblOrderPayment | IX_tblOrderPayment_RequestIdempotencyKey | NONCLUSTERED; UNIQUE | RequestIdempotencyKey ASC | — | — |
| dbo.tblBranch | PK__tbl_dm_b__54205B04E6E4676C | PK; CLUSTERED; UNIQUE | IdBranch ASC | — | — |
| dbo.tblFeedback | PK__tblFeedb__3214EC0777CCE90E | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblOrderPaymentAdjustment | PK_tblOrderPaymentAdjustment | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblOrderPaymentAdjustment | IX_tblOrderPaymentAdjustment_ActorId | NONCLUSTERED; NONUNIQUE | ActorId ASC | — | — |
| dbo.tblOrderPaymentAdjustment | IX_tblOrderPaymentAdjustment_IdOrder_AdjustedAtUtc | NONCLUSTERED; NONUNIQUE | IdOrder ASC, AdjustedAtUtc ASC | — | — |
| dbo.tblOrderPaymentAdjustment | IX_tblOrderPaymentAdjustment_IdOrderPayment_IdOrder | NONCLUSTERED; NONUNIQUE | IdOrderPayment ASC, IdOrder ASC | — | — |
| dbo.tblOrderPaymentAdjustment | IX_tblOrderPaymentAdjustment_IdOrderPayment_Revision | NONCLUSTERED; UNIQUE | IdOrderPayment ASC, Revision ASC | — | — |
| dbo.tblOrderPaymentAdjustment | IX_tblOrderPaymentAdjustment_RequestIdempotencyKey | NONCLUSTERED; UNIQUE | RequestIdempotencyKey ASC | — | — |
| dbo.tblVnpayPayment | PK_tblVnpayPayment | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblVnpayPayment | IX_tblVnpayPayment_CustomerUserId | NONCLUSTERED; NONUNIQUE | CustomerUserId ASC | — | — |
| dbo.tblVnpayPayment | IX_tblVnpayPayment_Environment_TmnCode_TransactionNo | NONCLUSTERED; UNIQUE | Environment ASC, TmnCode ASC, TransactionNo ASC | — | ([TransactionNo] IS NOT NULL) |
| dbo.tblVnpayPayment | IX_tblVnpayPayment_IdOrder_State | NONCLUSTERED; NONUNIQUE | IdOrder ASC, State ASC | — | — |
| dbo.tblVnpayPayment | IX_tblVnpayPayment_OrderPaymentId | NONCLUSTERED; UNIQUE | OrderPaymentId ASC | — | — |
| dbo.tblVnpayPayment | IX_tblVnpayPayment_OrderPaymentId_IdOrder | NONCLUSTERED; NONUNIQUE | OrderPaymentId ASC, IdOrder ASC | — | — |
| dbo.tblVnpayPayment | IX_tblVnpayPayment_TxnRef | NONCLUSTERED; UNIQUE | TxnRef ASC | — | — |
| dbo.tblOrder_detail | PK__tbl_orde__3214EC07DAB7C8A3 | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblOrder_detail | IX_tblOrder_detail_IdCombo | NONCLUSTERED; NONUNIQUE | IdCombo ASC | — | — |
| dbo.tblVnpayIpnEvent | PK_tblVnpayIpnEvent | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblVnpayIpnEvent | IX_tblVnpayIpnEvent_VnpayPaymentId_Fingerprint | NONCLUSTERED; UNIQUE | VnpayPaymentId ASC, Fingerprint ASC | — | — |
| dbo.tblMomoPayment | PK_tblMomoPayment | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblMomoPayment | IX_tblMomoPayment_IdOrder | NONCLUSTERED; UNIQUE | IdOrder ASC | — | ([State]=(0)) |
| dbo.tblMomoPayment | IX_tblMomoPayment_MomoOrderId | NONCLUSTERED; UNIQUE | MomoOrderId ASC | — | — |
| dbo.tblMomoPayment | IX_tblMomoPayment_PartnerCode_TransId | NONCLUSTERED; UNIQUE | PartnerCode ASC, TransId ASC | — | ([TransId] IS NOT NULL) |
| dbo.tblMomoPayment | IX_tblMomoPayment_RequestId | NONCLUSTERED; UNIQUE | RequestId ASC | — | — |
| dbo.tblPromotion | PK_tblPromotion | PK; CLUSTERED; UNIQUE | IdPromotion ASC | — | — |
| dbo.tblPromotion | IX_tblPromotion_Code | NONCLUSTERED; UNIQUE | Code ASC | — | — |
| dbo.tblVnpayRefund | PK_tblVnpayRefund | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblVnpayRefund | IX_tblVnpayRefund_ActorId | NONCLUSTERED; NONUNIQUE | ActorId ASC | — | — |
| dbo.tblVnpayRefund | IX_tblVnpayRefund_OrderPaymentId_IdOrder | NONCLUSTERED; NONUNIQUE | OrderPaymentId ASC, IdOrder ASC | — | — |
| dbo.tblVnpayRefund | IX_tblVnpayRefund_ProviderTransactionNo | NONCLUSTERED; UNIQUE | ProviderTransactionNo ASC | — | ([ProviderTransactionNo] IS NOT NULL) |
| dbo.tblVnpayRefund | IX_tblVnpayRefund_RequestId | NONCLUSTERED; UNIQUE | RequestId ASC | — | — |
| dbo.tblVnpayRefund | IX_tblVnpayRefund_RequestKey | NONCLUSTERED; UNIQUE | RequestKey ASC | — | — |
| dbo.tblVnpayRefund | IX_tblVnpayRefund_VnpayPaymentId_State | NONCLUSTERED; NONUNIQUE | VnpayPaymentId ASC, State ASC | — | — |
| dbo.tblVnpayRefundAudit | PK_tblVnpayRefundAudit | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblVnpayRefundAudit | IX_tblVnpayRefundAudit_RefundId | NONCLUSTERED; UNIQUE | RefundId ASC | — | ([AmountDelta]<(0)) |
| dbo.tblVnpayRefundAudit | IX_tblVnpayRefundAudit_RefundId_Fingerprint | NONCLUSTERED; UNIQUE | RefundId ASC, Fingerprint ASC | — | — |
| dbo.tblOrderPromotion | PK_tblOrderPromotion | PK; CLUSTERED; UNIQUE | IdOrder ASC | — | — |
| dbo.tblOrderPromotion | IX_tblOrderPromotion_IdBranchSnapshot | NONCLUSTERED; NONUNIQUE | IdBranchSnapshot ASC | — | — |
| dbo.tblOrderPromotion | IX_tblOrderPromotion_IdPromotion | NONCLUSTERED; NONUNIQUE | IdPromotion ASC | — | — |
| dbo.tblCombo | PK_tblCombo | PK; CLUSTERED; UNIQUE | IdCombo ASC | — | — |
| dbo.sysdiagrams | PK__sysdiagr__C2B05B619186737E | PK; CLUSTERED; UNIQUE | diagram_id ASC | — | — |
| dbo.sysdiagrams | UK_principal_name | NONCLUSTERED; UNIQUE | principal_id ASC, name ASC | — | — |
| dbo.tblBooking_status | PK__tblBooki__B450643A6D33B119 | PK; CLUSTERED; UNIQUE | IdStatus ASC | — | — |
| dbo.tblSlider | PK__tblSlide__9DED13A9D8FA8685 | PK; CLUSTERED; UNIQUE | IdSlider ASC | — | — |
| dbo.tblComboItem | PK_tblComboItem | PK; CLUSTERED; UNIQUE | IdCombo ASC, IdMenuItem ASC | — | — |
| dbo.tblComboItem | IX_tblComboItem_IdMenuItem | NONCLUSTERED; NONUNIQUE | IdMenuItem ASC | — | — |
| dbo.tblPromotionBranch | PK_tblPromotionBranch | PK; CLUSTERED; UNIQUE | IdPromotion ASC, IdBranch ASC | — | — |
| dbo.tblPromotionBranch | IX_tblPromotionBranch_IdBranch_IdPromotion | NONCLUSTERED; NONUNIQUE | IdBranch ASC, IdPromotion ASC | — | — |
| dbo.__EFMigrationsHistory | PK___EFMigrationsHistory | PK; CLUSTERED; UNIQUE | MigrationId ASC | — | — |
| dbo.tblComboBranch | PK_tblComboBranch | PK; CLUSTERED; UNIQUE | IdCombo ASC, IdBranch ASC | — | — |
| dbo.tblComboBranch | IX_tblComboBranch_IdBranch_IdCombo | NONCLUSTERED; NONUNIQUE | IdBranch ASC, IdCombo ASC | — | — |
| dbo.tblOrderComboComponent | PK_tblOrderComboComponent | PK; CLUSTERED; UNIQUE | OrderDetailId ASC, IdMenuItem ASC | — | — |
| dbo.tblOrderComboComponent | IX_tblOrderComboComponent_IdMenuItem | NONCLUSTERED; NONUNIQUE | IdMenuItem ASC | — | — |
| dbo.tblOrder_cancelled | PK__tblOrder__3214EC07CA743DEA | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblOrders_status | PK__tblOrder__B450643A5A759CB9 | PK; CLUSTERED; UNIQUE | IdStatus ASC | — | — |
| dbo.tblRolePermission | PK_tblRolePermission | PK; CLUSTERED; UNIQUE | IdRole ASC, PermissionKey ASC | — | — |
| dbo.tblUserBranch | PK_tblUserBranch | PK; CLUSTERED; UNIQUE | IdUser ASC, IdBranch ASC | — | — |
| dbo.tblUserBranch | IX_tblUserBranch_IdBranch_IsActive | NONCLUSTERED; NONUNIQUE | IdBranch ASC, IsActive ASC, IdUser ASC | — | — |
| dbo.tblRestaurant_info | PK__tblResta__3214EC0758946D22 | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblMenuReview | PK__tblMenuR__17E79C489D29732A | PK; CLUSTERED; UNIQUE | IdMenuReview ASC | — | — |
| dbo.tblMenuItem | PK__tblMenuI__77CE2ED630C1DBE6 | PK; CLUSTERED; UNIQUE | IdMenuItem ASC | — | — |
| dbo.tblMenu | PK__tbl_Menu__4D7EA8E1088292E6 | PK; CLUSTERED; UNIQUE | IdMenu ASC | — | — |
| dbo.tblContact | PK_tblContact | PK; CLUSTERED; UNIQUE | IdContact ASC | — | — |
| dbo.tblBranchDeliverySetting | PK_tblBranchDeliverySetting | PK; CLUSTERED; UNIQUE | IdBranch ASC | — | — |
| dbo.tblBooking | PK__tblBooki__7271F576FCC456F8 | PK; CLUSTERED; UNIQUE | IdBooking ASC | — | — |
| dbo.tblBooking | IX_tblBooking_IdTable | NONCLUSTERED; NONUNIQUE | IdTable ASC | — | — |
| dbo.tblBooking | IX_tblBooking_FinishedByUserId | NONCLUSTERED; NONUNIQUE | FinishedByUserId ASC | — | — |
| dbo.tblBooking | UX_tblBooking_CheckoutRequestKey | NONCLUSTERED; UNIQUE | CheckoutRequestKey ASC | — | ([CheckoutRequestKey] IS NOT NULL) |
| dbo.tblOrderDelivery | PK_tblOrderDelivery | PK; CLUSTERED; UNIQUE | IdOrder ASC | — | — |
| dbo.tblOrderDelivery | IX_tblOrderDelivery_IdBranch_State_ScheduledForUtc | NONCLUSTERED; NONUNIQUE | IdBranch ASC, State ASC, ScheduledForUtc ASC | — | — |
| dbo.tblRole | PK__tblRole__B436905475AEE189 | PK; CLUSTERED; UNIQUE | IdRole ASC | — | — |
| dbo.BookingCancellation | PK_BookingCancellation | PK; CLUSTERED; UNIQUE | BookingId ASC | — | — |
| dbo.BookingCancellation | IX_BookingCancellation_CancelledByUserId | NONCLUSTERED; NONUNIQUE | CancelledByUserId ASC | — | — |
| dbo.tblUser | PK__tblUser__B7C926386DB03040 | PK; CLUSTERED; UNIQUE | IdUser ASC | — | — |
| dbo.tblUser | IX_tblUser_UserName | NONCLUSTERED; UNIQUE | UserName ASC | — | — |
| dbo.tblArea | PK__tbl_dm_a__2FC141AA5BBC2A48 | PK; CLUSTERED; UNIQUE | IdArea ASC | — | — |
| dbo.tblOrderDeliveryEvent | PK_tblOrderDeliveryEvent | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblOrderDeliveryEvent | IX_tblOrderDeliveryEvent_ActorUserId | NONCLUSTERED; NONUNIQUE | ActorUserId ASC | — | — |
| dbo.tblOrderDeliveryEvent | IX_tblOrderDeliveryEvent_IdOrder_OccurredAtUtc_Id | NONCLUSTERED; NONUNIQUE | IdOrder ASC, OccurredAtUtc ASC, Id ASC | — | — |
| dbo.tblOrderDeliveryEvent | IX_tblOrderDeliveryEvent_RequestKey | NONCLUSTERED; UNIQUE | RequestKey ASC | — | — |
| dbo.tblCustomer | PK__tblCusto__DB43864A73E1097D | PK; CLUSTERED; UNIQUE | IdCustomer ASC | — | — |
| dbo.tblTable_type | PK__tbTable___9A39EABC1950DA09 | PK; CLUSTERED; UNIQUE | IdType ASC | — | — |
| dbo.tblMembershipCard | PK__tblMembe__3B7B33C23C6489B9 | PK; CLUSTERED; UNIQUE | IdCard ASC | — | — |
| dbo.tblMembershipCard | UQ__tblMembe__A4E9FFE97E97D5DA | NONCLUSTERED; UNIQUE | CardNumber ASC | — | — |
| dbo.tblMembershipCard | UQ__tblMembe__DB43864B611A109B | NONCLUSTERED; UNIQUE | IdCustomer ASC | — | — |
| dbo.tblTables | PK__tbl_tabl__175D4A54AB5D11CC | PK; CLUSTERED; UNIQUE | IdTable ASC | — | — |
| dbo.tblTables | IX_tblTables_IdArea | NONCLUSTERED; NONUNIQUE | IdArea ASC | — | — |
| dbo.tblPromotionUsage | PK_tblPromotionUsage | PK; CLUSTERED; UNIQUE | IdOrder ASC, IdPromotion ASC | — | — |
| dbo.tblPromotionUsage | IX_tblPromotionUsage_IdCustomer | NONCLUSTERED; NONUNIQUE | IdCustomer ASC | — | — |
| dbo.tblPromotionUsage | IX_tblPromotionUsage_IdOrder | NONCLUSTERED; UNIQUE | IdOrder ASC | — | ([State]<(2)) |
| dbo.tblPromotionUsage | IX_tblPromotionUsage_IdPromotion_IdCustomer_State | NONCLUSTERED; NONUNIQUE | IdPromotion ASC, IdCustomer ASC, State ASC | — | — |
| dbo.tblAiConversation | PK_tblAiConversation | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblAiConversation | IX_tblAiConversation_IdUser_UpdatedAtUtc_Id | NONCLUSTERED; NONUNIQUE | IdUser ASC, UpdatedAtUtc ASC, Id ASC | — | — |
| dbo.tblMenuCategory | PK__tblMenuC__CBD74706E56F72C7 | PK; CLUSTERED; UNIQUE | IdCategory ASC | — | — |
| dbo.tblPointHistory | PK__tblPoint__6845136F2CE8EB07 | PK; CLUSTERED; UNIQUE | IdHistory ASC | — | — |
| dbo.tblTable_status | PK__tblTable__B450643A10F4B1C9 | PK; CLUSTERED; UNIQUE | IdStatus ASC | — | — |
| dbo.tblBookingConfirmation | PK_tblBookingConfirmation | PK; CLUSTERED; UNIQUE | BookingId ASC | — | — |
| dbo.tblBookingConfirmation | IX_tblBookingConfirmation_Actor_Time | NONCLUSTERED; NONUNIQUE | ConfirmedByUserId ASC, ConfirmedAtUtc ASC | — | — |
| dbo.tblBookingConfirmation | IX_tblBookingConfirmation_Table | NONCLUSTERED; NONUNIQUE | FirstTableId ASC | — | — |
| dbo.tblAiMessage | PK_tblAiMessage | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblAiMessage | IX_tblAiMessage_ConversationId_Id | NONCLUSTERED; NONUNIQUE | ConversationId ASC, Id ASC | — | — |
| dbo.tblAiMessage | IX_tblAiMessage_ConversationId_ClientRequestId | NONCLUSTERED; UNIQUE | ConversationId ASC, ClientRequestId ASC | — | ([ClientRequestId] IS NOT NULL) |
| dbo.tblBookingRefundRequest | PK_tblBookingRefundRequest | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblBookingRefundRequest | UQ_tblBookingRefundRequest_Payment | NONCLUSTERED; UNIQUE | MomoPaymentId ASC | — | — |
| dbo.tblBookingRefundRequest | IX_tblBookingRefundRequest_Booking_Time | NONCLUSTERED; NONUNIQUE | BookingId ASC, RequestedAtUtc ASC | — | — |
| dbo.tblBookingRefundRequest | IX_tblBookingRefundRequest_Status_Time | NONCLUSTERED; NONUNIQUE | Status ASC, RequestedAtUtc ASC | — | — |
| dbo.tblAiAction | PK_tblAiAction | PK; CLUSTERED; UNIQUE | Id ASC | — | — |
| dbo.tblAiAction | IX_tblAiAction_ConversationId_Status_ExpiresAtUtc | NONCLUSTERED; NONUNIQUE | ConversationId ASC, Status ASC, ExpiresAtUtc ASC | — | — |

### CHECK constraints

69 CHECK đều enabled/trusted. Biểu thức là SQL thật, không coi CHECK tự động thay thế mọi guard trong service.

| Bảng | CHECK | Biểu thức |
| --- | --- | --- |
| dbo.tblAiAction | CK_tblAiAction_Codes | (([ActionType]=(3) OR [ActionType]=(2) OR [ActionType]=(1)) AND ([Status]=(3) OR [Status]=(2) OR [Status]=(1) OR [Status]=(0))) |
| dbo.tblAiAction | CK_tblAiAction_Payload | (isjson([PayloadJson])=(1) AND datalength([PayloadJson])<=(16000) AND [ExpiresAtUtc]>[CreatedAtUtc]) |
| dbo.tblBookingRefundRequest | CK_tblBookingRefundRequest_Amount | ([RequestedAmount]>(0) AND [CapturedAmountSnapshot]>(0) AND [RequestedAmount]<=[CapturedAmountSnapshot]) |
| dbo.tblBookingRefundRequest | CK_tblBookingRefundRequest_Source | (([RequestSource]=(3) OR [RequestSource]=(1)) AND [GuestGrantFingerprint] IS NULL AND ([RequestSource]=(1) AND [RequestedByUserId] IS NOT NULL OR [RequestSource]=(3) AND [RequestedByUserId] IS NULL)) |
| dbo.tblBookingRefundRequest | CK_tblBookingRefundRequest_Status | ([Status]=(2) OR [Status]=(1) OR [Status]=(0)) |
| dbo.tblBookingRefundRequest | CK_tblBookingRefundRequest_Processing | ([Status]=(0) AND [ProcessedAtUtc] IS NULL AND [ProcessedByUserId] IS NULL OR ([Status]=(2) OR [Status]=(1)) AND [ProcessedAtUtc] IS NOT NULL AND [ProcessedByUserId] IS NOT NULL AND [ProcessedAtUtc]>=[RequestedAtUtc]) |
| dbo.tblBookingEmailOutbox | CK_tblBookingEmailOutbox_Event | ([EventType]=(2) OR [EventType]=(1)) |
| dbo.tblBookingEmailOutbox | CK_tblBookingEmailOutbox_Status | ([Status]=(5) OR [Status]=(4) OR [Status]=(3) OR [Status]=(2) OR [Status]=(1) OR [Status]=(0)) |
| dbo.tblBookingEmailOutbox | CK_tblBookingEmailOutbox_Attempts | ([AttemptCount]>=(0)) |
| dbo.tblBookingEmailOutbox | CK_tblBookingEmailOutbox_Sent | ([Status]=(2) AND [SentAtUtc] IS NOT NULL OR [Status]<>(2) AND [SentAtUtc] IS NULL) |
| dbo.tblOrderPayment | CK_tblOrderPayment_BankEvidence | ([PaymentMethod]<>(1) OR len(ltrim(rtrim(coalesce([Evidence],''))))>(0)) |
| dbo.tblOrderPayment | CK_tblOrderPayment_Codes | (([Status]=(5) OR [Status]=(4) OR [Status]=(3) OR [Status]=(2) OR [Status]=(1) OR [Status]=(0)) AND (([PaymentMethod]=(1) OR [PaymentMethod]=(0)) AND [PaymentProvider]=(0) OR [PaymentMethod]=(2) AND [PaymentProvider]=(1))) |
| dbo.tblOrderPayment | CK_tblOrderPayment_Confirmation | ([Status]=(1) AND [ConfirmedAtUtc] IS NOT NULL AND [ConfirmedAtUtc]>=[CreatedAtUtc] OR [Status]<>(1) AND [ConfirmedAtUtc] IS NULL) |
| dbo.tblOrderPaymentAdjustment | CK_tblOrderPaymentAdjustment_Values | ([Amount]>(0) AND [Revision]>(0) AND ([BeforeMethod]=(1) OR [BeforeMethod]=(0)) AND ([AfterMethod]=(1) OR [AfterMethod]=(0)) AND [BeforeMethod]<>[AfterMethod] AND len(ltrim(rtrim([Reason])))>(0) AND len(ltrim(rtrim([Evidence])))>(0)) |
| dbo.tblOrderPaymentAdjustment | CK_tblOrderPaymentAdjustment_Window | ([AdjustedAtUtc]>=[OriginalConfirmedAtUtc] AND [AdjustedAtUtc]<=dateadd(minute,(60),[OriginalConfirmedAtUtc])) |
| dbo.tblVnpayPayment | CK_tblVnpayPayment_Money | ([Amount]>(0) AND [Currency]='VND') |
| dbo.tblVnpayPayment | CK_tblVnpayPayment_State | (([State]=(5) OR [State]=(4) OR [State]=(3) OR [State]=(2) OR [State]=(1) OR [State]=(0)) AND [ExpiresAtUtc]>[CreatedAtUtc] AND ([Environment]='Production' OR [Environment]='Sandbox')) |
| dbo.tblVnpayPayment | CK_tblVnpayPayment_Success | ([State]=(2) AND [ConfirmedAtUtc] IS NOT NULL AND [IpnReceivedAtUtc] IS NOT NULL AND [TransactionNo] IS NOT NULL AND [ResponseCode] IS NOT NULL AND [TransactionStatus] IS NOT NULL AND [ResponseCode]='00' AND [TransactionStatus]='00' OR [State]<>(2) AND [ConfirmedAtUtc] IS NULL) |
| dbo.tblVnpayIpnEvent | CK_tblVnpayIpnEvent_Amount | ([AmountMinor]>=(0)) |
| dbo.tblVnpayRefund | CK_tblVnpayRefund_Amount | ([Amount]>(0) AND [CapturedSnapshot]>(0) AND [Amount]<=[CapturedSnapshot] AND ([TransactionType]='03' OR [TransactionType]='02' AND [Amount]=[CapturedSnapshot])) |
| dbo.tblVnpayRefund | CK_tblVnpayRefund_State | (([State]=(3) OR [State]=(2) OR [State]=(1) OR [State]=(0)) AND ([TransactionType]='03' OR [TransactionType]='02') AND len([RequestId])=(32) AND [ActorId]>(0) AND [IdOrder]>(0) AND len(ltrim(rtrim([Reason])))>=(5) AND [RequestKey]<>'00000000-0000-0000-0000-000000000000') |
| dbo.tblVnpayRefund | CK_tblVnpayRefund_Success | ([State]=(2) AND [CompletedAtUtc] IS NOT NULL AND [CompletedAtUtc]>=[CreatedAtUtc] AND [ProviderTransactionNo] IS NOT NULL AND len([ProviderTransactionNo])>(0) AND [ResponseCode] IS NOT NULL AND [ResponseCode]='00' AND [TransactionStatus] IS NOT NULL AND [TransactionStatus]='00' OR [State]<>(2) AND [CompletedAtUtc] IS NULL) |
| dbo.tblPromotion | CK_tblPromotion_Code | (len(ltrim(rtrim([Code])))>(0)) |
| dbo.tblPromotion | CK_tblPromotion_Discount | ([DiscountType]=(1) AND [PercentValue] IS NOT NULL AND [PercentValue]>(0) AND [PercentValue]<=(100) AND [FixedAmount] IS NULL OR [DiscountType]=(2) AND [FixedAmount] IS NOT NULL AND [FixedAmount]>(0) AND [PercentValue] IS NULL AND [MaxDiscountAmount] IS NULL) |
| dbo.tblPromotion | CK_tblPromotion_MaxDiscountAmount | ([MaxDiscountAmount] IS NULL OR [MaxDiscountAmount]>(0)) |
| dbo.tblPromotion | CK_tblPromotion_MinOrderAmount | ([MinOrderAmount]>=(0)) |
| dbo.tblPromotion | CK_tblPromotion_Name | (len(ltrim(rtrim([Name])))>(0)) |
| dbo.tblPromotion | CK_tblPromotion_Period | ([StartAtUtc]<[EndAtUtc]) |
| dbo.tblVnpayRefundAudit | CK_tblVnpayRefundAudit_Delta | ([Outcome]='SUCCEEDED' AND [AmountDelta]<(0) OR [Outcome]<>'SUCCEEDED' AND [AmountDelta]=(0)) |
| dbo.tblOrderPromotion | CK_tblOrderPromotion_Code | (len(ltrim(rtrim([PromotionCodeSnapshot])))>(0)) |
| dbo.tblOrderPromotion | CK_tblOrderPromotion_ConfirmedAt | ([ConfirmedAtUtc] IS NULL OR [ConfirmedAtUtc]>=[AppliedAtUtc]) |
| dbo.tblOrderPromotion | CK_tblOrderPromotion_Discount | ([DiscountTypeSnapshot]=(1) AND [PercentValueSnapshot] IS NOT NULL AND [PercentValueSnapshot]>(0) AND [PercentValueSnapshot]<=(100) AND [FixedAmountSnapshot] IS NULL OR [DiscountTypeSnapshot]=(2) AND [FixedAmountSnapshot] IS NOT NULL AND [FixedAmountSnapshot]>(0) AND [PercentValueSnapshot] IS NULL AND [MaxDiscountAmountSnapshot] IS NULL) |
| dbo.tblOrderPromotion | CK_tblOrderPromotion_DiscountAmount | ([DiscountAmount]>(0) AND [DiscountAmount]<=[EligibleAmount]) |
| dbo.tblOrderPromotion | CK_tblOrderPromotion_EligibleAmount | ([EligibleAmount]>(0) AND [MinOrderAmountSnapshot]>=(0) AND [EligibleAmount]>=[MinOrderAmountSnapshot]) |
| dbo.tblCombo | CK_tblCombo_Price | ([Price]>(0)) |
| dbo.tblOrderPromotion | CK_tblOrderPromotion_MaxDiscountAmount | ([MaxDiscountAmountSnapshot] IS NULL OR [MaxDiscountAmountSnapshot]>(0) AND [DiscountAmount]<=[MaxDiscountAmountSnapshot]) |
| dbo.tblCombo | CK_tblCombo_Name | (len(ltrim(rtrim([Name])))>(0)) |
| dbo.tblOrderPromotion | CK_tblOrderPromotion_Name | (len(ltrim(rtrim([PromotionNameSnapshot])))>(0)) |
| dbo.tblBooking_status | CK__tblBookin__isAct__59FA5E80 | ([isActive]=(1) OR [isActive]=(0)) |
| dbo.tblOrderPromotion | CK_tblOrderPromotion_QuotePeriod | ([QuoteExpiresAtUtc]>[AppliedAtUtc]) |
| dbo.tblComboItem | CK_tblComboItem_Quantity | ([Quantity]>(0)) |
| dbo.tblOrderComboComponent | CK_tblOrderComboComponent_Quantity | ([QuantityPerCombo]>(0)) |
| dbo.tblOrderComboComponent | CK_tblOrderComboComponent_Cost | ([UnitCostSnapshot] IS NULL OR [UnitCostSnapshot]>=(0)) |
| dbo.tblOrders_status | CK__tblOrders__isAct__5DCAEF64 | ([isActive]=(1) OR [isActive]=(0)) |
| dbo.tblPromotion | CK_tblPromotion_ProductScope | ([ProductScope]=(3) OR [ProductScope]=(2) OR [ProductScope]=(1)) |
| dbo.tblOrderPromotion | CK_tblOrderPromotion_ProductScope | ([ProductScopeSnapshot]=(3) OR [ProductScopeSnapshot]=(2) OR [ProductScopeSnapshot]=(1)) |
| dbo.tblOrder_detail | CK_tblOrder_detail_Product | ([IdMenuItem] IS NOT NULL AND [IdCombo] IS NULL OR [IdMenuItem] IS NULL AND [IdCombo] IS NOT NULL) |
| dbo.tblBranchDeliverySetting | CK_tblBranchDeliverySetting_Money | ([FlatFee]>=(0) AND ([FreeShippingThreshold] IS NULL OR [FreeShippingThreshold]>=(0))) |
| dbo.tblOrderDelivery | CK_tblOrderDelivery_Codes | (([State]=(7) OR [State]=(6) OR [State]=(5) OR [State]=(4) OR [State]=(3) OR [State]=(2) OR [State]=(1)) AND ([PaymentChoice]=(2) OR [PaymentChoice]=(1))) |
| dbo.tblOrderDelivery | CK_tblOrderDelivery_Contact | (len(ltrim(rtrim([RecipientName])))>(0) AND len(ltrim(rtrim([Phone])))>(0) AND len(ltrim(rtrim([Address])))>(0)) |
| dbo.tblOrderDelivery | CK_tblOrderDelivery_Fee | ([FlatFeeSnapshot]>=(0) AND [FeeBasisSnapshot]>=(0) AND ([FreeShippingThresholdSnapshot] IS NULL OR [FreeShippingThresholdSnapshot]>=(0))) |
| dbo.tblOrderDelivery | CK_tblOrderDelivery_Schedule | ([Mode]=(1) AND [ScheduledForUtc] IS NULL OR [Mode]=(2) AND [ScheduledForUtc] IS NOT NULL) |
| dbo.tblArea | CK__tbl_dm_ar__isAct__4D94879B | ([isActive]=(1) OR [isActive]=(0)) |
| dbo.tblOrderDeliveryEvent | CK_tblOrderDeliveryEvent_Reason | (NOT ([ToState]=(7) OR [ToState]=(6)) OR len(ltrim(rtrim(coalesce([Reason],''))))>(0)) |
| dbo.tblOrderDeliveryEvent | CK_tblOrderDeliveryEvent_State | (([ToState]=(7) OR [ToState]=(6) OR [ToState]=(5) OR [ToState]=(4) OR [ToState]=(3) OR [ToState]=(2) OR [ToState]=(1)) AND ([FromState] IS NULL OR ([FromState]=(7) OR [FromState]=(6) OR [FromState]=(5) OR [FromState]=(4) OR [FromState]=(3) OR [FromState]=(2) OR [FromState]=(1)) AND [FromState]<>[ToState])) |
| dbo.tblOrder | CK_tblOrder_Delivery | (([OrderType]=(2) OR [OrderType]=(1)) AND [DeliveryFeeAmount]>=(0) AND ([OrderType]=(1) AND [DeliveryFeeAmount]=(0) OR [OrderType]=(2) AND [IdBooking] IS NULL AND [IdTable] IS NULL)) |
| dbo.tblPromotion | CK_tblPromotion_OrderTypeScope | ([OrderTypeScope]=(3) OR [OrderTypeScope]=(2) OR [OrderTypeScope]=(1)) |
| dbo.tblOrderPromotion | CK_tblOrderPromotion_OrderTypeScope | ([OrderTypeScopeSnapshot]=(3) OR [OrderTypeScopeSnapshot]=(2) OR [OrderTypeScopeSnapshot]=(1)) |
| dbo.tblOrderPayment | CK_tblOrderPayment_Money | ([Amount]>(0) AND [GoodsSnapshot]>=(0) AND [DeliveryFeeSnapshot]>=(0) AND [PromotionSnapshot]>=(0) AND [RedeemSnapshot]>=(0) AND [PointsSnapshot]>=(0) AND (CONVERT([bigint],[PromotionSnapshot])+[RedeemSnapshot])<=[GoodsSnapshot] AND [PayableSnapshot]=(((CONVERT([bigint],[GoodsSnapshot])-[PromotionSnapshot])-[RedeemSnapshot])+[DeliveryFeeSnapshot]) AND [Amount]<=[PayableSnapshot] AND [Currency]='VND') |
| dbo.tblTable_type | CK__tbTable_t__isAct__52593CB8 | ([isActive]=(1) OR [isActive]=(0)) |
| dbo.tblCombo | CK_tblCombo_OrderTypeScope | ([OrderTypeScope]=(3) OR [OrderTypeScope]=(2) OR [OrderTypeScope]=(1)) |
| dbo.tblPromotionUsage | CK_tblPromotionUsage_State | ([State]=(2) OR [State]=(1) OR [State]=(0)) |
| dbo.tblPromotionUsage | CK_tblPromotionUsage_Time | ([UpdatedAtUtc]>=[CreatedAtUtc]) |
| dbo.tblPromotion | CK_tblPromotion_MaxUsesPerCustomer | ([MaxUsesPerCustomer] IS NULL OR [MaxUsesPerCustomer]>(0)) |
| dbo.tblPromotion | CK_tblPromotion_MaxTotalUses | ([MaxTotalUses] IS NULL OR [MaxTotalUses]>(0)) |
| dbo.tblAiConversation | CK_tblAiConversation_Title | (len(ltrim(rtrim([Title])))>(0) AND [UpdatedAtUtc]>=[CreatedAtUtc]) |
| dbo.tblTable_status | CK__tblTable___isAct__5629CD9C | ([isActive]=(1) OR [isActive]=(0)) |
| dbo.tblAiMessage | CK_tblAiMessage_Role | ([Role]=(2) OR [Role]=(1)) |
| dbo.tblAiMessage | CK_tblAiMessage_Content | (datalength([Content])>=(2) AND datalength([Content])<=(24000) AND ([InputTokens] IS NULL OR [InputTokens]>=(0)) AND ([OutputTokens] IS NULL OR [OutputTokens]>=(0))) |

### ERD metadata: 74 quan hệ khóa ngoại

Chiều: con → cha. Cardinality bên dưới tính từ **khóa SQL thực tế**, không suy đoán từ tên navigation. Con có FK nullable được phép không tham chiếu cha (0..1); FK NOT NULL bắt buộc một cha. Phía cha có thể có 0 con; “tối đa1” chỉ khi tập cột FK chứa toàn bộ một unique key không filtered ở bảng con. Unique filtered được ghi riêng ở index inventory, không tự diễn giải thành bắt buộc tồn tại con.

| FK | Con(cột) | Cha(cột) | Delete / Update | Cardinality thực tế |
| --- | --- | --- | --- | --- |
| FK_tblOrders_tblBooking | dbo.tblOrder(IdBooking) | dbo.tblBooking(IdBooking) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblOrders_tblTables | dbo.tblOrder(IdTable) | dbo.tblTables(IdTable) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblOrders_tblOrders_status | dbo.tblOrder(Status) | dbo.tblOrders_status(IdStatus) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblBookingEmailOutbox_Booking | dbo.tblBookingEmailOutbox(BookingId) | dbo.tblBooking(IdBooking) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblOrderPayment_tblOrder_IdOrder | dbo.tblOrderPayment(IdOrder) | dbo.tblOrder(IdOrder) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblOrderPayment_tblUser_ActorId | dbo.tblOrderPayment(ActorId) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblOrderPaymentAdjustment_tblOrderPayment_IdOrderPayment_IdOrder | dbo.tblOrderPaymentAdjustment(IdOrderPayment,IdOrder) | dbo.tblOrderPayment(Id,IdOrder) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblOrderPaymentAdjustment_tblUser_ActorId | dbo.tblOrderPaymentAdjustment(ActorId) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblVnpayPayment_tblOrderPayment_OrderPaymentId_IdOrder | dbo.tblVnpayPayment(OrderPaymentId,IdOrder) | dbo.tblOrderPayment(Id,IdOrder) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..1 con |
| FK_tblVnpayPayment_tblUser_CustomerUserId | dbo.tblVnpayPayment(CustomerUserId) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblOrders_detail_tblOrders | dbo.tblOrder_detail(IdOrder) | dbo.tblOrder(IdOrder) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblOrders_detail_tblMenuItem | dbo.tblOrder_detail(IdMenuItem) | dbo.tblMenuItem(IdMenuItem) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblOrder_detail_Combo | dbo.tblOrder_detail(IdCombo) | dbo.tblCombo(IdCombo) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblVnpayIpnEvent_tblVnpayPayment_VnpayPaymentId | dbo.tblVnpayIpnEvent(VnpayPaymentId) | dbo.tblVnpayPayment(Id) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblMomoPayment_tblOrder_IdOrder | dbo.tblMomoPayment(IdOrder) | dbo.tblOrder(IdOrder) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblVnpayRefund_tblVnpayPayment_VnpayPaymentId | dbo.tblVnpayRefund(VnpayPaymentId) | dbo.tblVnpayPayment(Id) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblVnpayRefund_tblOrderPayment_OrderPaymentId_IdOrder | dbo.tblVnpayRefund(OrderPaymentId,IdOrder) | dbo.tblOrderPayment(Id,IdOrder) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblVnpayRefund_tblUser_ActorId | dbo.tblVnpayRefund(ActorId) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblVnpayRefundAudit_tblVnpayRefund_RefundId | dbo.tblVnpayRefundAudit(RefundId) | dbo.tblVnpayRefund(Id) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblOrderPromotion_tblOrder_IdOrder | dbo.tblOrderPromotion(IdOrder) | dbo.tblOrder(IdOrder) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..1 con |
| FK_tblOrderPromotion_tblPromotion_IdPromotion | dbo.tblOrderPromotion(IdPromotion) | dbo.tblPromotion(IdPromotion) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblOrderPromotion_tblBranch_IdBranchSnapshot | dbo.tblOrderPromotion(IdBranchSnapshot) | dbo.tblBranch(IdBranch) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblComboItem_Combo | dbo.tblComboItem(IdCombo) | dbo.tblCombo(IdCombo) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblComboItem_Menu | dbo.tblComboItem(IdMenuItem) | dbo.tblMenuItem(IdMenuItem) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblPromotionBranch_tblPromotion_IdPromotion | dbo.tblPromotionBranch(IdPromotion) | dbo.tblPromotion(IdPromotion) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblPromotionBranch_tblBranch_IdBranch | dbo.tblPromotionBranch(IdBranch) | dbo.tblBranch(IdBranch) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblComboBranch_Combo | dbo.tblComboBranch(IdCombo) | dbo.tblCombo(IdCombo) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblComboBranch_Branch | dbo.tblComboBranch(IdBranch) | dbo.tblBranch(IdBranch) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblOrderComboComponent_Detail | dbo.tblOrderComboComponent(OrderDetailId) | dbo.tblOrder_detail(Id) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblOrderComboComponent_Menu | dbo.tblOrderComboComponent(IdMenuItem) | dbo.tblMenuItem(IdMenuItem) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblOrder_cancelled_tblOrders | dbo.tblOrder_cancelled(IdOrder) | dbo.tblOrder(IdOrder) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblOrder_cancelled_tblUser | dbo.tblOrder_cancelled(CancelledBy) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblRolePermission_tblRole | dbo.tblRolePermission(IdRole) | dbo.tblRole(IdRole) | CASCADE / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblUserBranch_tblUser | dbo.tblUserBranch(IdUser) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblUserBranch_tblBranch | dbo.tblUserBranch(IdBranch) | dbo.tblBranch(IdBranch) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK__tblMenuRe__IdMen__05D8E0BE | dbo.tblMenuReview(IdMenuItem) | dbo.tblMenuItem(IdMenuItem) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK__tblMenuIt__IdCat__02FC7413 | dbo.tblMenuItem(IdCategory) | dbo.tblMenuCategory(IdCategory) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblBranchDeliverySetting_tblBranch_IdBranch | dbo.tblBranchDeliverySetting(IdBranch) | dbo.tblBranch(IdBranch) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..1 con |
| FK_tblBooking_tblCustomer | dbo.tblBooking(IdCustomer) | dbo.tblCustomer(IdCustomer) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblBooking_tblTables_IdTable | dbo.tblBooking(IdTable) | dbo.tblTables(IdTable) | SET_NULL / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblBooking_tblTables | dbo.tblBooking(IdTable) | dbo.tblTables(IdTable) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblBooking_tblBooking_status | dbo.tblBooking(IdStatus) | dbo.tblBooking_status(IdStatus) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblBooking_tblUser_FinishedByUserId | dbo.tblBooking(FinishedByUserId) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblOrderDelivery_tblOrder_IdOrder | dbo.tblOrderDelivery(IdOrder) | dbo.tblOrder(IdOrder) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..1 con |
| FK_tblOrderDelivery_tblBranch_IdBranch | dbo.tblOrderDelivery(IdBranch) | dbo.tblBranch(IdBranch) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_BookingCancellation_tblBooking_BookingId | dbo.BookingCancellation(BookingId) | dbo.tblBooking(IdBooking) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..1 con |
| FK_BookingCancellation_tblUser_CancelledByUserId | dbo.BookingCancellation(CancelledByUserId) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblUser_tblRole | dbo.tblUser(IdRole) | dbo.tblRole(IdRole) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblArea_tblBranch_IdBranch | dbo.tblArea(IdBranch) | dbo.tblBranch(IdBranch) | CASCADE / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_Area_Branch | dbo.tblArea(IdBranch) | dbo.tblBranch(IdBranch) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblOrderDeliveryEvent_tblOrderDelivery_IdOrder | dbo.tblOrderDeliveryEvent(IdOrder) | dbo.tblOrderDelivery(IdOrder) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblOrderDeliveryEvent_tblUser_ActorUserId | dbo.tblOrderDeliveryEvent(ActorUserId) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblCustomer_tblUser | dbo.tblCustomer(IdUser) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_MemberCard_Customer | dbo.tblMembershipCard(IdCustomer) | dbo.tblCustomer(IdCustomer) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..1 con |
| FK_tblTables_tblArea_IdArea | dbo.tblTables(IdArea) | dbo.tblArea(IdArea) | SET_NULL / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblTables_tblArea | dbo.tblTables(IdArea) | dbo.tblArea(IdArea) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblTables_tblTable_type_IdType | dbo.tblTables(IdType) | dbo.tblTable_type(IdType) | SET_NULL / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblTables_tbTable_type | dbo.tblTables(IdType) | dbo.tblTable_type(IdType) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblTables_tblTable_status_IdStatus | dbo.tblTables(IdStatus) | dbo.tblTable_status(IdStatus) | SET_NULL / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblTables_tblTable_status | dbo.tblTables(IdStatus) | dbo.tblTable_status(IdStatus) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblPromotionUsage_tblOrder_IdOrder | dbo.tblPromotionUsage(IdOrder) | dbo.tblOrder(IdOrder) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblPromotionUsage_tblPromotion_IdPromotion | dbo.tblPromotionUsage(IdPromotion) | dbo.tblPromotion(IdPromotion) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblPromotionUsage_tblCustomer_IdCustomer | dbo.tblPromotionUsage(IdCustomer) | dbo.tblCustomer(IdCustomer) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblAiConversation_tblUser_IdUser | dbo.tblAiConversation(IdUser) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK__tblPointH__IdCar__79C80F94 | dbo.tblPointHistory(IdCard) | dbo.tblMembershipCard(IdCard) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblBookingConfirmation_Booking | dbo.tblBookingConfirmation(BookingId) | dbo.tblBooking(IdBooking) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..1 con |
| FK_tblBookingConfirmation_Table | dbo.tblBookingConfirmation(FirstTableId) | dbo.tblTables(IdTable) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblBookingConfirmation_User | dbo.tblBookingConfirmation(ConfirmedByUserId) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblAiMessage_tblAiConversation_ConversationId | dbo.tblAiMessage(ConversationId) | dbo.tblAiConversation(Id) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblBookingRefundRequest_Booking | dbo.tblBookingRefundRequest(BookingId) | dbo.tblBooking(IdBooking) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |
| FK_tblBookingRefundRequest_Payment | dbo.tblBookingRefundRequest(MomoPaymentId) | dbo.tblMomoPayment(Id) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..1 con |
| FK_tblBookingRefundRequest_Requester | dbo.tblBookingRefundRequest(RequestedByUserId) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblBookingRefundRequest_Processor | dbo.tblBookingRefundRequest(ProcessedByUserId) | dbo.tblUser(IdUser) | NO_ACTION / NO_ACTION | Mỗi con → 0..1 cha; mỗi cha → 0..n con |
| FK_tblAiAction_tblAiConversation_ConversationId | dbo.tblAiAction(ConversationId) | dbo.tblAiConversation(Id) | NO_ACTION / NO_ACTION | Mỗi con → 1 cha; mỗi cha → 0..n con |

### SQL objects

| Schema.object | Loại | Phân loại |
| --- | --- | --- |
| dbo.sp_upgraddiagrams | SQL_STORED_PROCEDURE | KEEP — database diagram tooling; chưa xóa phục vụ ERD |
| dbo.sp_helpdiagrams | SQL_STORED_PROCEDURE | KEEP — database diagram tooling; chưa xóa phục vụ ERD |
| dbo.sp_helpdiagramdefinition | SQL_STORED_PROCEDURE | KEEP — database diagram tooling; chưa xóa phục vụ ERD |
| dbo.sp_creatediagram | SQL_STORED_PROCEDURE | KEEP — database diagram tooling; chưa xóa phục vụ ERD |
| dbo.sp_renamediagram | SQL_STORED_PROCEDURE | KEEP — database diagram tooling; chưa xóa phục vụ ERD |
| dbo.sp_alterdiagram | SQL_STORED_PROCEDURE | KEEP — database diagram tooling; chưa xóa phục vụ ERD |
| dbo.sp_dropdiagram | SQL_STORED_PROCEDURE | KEEP — database diagram tooling; chưa xóa phục vụ ERD |
| dbo.fn_diagramobjects | SQL_SCALAR_FUNCTION | KEEP — database diagram tooling; chưa xóa phục vụ ERD |

## 12. Phụ lục C — enum/state có trong source

Đây là danh sách khai báo C#, không khẳng định mọi giá trị đều có bản ghi SQL. Enum không gán số bắt đầu từ0 và tăng tuần tự. Mã danh mục SQL có thể khác enum nghiệp vụ; ví dụ Booking.IdStatus2 không có nghĩa Table.IdStatus2 là “đang phục vụ”.

| Enum | Giá trị khai báo | Bằng chứng |
| --- | --- | --- |
| BookingBranchOperation | CheckIn, AssignTable, Cancel, SettleOrder, FinishBooking, CreateOrder, WalkIn, VoidOrder, ReconcilePayment | Services/BookingBranchAccess.cs:8 |
| BookingLifecycle | Unknown, Reserved, Serving, Cancelled, Finished | Services/BookingOrderGuards.cs:5 |
| OrderFinancialState | Unknown, Open, Paid, Voided | Services/BookingOrderGuards.cs:6 |
| OrderReadiness | Unknown, Open, Paid, Voided, Pending, PaymentReceived, NeedsReview | Services/BookingOrderGuards.cs:7 |
| EmailDeliveryState | Sent, Failed, NeedsReview | Services/IEmailSender.cs:12 |
| AuditTargetType | Booking = 1, Order, OrderDetail, Payment, Receipt, Card, BranchAssignment, GlobalPolicy | Services/CommandLedger/LedgerContracts.cs:30 |
| AuditField | Status = 1, TableId, BranchId, FinancialState, TotalAmount, Quantity, UnitPrice,     OriginalPrice, Amount, PaymentState, ReceiptReferenceId, Points, IsActive,     TargetUserId, PolicyRevision, EligibilityEpoch | Services/CommandLedger/LedgerContracts.cs:43 |
| LedgerActorKind | User = 1, Service | Services/CommandLedger/LedgerContracts.cs:86 |
| CommandStatus | NotStarted, Committed, Replayed, Forbidden, Conflict, RolledBack, CommitUnknown | Services/CommandLedger/LedgerContracts.cs:120 |
| RefundDemoState | PendingDemo=0, ProcessedDemo=1, NotEligible=2 | Models/BookingWorkflow.cs:10 |
| BookingEmailEvent | AssignedConfirmation=1, Cancellation=2 | Models/BookingWorkflow.cs:28 |
| OutboxState | Pending=0, Sending=1, Sent=2, Failed=3, NeedsReview=4, Suppressed=5 | Models/BookingWorkflow.cs:29 |
| OrderType | DineIn=1, Delivery=2 | Models/Delivery.cs:3 |
| DeliveryMode | Immediate=1, Scheduled=2 | Models/Delivery.cs:4 |
| DeliveryPaymentChoice | Cod=1, Vnpay=2 | Models/Delivery.cs:5 |
| DeliveryState | AwaitingAcceptance=1,Accepted=2,Preparing=3,OutForDelivery=4,Delivered=5,Cancelled=6,Failed=7 | Models/Delivery.cs:6 |
| LedgerMethod | Cash=0, BankTransfer=1, Vnpay=2 | Models/OrderPayment.cs:3 |
| LedgerProvider | None=0, Vnpay=1 | Models/OrderPayment.cs:4 |
| LedgerStatus | Pending=0, Confirmed=1, Failed=2, Cancelled=3, NeedsReview=4, ReceivedUnallocated=5 | Models/OrderPayment.cs:5 |
| MomoPaymentState | Pending = 0, Succeeded = 1, Failed = 2,     PaymentReceived = 3, NeedsReview = 4 | Models/tblMomoPayment.cs:28 |
| TenderMethod | Cash = 0, AtmTest = 1 | Models/tblPaymentTender.cs:3 |
| TenderState | Pending = 0, Succeeded = 1, Failed = 2, Cancelled = 3, NeedsReview = 4 | Models/tblPaymentTender.cs:4 |
| PromotionDiscountType | Percentage = 1,     FixedAmount = 2 | Models/tblPromotion.cs:3 |
| PromotionUsageState | Reserved = 0, Redeemed = 1, Released = 2 | Models/tblPromotionUsage.cs:3 |
| VnpayState | Created, Pending, Succeeded, Failed, Expired, NeedsReview | Models/VnpayPayment.cs:3 |
| VnpayRefundState | Pending=0, Unknown=1, Succeeded=2, Failed=3 | Models/VnpayRefund.cs:3 |

Danh mục Booking SQL: 1=Chưa nhận bàn; 2=Đã nhận bàn; 3=Đã huỷ; 4=Đã hoàn thành.

Danh mục bàn SQL: 1=Bàn trống; 2=Đã đặt trước; 3=Đang phục vụ.

## 13. Phụ lục D — bản đồ code mở khi viết báo cáo/giải trình

Danh sách lấy từ khai báo source, không phải kết quả khám phá endpoint runtime. Action overload GET/POST có thể cùng tên; kiểm tra attribute và permission tại file trước khi gọi. Không dùng việc thiếu link navbar để kết luận action chết.

### Controllers (36)

| File | Phương thức public và dòng |
| --- | --- |
| Controllers/AboutController.cs | Index:17 |
| Controllers/AccountController.cs | Login:35; Login:47; Register:118; Register:125; Profile:169; EnrollMembership:189; Profile:206; ChangePassword:283; Logout:341; AccessDenied:350 |
| Controllers/AiChatController.cs | Conversations:35; History:37; Catalog:39; Actions:41; ConfirmAction:43; CancelAction:45; New:54; Archive:56; Send:58 |
| Controllers/CartController.cs | Index:43; PreviewPromotion:157; AddCombo:184; AddToCart:197; RemoveFromCart:239; UpdateQuantity:253; PlaceOrder:285; BookingCheckout:290; ApplyDraftPromotion:381; SubmitBooking:409; BookingConfirmation:664; ApplyPromotion:696; Checkout:722; ConfirmPayment:777; ReconcilePayment:972; MomoReturn:1014; MomoNotify:1038; Success:1060 |
| Controllers/ComboController.cs | Index:8 |
| Controllers/ContactController.cs | Index:21; Index:28 |
| Controllers/DeliveryController.cs | Checkout:32; Checkout:49; Index:75; Details:81; Cancel:94 |
| Controllers/HomeController.cs | Index:22; SelectDisplayBranch:29; Weather:43; Privacy:62; Menu:66; StoreLocator:71; Error:93 |
| Controllers/LanguageController.cs | Set:8 |
| Controllers/MenuController.cs | Index:20; Details:73; CreateReview:154 |
| Controllers/ReservationsController.cs | Index:13; Details:38; Cancel:67 |
| Controllers/VnpayController.cs | Index:16; Start:25; Ipn:41; Return:53; RecoverSandboxReturn:98; ReturnQuery:117; Query:127 |
| Areas/Admin/Controllers/BookController.cs | Index:29; History:119; CreateWalkIn:148 |
| Areas/Admin/Controllers/BookingsController.cs | CancelInternalTestOrder3043:44; Index:68; Counter:250; CounterQuote:282; Create:310; AssignTable:436; CheckIn:523; CompleteOrder:624; SettleOrder:629; VoidOrder:634; FinishBooking:784; CreateAdditionalOrder:840; ApplyPromotion:879; AddMenuItem:905; UpdateOrderItem:998; Cancel:1108; History:1222; Details:1351; AvailableTables:1599; CurrentOrder:1657; Invoice:1788 |
| Areas/Admin/Controllers/BookingWorkflowController.cs | Index:18; RetryEmail:28; ProcessRefund:36 |
| Areas/Admin/Controllers/BranchController.cs | Index:32; Create:72; Create:82; Edit:110; Edit:135; ToggleStatus:174; Delete:194 |
| Areas/Admin/Controllers/ComboController.cs | Index:14; Create:23; Edit:24; Save:33; Delete:79 |
| Areas/Admin/Controllers/ContactController.cs | Index:27; ToggleRead:98; Delete:126 |
| Areas/Admin/Controllers/CustomerController.cs | Index:31; Create:105; Create:112; Edit:137; Edit:161; Details:192; ToggleStatus:268 |
| Areas/Admin/Controllers/DeliveryController.cs | Index:14; Details:38; Transition:40; Collect:48; Settings:55; Settings:64; Invoice:82 |
| Areas/Admin/Controllers/EmployeeController.cs | Index:49; Create:124; Create:146; Edit:199; Edit:226; Details:300; ToggleStatus:331 |
| Areas/Admin/Controllers/HomeController.cs | Index:27; Export:73 |
| Areas/Admin/Controllers/MenuCategoryController.cs | Index:25; Create:74; Update:100; Delete:135 |
| Areas/Admin/Controllers/MenuController.cs | Index:24; Create:36; Create:45; Edit:57; Edit:69; Delete:83; IsActive:97 |
| Areas/Admin/Controllers/MenuItemController.cs | Index:29; Create:109; Create:118; Edit:154; Edit:166; Delete:233; IsActive:247 |
| Areas/Admin/Controllers/MenuReviewController.cs | Index:27; ToggleStatus:105; Delete:131 |
| Areas/Admin/Controllers/MomoPaymentsController.cs | Index:18; Reconcile:41 |
| Areas/Admin/Controllers/PaymentDeskController.cs | Index:15; Collect:37; Resolve:39; Adjust:41 |
| Areas/Admin/Controllers/PaymentLedgerController.cs | Index:19; Confirm:85; Adjust:88; Vnpay:92; VnpayQr:101; VnpayQuery:115 |
| Areas/Admin/Controllers/PromotionController.cs | Index:28; Details:43; Create:60; Edit:61; Create:74; Edit:76; ToggleStatus:89; Delete:91 |
| Areas/Admin/Controllers/RestaurantInfoController.cs | Index:29; Save:65 |
| Areas/Admin/Controllers/RoleController.cs | Index:30; Edit:59; Edit:88 |
| Areas/Admin/Controllers/SliderController.cs | Index:25; Create:43; Create:51; Edit:97; Edit:109; Delete:167; IsActive:183 |
| Areas/Admin/Controllers/TablesController.cs | Index:33; UpdateStatus:72; Create:121; Edit:182; CreateArea:253 |
| Areas/Admin/Controllers/UserBranchController.cs | Index:15; Edit:32; Edit:37 |
| Areas/Admin/Controllers/VnpayTransactionsController.cs | Index:27; Details:47; Query:75; Refund:83 |

### Services (84 file)
Ghi các entry point đầu tiên để mở đúng class; không là toàn bộ call graph. Interface/record/DTO có thể không có method public theo mẫu quét.

| File | Class/entry point |
| --- | --- |
| Services/BookingAccess.cs | GrantCreated:10; Own:15; CanReadAsync:22 |
| Services/BookingBranchAccess.cs | ReadableBookingHistory:12; ScopedBranches:19; ReadableBranches:28; GetAuthorizedUserIdAsync:40 |
| Services/BookingCancellationPolicy.cs | CanRequest:9; HasUnservedAuditShape:24 |
| Services/BookingCheckoutLifecycle.cs | ValidateAsync:9; CompleteAsync:36; SelectRestaurantMethodAsync:42 |
| Services/BookingCheckoutWriter.cs | RequireAvailabilityAsync:11 |
| Services/BookingEmailDispatcher.cs | PeekAsync:13; DispatchOneAsync:30; RetryAsync:80 |
| Services/BookingFinancialEvidence.cs | Interface / record / helper — xem định nghĩa file. |
| Services/BookingLedgerCancellation.cs | TerminalUnpaid:8; AllowedAsync:27 |
| Services/BookingNotificationService.cs | SendTableAssignmentEmailAsync:8; SendBookingCancelledEmailAsync:14 |
| Services/BookingOperations.cs | Prioritize:8; Filter:21 |
| Services/BookingOrderCreation.cs | StageForNewBooking:10; StageFirstAsync:25; StageAdditionalAsync:38; CanCreateAdditionalAsync:58 |
| Services/BookingOrderGuards.cs | GetBookingLifecycle:22; CanEditBooking:31; GetOrderReadiness:33; CanEditOrder:53; CanStartPayment:57; HasOutstandingObligations:60 |
| Services/BookingOrderIdentity.cs | ResolveAsync:10; ResolveAsync:13 |
| Services/BookingReadModels.cs | OrdersAsync:12; State:43 |
| Services/BookingSelfCancelDecision.cs | Interface / record / helper — xem định nghĩa file. |
| Services/BookingSelfCancellationService.cs | DenialAsync:13; EvaluateAsync:14; CancelAsync:84 |
| Services/BookingVnpayNotice.cs | Key:7; Set:8; Take:9; ClearLegacy:14 |
| Services/BookingWorkflowJournal.cs | ConfirmAsync:10; EnqueueAsync:23; EnsureRefundAsync:61; ReceiptMatches:74; LateReceiptAsync:81 |
| Services/BranchCoordinates.cs | Valid:7; Resolve:9 |
| Services/ComboCatalog.cs | ScopeLabel:10; Supports:11; ScopeWarning:12; RequireScope:18; SelectedType:22; SelectCartTypeAsync:23 |
| Services/CustomerPresentationService.cs | ChromeAsync:12; HomeAsync:21 |
| Services/DeliveryOrderService.cs | HeldPointsAsync:77; QuoteAsync:80; QuotePreparationAsync:92; CreateAsync:128; ReadAsync:156; TransitionAsync:170 |
| Services/HomeBranchSelection.cs | Preferred:11; SelectAsync:19 |
| Services/HomeWeatherClient.cs | ReadAsync:34 |
| Services/IBookingNotificationService.cs | Interface / record / helper — xem định nghĩa file. |
| Services/IEmailSender.cs | Interface / record / helper — xem định nghĩa file. |
| Services/IMembershipService.cs | Interface / record / helper — xem định nghĩa file. |
| Services/IMomoPaymentService.cs | Interface / record / helper — xem định nghĩa file. |
| Services/InternalTestOrder3043Cancellation.cs | HasAdditionalSandboxAuditShape:18; HasAdditionalMomoAuditShape:58; HasAuditShape:87; CancelAsync:97 |
| Services/IStatisticsPaymentSchema.cs | Interface / record / helper — xem định nghĩa file. |
| Services/MembershipService.cs | CalculateEarnablePoints:25; ConvertPointsToAmount:27; ConvertAmountToPoints:29; GetCardByCustomerIdAsync:31; EnrollCustomerAsync:50; AwardPointsAsync:149 |
| Services/MomoPaymentService.cs | ConfigurationError:25; ValidateCallback:38; CreatePaymentAsync:75; QueryPaymentAsync:169 |
| Services/MomoSettlementService.cs | MomoSettlementService:9; PaymentStoreAvailableAsync:14; IsClosed:30; HasOutstandingAsync:34; Matches:39; FindVerifiedAsync:44 |
| Services/OrderAccess.cs | GrantCreatedOrder:12; RevokeAccountOrdersAsync:20; CanAccessAsync:35 |
| Services/OrderBusinessContext.cs | Resolve:11; Branch:25; RequireAccessAsync:26 |
| Services/OrderItemEditGuard.cs | OpenAsync:17; BlockReasonAsync:91; CommitAsync:114; DisposeAsync:115 |
| Services/OrderMoneyDisplay.cs | BuildAsync:11 |
| Services/OrderPaymentService.cs | ConfirmAsync:35; AdjustAsync:86; ReadAsync:115 |
| Services/OrderPromotionService.cs | ApplyAsync:12; StageSnapshotAsync:29; RemoveAsync:56; RequireEditable:92; AssertEligibleProgram:99; PickerAsync:118 |
| Services/OrderVoidPolicy.cs | HasDraftShape:7; CanVoid:14; HasCompleteAudit:20 |
| Services/PaymentAdjustmentPolicy.cs | Evaluate:11 |
| Services/PaymentDemoGate.cs | Allows:8; Outcome:17 |
| Services/PaymentForeignKeyMetadata.cs | Interface / record / helper — xem định nghĩa file. |
| Services/PaymentLedgerStore.cs | AvailableAsync:13; Available:14; IsLedgerAsync:90; RequireLegacyAsync:91; HasObligationAsync:93 |
| Services/PaymentLedgerSummary.cs | Calculate:11 |
| Services/PaymentSchemaVerificationCache.cs | VerifyAsync:20 |
| Services/PaymentTransaction.cs | BeginAsync:11; LockBookingAsync:14; LockBookingOrdersAsync:21; LockTableAsync:28; LockOrderForBookingAsync:35; LockOrderAsync:42 |
| Services/PromotionCatalogService.cs | ToUtc:11; ToLocal:12; Status:13; SaveAsync:15; SetActiveAsync:67; DeleteUnusedAsync:75 |
| Services/PromotionCustomerIdentity.cs | RequireAsync:11; RequireOrderAsync:24 |
| Services/PromotionSchema.cs | ReadAsync:18; RequireAsync:19 |
| Services/PromotionUsageService.cs | CheckAvailableAsync:12; AssertLimitCanChangeAsync:23; AssertTotalCanChangeAsync:34; ReserveAsync:62; RedeemAsync:106; ReleaseAsync:121 |
| Services/RestaurantStatisticsService.cs | Orders:34; Paid:39; InPeriod:165; TotalsAsync:172; Items:197; OrderRows:214 |
| Services/SmtpEmailSender.cs | SmtpEmailSender:7; SendEmailAsync:9; SendOutboxAsync:14 |
| Services/StatisticsDateRange.cs | VietnamToday:14; Resolve:16; ToUtc:46 |
| Services/TableAvailability.cs | Fits:10; ReadAsync:34; AvailableAsync:38; EffectiveStatus:47; ReservationExpired:55; CanCheckIn:60 |
| Services/TenderPaymentService.cs | CollectAsync:29; ResolveAsync:82; AdjustAsync:114 |
| Services/TenderReadModels.cs | SummaryAsync:10 |
| Services/TenderStore.cs | AvailableAsync:11; Occupies:78; Matches:79; HasObligationAsync:81 |
| Services/UserBranchService.cs | Version:13; SaveAsync:16 |
| Services/VnpayPaymentService.cs | ReadAsync:117; StartAsync:124; StartCounterAsync:126; IpnAsync:180; AcceptSandboxReturnAsync:186; RecoverSandboxReturnAsync:196 |
| Services/VnpayProtocol.cs | Configuration:27; OutboundConfiguration:36; Canonical:49; Signature:52; BuildUrl:53; Verify:69 |
| Services/VnpayQueryDrClient.cs | QueryAsync:27; TryBegin:79 |
| Services/VnpayRefundClient.cs | ValidateConfiguration:22; SendAsync:28 |
| Services/VnpayRefundService.cs | RefundAsync:32; AssertEligible:82 |
| Services/VnpayRefundStore.cs | AvailableAsync:12; RequireAsync:84; Calculate:89 |
| Services/VnpayStore.cs | AvailableAsync:12; RequireAsync:84; EvidenceAsync:86; Matches:92 |
| Services/Ai/AiActions.cs | ListAsync:107; ProposeAsync:124; ConfirmAsync:241 |
| Services/Ai/AiCartSessionMiddleware.cs | InvokeAsync:12 |
| Services/Ai/AiChatService.cs | FiltersAsync:14; ListAsync:27; CreateAsync:31; HistoryAsync:36; ArchiveAsync:47; SendAsync:53 |
| Services/Ai/AiComboLookup.cs | Score:23; SearchAsync:38; Payload:65; Describe:66 |
| Services/Ai/AiConversationState.cs | Encode:11; Decode:12; Merge:21; ToolRequest:42 |
| Services/Ai/AiHistorySchema.cs | VerifyAsync:6 |
| Services/Ai/AiPrivacy.cs | Normalize:11; ForModel:15; Avoided:30; ReadPreferences:40; HistoryForModel:52; SafeOutput:57 |
| Services/Ai/AiRequestGate.cs | Admit:12; AdmitManagement:13; Enter:20; Exit:21 |
| Services/Ai/GeminiClient.cs | ReplyAsync:25 |
| Services/Ai/RestaurantAiTools.cs | GroundReply:20; ExecuteAsync:38 |
| Services/CommandLedger/CanonicalPayload.cs | Digest:14 |
| Services/CommandLedger/CommandLedgerDbContext.cs | CommandLedgerDbContext:7 |
| Services/CommandLedger/CommandLedgerEntry.cs | Create:28; Matches:60; GetResult:66 |
| Services/CommandLedger/CommandLedgerExecutor.cs | ExecuteAsync:6; ResolveAsync:15 |
| Services/CommandLedger/LedgerContracts.cs | Require:21; Validate:37 |
| Services/CommandLedger/SqlCommandLedgerStore.cs | BeginAsync:12; FindAsync:54; SaveAsync:60; RollbackAsync:66; CommitAsync:69; DisposeAsync:72 |
| Services/Models/MomoPaymentModels.cs | Interface / record / helper — xem định nghĩa file. |
| Services/Models/MomoResultCodes.cs | IsSuccess:7; IsFinalFailure:8 |

### DbSet trong KDContext (51)
Không gồm DbContext prototype CommandLedger riêng. Mapping tên bảng thực tế xem ToTable và FK ở phụ lụcSQL; không đổi tên SQL theo tên DbSet.

| DbSet | Entity | File:dòng |
| --- | --- | --- |
| AiConversations | tblAiConversation | Models/KDContext.Ai.cs:5 |
| AiMessages | tblAiMessage | Models/KDContext.Ai.cs:6 |
| AiActions | tblAiAction | Models/KDContext.Ai.cs:7 |
| BookingConfirmations | tblBookingConfirmation | Models/KDContext.BookingWorkflow.cs:23 |
| BookingRefundRequests | tblBookingRefundRequest | Models/KDContext.BookingWorkflow.cs:24 |
| BookingEmailOutbox | tblBookingEmailOutbox | Models/KDContext.BookingWorkflow.cs:25 |
| Combos | tblCombo | Models/KDContext.Combos.cs:5 |
| ComboItems | tblComboItem | Models/KDContext.Combos.cs:6 |
| ComboBranches | tblComboBranch | Models/KDContext.Combos.cs:7 |
| OrderComboComponents | tblOrderComboComponent | Models/KDContext.Combos.cs:8 |
| tblMenu | tblMenu | Models/KDContext.cs:13 |
| tblSlider | tblSlider | Models/KDContext.cs:15 |
| tblMenuItem | tblMenuItem | Models/KDContext.cs:17 |
| tblMenuCategory | tblMenuCategory | Models/KDContext.cs:19 |
| tblMenuReview | tblMenuReview | Models/KDContext.cs:21 |
| tblCustomer | tblCustomer | Models/KDContext.cs:23 |
| tblBooking | tblBooking | Models/KDContext.cs:24 |
| tblOrder | tblOrder | Models/KDContext.cs:25 |
| tblOrder_detail | tblOrder_detail | Models/KDContext.cs:26 |
| tblBranch | tblBranch | Models/KDContext.cs:27 |
| tblRole | tblRole | Models/KDContext.cs:28 |
| tblUser | tblUser | Models/KDContext.cs:29 |
| tblRolePermission | tblRolePermission | Models/KDContext.cs:30 |
| tblTables | tblTable | Models/KDContext.cs:31 |
| tblTable_status | tblTable_status | Models/KDContext.cs:32 |
| tblTable_type | tblTable_type | Models/KDContext.cs:33 |
| tblArea | tblArea | Models/KDContext.cs:34 |
| tblBooking_status | tblBooking_status | Models/KDContext.cs:35 |
| tblOrder_cancelled | tblOrder_cancelled | Models/KDContext.cs:36 |
| BookingCancellations | BookingCancellation | Models/KDContext.cs:37 |
| tblRestaurantInfo | tblRestaurantInfo | Models/KDContext.cs:38 |
| tblContact | tblContact | Models/KDContext.cs:39 |
| tblMembershipCard | tblMembershipCard | Models/KDContext.cs:40 |
| tblPointHistory | tblPointHistory | Models/KDContext.cs:41 |
| tblMomoPayment | tblMomoPayment | Models/KDContext.cs:42 |
| tblPromotion | tblPromotion | Models/KDContext.cs:43 |
| tblPromotionBranch | tblPromotionBranch | Models/KDContext.cs:44 |
| tblOrderPromotion | tblOrderPromotion | Models/KDContext.cs:45 |
| tblPromotionUsage | tblPromotionUsage | Models/KDContext.cs:46 |
| BranchDeliverySettings | tblBranchDeliverySetting | Models/KDContext.Delivery.cs:8 |
| OrderDeliveries | tblOrderDelivery | Models/KDContext.Delivery.cs:9 |
| OrderDeliveryEvents | tblOrderDeliveryEvent | Models/KDContext.Delivery.cs:10 |
| OrderPayments | OrderPayment | Models/KDContext.PaymentLedger.cs:8 |
| OrderPaymentAdjustments | OrderPaymentAdjustment | Models/KDContext.PaymentLedger.cs:9 |
| PaymentTenders | tblPaymentTender | Models/KDContext.Tenders.cs:7 |
| PaymentMethodAdjustments | tblPaymentMethodAdjustment | Models/KDContext.Tenders.cs:8 |
| tblUserBranch | tblUserBranch | Models/KDContext.UserBranches.cs:7 |
| VnpayPayments | VnpayPayment | Models/KDContext.Vnpay.cs:8 |
| VnpayIpnEvents | VnpayIpnEvent | Models/KDContext.Vnpay.cs:9 |
| VnpayRefunds | VnpayRefund | Models/KDContext.VnpayRefund.cs:8 |
| VnpayRefundAudits | VnpayRefundAudit | Models/KDContext.VnpayRefund.cs:9 |

### Migration source và lịch sử thực tế

- `Migrations/20250530144258_FixMenuItemModel.cs`
- `Migrations/20251228122211_AddUserRoleTables.cs`
- `Migrations/20251228173515_AddTableManagementEntities.cs`
- `Migrations/20260105124419_AddRolePermissions.cs`
- `Migrations/20260105135803_AddRestaurantInfoEntity.cs`
- `Migrations/20260112165330_AddCustomerEmail.cs`
- `Migrations/20260112221439_AddMembershipLoyaltySupport.cs`
- `Migrations/20261114163919_AddMomoPaymentRequests.cs`
- `Migrations/20261117113258_AddOrderOriginalPriceSnapshot.cs`
- `Migrations/20261119220000_AddBookingCancellation.cs`
- `Migrations/20261119230000_AddBookingServiceFinish.cs`
- `Migrations/20261120090000_AddBookingServiceStart.cs`
- `Migrations/20261120100000_AddOrderVoidAudit.cs`
- `Migrations/20261123035539_AddPromotionManagement.cs`
- `Migrations/20261127170542_AddPromotionPerCustomerUsage.cs`
- `Migrations/20261129063301_AddDemoTendersAndMethodAudit.cs`
- `Migrations/20261129074656_AddPromotionTotalLimitAndTenderAuditIntegrity.cs`
- `Migrations/KDContextModelSnapshot.cs`

SQL `__EFMigrationsHistory`: chỉ `20261117113258_AddOrderOriginalPriceSnapshot` / `9.0.5`. Không chỉnh bảng history để làm đẹp trạng thái.

## 14. Checklist bàn giao GĐ1

- Đã đọc source nghiệp vụ, DI/routing/Razor/JS/raw SQL/reflection liên quan; có inventory và mức bằng chứng, không kết luận “dead” chỉ bằng grep.
- Đã SELECT SQL thật, thống kê và xuất đủ488 cột,53 PK,74 FK,69 CHECK,117 index,8 SQL module cùng row/storage; không thực thiDDL/DML.
- Quét724 file first-party theo pattern key/token/privatekey/credential JSON; có literal cấu hình local ở2 file. Đây là heuristic, **không phải chứng nhận không có secret trong toàn bộ Git history/binary/upload/backup**. Không ghi giá trị key/password/paymentURL vào tài liệu; history cần kiểm tra riêng trước public/deploy.
- Phân biệt mã trạng thái, tiền Pending/confirmed/refunded, audit demo, chi phí thiếu và doanh thu; không tự sửa dữ liệu để đạt “sạch”.
- Không build/test/HTTP browser/provider/SMTP trong GĐ1; không tạo giao dịch, email, backup mới hoặc screenshot. Tình trạng hoạt động website không được kiểm chứng lại bằng mutation.
- Chỉ tài liệu này được tạo. **Dừng tại GĐ1; mọi cleanup, gỡ MoMo, nângruntime, thayconfig/DDL hoặc deploy cần duyệt GĐ2.**


## 15. GĐ2.3 — DATABASE FINALIZATION (10/12/2026)

### 15.1. Phạm vi, baseline và kết quả xác minh

Baseline người dùng duyệt: `e1a5266f3bd3dada6594c14b10533fb610cf77c1` qua ref `refs/checkpoints/gd22-cleanup-after-20261210`. HEAD repo gốc vẫn `e8e1e813507493201110f2fa3759c3fb0c8f67d0`; checkpoint phạm vi không phải một checkout đầy đủ để đem deploy nguyên trạng. Working tree là source thực tế cần chốt manifest trước đóng gói; không reset hoặc commit trong GĐ2.3.

- Đích SQL được xác minh trong kết nối: **KHACDUC204\SQLEXPRESS / KD_Restaurant**, engine **16.0.1000.6**, compatibility160, SIMPLE.
- Inventory hiện tại: **53 bảng, 488 cột, 53 PK, 74 FK, 69 CHECK, 41 DEFAULT, 6 UNIQUE constraints, 117 indexes**. Data Dictionary và ERD metadata ở mục10–11 đã thay bằng kết quả hiện tại.
- **74 FK không có orphan** theo anti-join các cột khóa, không có FK/CHECK disabled hoặc untrusted. Riêng `Booking.IdBranch` chưa có FK SQL tương ứng: kiểm logical orphan bổ sung cũng bằng0.
- `dbo.tblBooking.Note` và `dbo.tblOrder.Notes`: **nvarchar(255) NULL**, max_length510bytes, collation SQL_Latin1_General_CP1_CI_AS. EF mapping `Models/KDContext.cs` đã HasMaxLength(255).IsUnicode(true); entity/validation giữ255. Không đổi/bù nội dung đã mất dấu.
- Lịch sử EF vẫn chỉ `20261117113258_AddOrderOriginalPriceSnapshot / 9.0.5`. Không chạy migration, không sửa history.
- Đã đọc metadata, quyền object/synonym/plan cache trong phạm vi được cấp; không chạy build, EF initialization hay mutation để kiểm chứng. Các SQL query chỉ SELECT và biến/batch tổng hợp metadata, không tạo bảng tạm hoặc bảng fixture.
- Một phép SELECT tổng hợp cost cần chỉnh cú pháp aggregate/subquery trước khi đọc thành công; không có DDL/DML phát sinh.
- Không xuất tên/mật khẩu tài khoản, liên hệ khách, token hoặc raw payment reference vào phần bổ sung.

### 15.2. Danh sách DROP / CLEAN_DATA cụ thể để DUYỆT, chưa thực thi

| Phân loại | Đối tượng cụ thể | Bằng chứng / dependency | Ảnh hưởng và rollback |
| --- | --- | --- | --- |
| REMOVE_CANDIDATE có điều kiện | `dbo.tblFeedback` (không đề xuất DROP cột riêng) | 0dòng; không tìm thấy tên bảng trong C#/EF/Razor/JS/SQL/PowerShell/scaffolding first-party; không DbSet; không FK vào/ra trong catalog; không dependency SQL tĩnh, synonym hoặc explicit object permission; không có plan cache mention trong mẫu đọc | Chỉ được DROP sau chủ dự án xác nhận không Excel/SSMS/report/job/app ngoài dùng. Export nguyên CREATE TABLE/PK/default/identity và backup verified; sau này rollback bằng tạo lại chính xác từ schema baseline hoặc restore vào DB khác. Bảng rỗng **không** là lý do độc lập để xóa. Hiện vẫn REVIEW, chưa đủ duyệt thực thi. |
| REVIEW — chỉ chọn sau quyết định delete policy | 5 nhóm FK song song ở bảng dưới | Có ràng buộc cùng FK columns nhưng khác delete action, đều trusted/enabled; các cột có nullable phù hợp SET NULL | Không coi hai FK tương đương. Mỗi thay đổi phải DDL riêng, thử DELETE parent ở fixture và rollback, kiểm EF client cascade/null + SQL engine. Rollback dùng nguyên tên/cột/ON DELETE/UPDATE, WITH CHECK CHECK; không NOCHECK. |
| KEEP — không tạo/xóa | `tblPaymentTender`, `tblPaymentMethodAdjustment` | Có mapping trong KDContext.Tenders.cs nhưng không có hai bảng SQL. TenderStore kiểm Available; PaymentDesk route/DI vẫn tồn tại | Không tạo bảng chỉ để model khớp. Cần quyết định giữ compatibility hay tách test-only trước khi baseline EF trở thành baseline SQL. Không đụng `tblOrderPaymentAdjustment` hiện hành. |
| KEEP — không CLEAN_DATA | Order3043/Booking3053/MoMo1; Order4043/Booking4053/MoMo2 | Có cơ chế exception source và xác nhận demo trước đó; 2payment vẫn Pending, chưa verified Failed | Giữ intent, Order/Booking Void audit và callback late. Không delete/markFailed để làm sạch deployment. |
| KEEP — không CLEAN_DATA | Order4055/Booking4067; Order4057/Booking4069 | Void demo có marker; VNPAY Sandbox vẫn Pending600.000đ/444.000đ | Không bỏ transaction history. Clone sạch dựng dữ liệu mới thay vì xóa giao dịch gốc. |
| KEEP — không CLEAN_DATA | DeliveryOrder4072 | Delivery.State6=Cancelled, không Booking; VNPAY Sandbox Pending331.000đ; header VoidNULL | Hủy nghiệp vụ độc lập không là kết luận provider. Giữ reservation/audit và late callback handling; không reopen hoặc giả Refund. |
| REVIEW — không có ID allowlist đủ để CLEAN | Các Order Void khác, AI history, Contacts, Customers, review/điểm, Outbox | Không suy ra là demo từ Void, ngày tạo, tên, bảng rỗng hoặc chưa thu tiền | Chưa có danh sách row được phép xóa trên DB gốc. Đề xuất cho deployment là **không copy PII**, không phải DELETE database đang vận hành. |
| KEEP | 70OrderDetail thiếu cost; toàn bộ MoMo/VNPAY/Ledger/Refund/Promotion/Loyalty/Booking audit | Bằng chứng tài chính/lịch sử; thiếu dữ liệu không đồng nghĩa rác | Không backfill bằng cost hiện tại. Muốn điều chỉnh phải nghiệp vụ riêng, có chứng cứ và audit. |

**Consumer ngoài ứng dụng:** không có linked server khai báo trên instance tại mẫu kiểm tra; explicit permission trên Feedback=0, synonym=0, cached plan mention=0. Các kết quả này **không loại trừ** SQL động, app dùng quyền db_owner/role, Excel/ODBC, cross-database synonym/job hoặc truy cập xảy ra ngoài vòng đời plan cache. Không có inventory tất cả hệ thống ngoài/monitoring dài hạn. Cần chủ dự án xác nhận trước DROP; audit không thể chứng minh phủ định tuyệt đối bằng grep/plan cache.

### 15.3. Năm nhóm FK: thực tế, target và quyết định cần duyệt

| Quan hệ | Hai constraint hiện tại | Target theo EF hiện tại | Đề xuất và ảnh hưởng |
| --- | --- | --- | --- |
| Area.IdBranch → Branch.IdBranch | `FK_Area_Branch` NO_ACTION; `FK_tblArea_tblBranch_IdBranch` CASCADE | CASCADE (`Models/KDContext.cs`, cấu hình tblArea) | Nếu duyệt khớp EF: DROP ứng viên `FK_Area_Branch`, giữ CASCADE. Nhưng DELETE Branch có thể xóa Area; không phù hợp mặc định giữ lịch sử. |
| Booking.IdTable → Tables.IdTable | `FK_tblBooking_tblTables` NO_ACTION; `FK_tblBooking_tblTables_IdTable` SET_NULL | SET_NULL (tblBooking mapping) | Khớp EF: DROP ứng viên FK không hậu tố, giữ SET_NULL; DELETE Table có thể mất liên kết bàn trong Booking lịch sử. |
| Tables.IdArea → Area.IdArea | `FK_tblTables_tblArea` NO_ACTION; `FK_tblTables_tblArea_IdArea` SET_NULL | SET_NULL | Khớp EF: DROP ứng viên FK không hậu tố; có thể phát sinh bàn không Area, không xác định branch. |
| Tables.IdStatus → Table_status.IdStatus | `FK_tblTables_tblTable_status` NO_ACTION; `FK_tblTables_tblTable_status_IdStatus` SET_NULL | SET_NULL | Khớp EF: DROP ứng viên FK không hậu tố; có thể tạo trạng thái bàn không xác minh. |
| Tables.IdType → Table_type.IdType | `FK_tblTables_tbTable_type` NO_ACTION; `FK_tblTables_tblTable_type_IdType` SET_NULL | SET_NULL | Khớp EF: DROP ứng viên `FK_tblTables_tbTable_type`; có thể mất loại/sức chứa cần cho availability. |

Tất cả ON UPDATE là NO_ACTION. Khi CASCADE/SET_NULL và NO_ACTION cùng tồn tại, không mặc định NO_ACTION luôn “thắng”: SQL Server xử lý các referential actions và kiểm ràng buộc trong statement; parent DELETE có thể bị chặn bởi chuỗi FK khác, hoặc thay đổi/xóa child theo action. **Chưa thực thi DELETE thử trên DB thật hoặc fixture trong GĐ2.3**, nên không chứng nhận tác động dây chuyền đã được kiểm chứng.

Hai lựa chọn cần chốt:
1. **Khớp EF hiện tại:** các DROP ứng viên được chỉ rõ ở bảng trên, giữ CASCADE/SET_NULL. Phải chấp nhận ảnh hưởng xóa parent và kiểm branch/history trước.
2. **Ưu tiên bảo toàn lịch sử (khuyến nghị để thiết kế tiếp):** giữ NO_ACTION, dự kiến bỏ các FK CASCADE/SET_NULL song song, đồng thời sửa EF delete behavior và đường xóa parent trong một giai đoạn riêng. Không thực hiện vì GĐ2.3 cấm sửa source/constraint.

**Quyết định hiện tại: giữ cả5nhóm, không có constraint đủ điều kiện DROP ngay.** Đừng chỉ gỡ một constraint để giảm số lượng mà vô tình đổi policy.

### 15.4. Đối chiếu EF ↔ schema và mức xác minh

| Nội dung | Kết quả / bằng chứng |
| --- | --- |
| Ghi chú Unicode | MATCH về type/length/nullable ở hai cột sau Hotfix; entity annotation255 và Fluent Unicode. |
| Cost snapshot | SQL `tblOrder_detail.UnitCostSnapshot decimal(10,0) NULL`, `CostSnapshotAtUtc datetime2(7) NULL`; componentcost decimal(10,0) NULL. Khớp cấu hình precision source. |
| Checkout lifecycle | CheckoutCompleted bit NOT NULL DEFAULT1, CheckoutRequestKey uniqueidentifier NULL + unique filtered index; khớp mapping hiện tại. |
| Delivery/Combo/AI/Ledger/VNPAY/Refund | Các bảng/cột/index/FK/CHECK tương ứng có trong metadata ở mục10–11. Đối chiếu tĩnh các mapper KDContext partial và Store inspectors; chưa thực thi full runtime-model comparer trong GĐ2.3. Không kết luận MATCH tuyệt đối mọi annotation. |
| Tender legacy | MODEL-ONLY: hai DbSet/ToTable có trong EF, bảng SQL không tồn tại; ảnh hưởng GenerateCreateScript từ model sẽ tạo thêm hai bảng không thuộc baseline thực tế. |
| Feedback / tooling | SQL-ONLY: Feedback, sysdiagrams/tooling và danh mục legacy không đồng nghĩa có endpoint nghiệp vụ tương ứng. Orders_status còn FK, giữ. |
| Booking.Branch | EF HasForeignKey(IdBranch).OnDelete(Cascade), nhưng **SQL chưa có FK Booking.IdBranch → Branch.IdBranch** trong74FK; SELECT logical orphan=0. Cần quyết định riêng trước baseline chuẩn; không thêm FK trong lượt này. |
| Delete behavior khác ngoài5nhóm | Booking.Customer EF Cascade nhưng SQL NO_ACTION; Booking.Status EF SetNull nhưng SQL NO_ACTION; Customer.User EF SetNull nhưng SQL NO_ACTION; Membership.Customer EF Cascade nhưng SQL NO_ACTION (`Models/KDContext.cs`). Cần baseline policy rõ, không “sửa sạch” bằng autogenerate migration. |
| Customer.User cardinality | EF WithOne; SELECT nonnull IdUser duplicate groups=0, nhưng cardinality SQL phải theo unique key thực tế ở mục11; không suy ra1–1 chỉ từ EF navigation. |
| Migration history | 1row và nhiều DDL additive; không thể dùng migration chain hiện tại làm bằng chứng tạo mới được database tương đương. |

Đối chiếu này chỉ nêu kết luận có evidence; việc chạy EF model diff/baseline restore trên fixture dành giai đoạn được duyệt sau. Không load application startup/worker hay cấu hình provider để khảo sát DB.

### 15.5. Snapshot giá vốn và thống kê NULL

- SELECT thực tế: **128 dòng OrderDetail; 70 NULL UnitCostSnapshot; 0 dòng có cost nhưng thiếu timestamp**. 10dòng Combo; 30component, không component thiếu cost ở dữ liệu hiện đọc; tổng cost của10Combo không có mismatch với snapshot component theo phép kiểm tổng.
- Các dòng mới nhất Id4120/Order4082,4121/4083,4122/4084 đều snapshot50.000đ + thời điểmUTC; ví dụ Combo line4118/Order4080 có125.000đ. Đây là bằng chứng persisted hiện có, **không** là test tạo đơn mới trong lượt này.
- `Models/KDContext.CostSnapshots.cs:9–62`: SaveChanges gọi capture cho Added lines; món lẻ đọc PriceCostnullable, không nhận cost client; Combo đọc thành phần, xác minh availability/scope/giá trong transaction và lưu tên, số lượng, cost từng thành phần. Thiếu bất cứ componentcost thì tổngcost/timestamp=NULL. Modified snapshot bị chặn, không backfill dòng cũ.
- `RestaurantStatisticsService.cs:83–85,127–129,178–181,209–211` cộng KnownCost của phần có dữ liệu và đếm CostedLines/DetailLines. `ViewModels/RestaurantStatisticsViewModel.cs:52–57,85–88` trả **Cogs/GrossProfit=NULL** khi chưa đủ coverage; `Areas/Admin/Views/Home/Index.cshtml:54–58` có cảnh báo chất lượng.
- `SUM(... ) ?? 0` ở KnownCost là tổng phần biết, **không** khẳng định mọi cost thiếu bằng0; phải giữ cặp coverage/nullable profit trong báo cáo Word.
- Không có đề xuất backfill70dòng; không sửa catalogcost để làm báo cáo PASS. Tính toàn vẹn cost của đường rawSQL ngoàiEF vẫn cần kiểm soát quyền DB.

### 15.6. Phân hệ/bảng để viết Word và chọn dữ liệu triển khai

| Phân hệ / lớp dữ liệu | Bảng (dbo) | Cần đưa vào demo deploy |
| --- | --- | --- |
| Tài khoản/phân quyền | tblRole, tblRolePermission, tblUser, tblUserBranch | Giữ danh mục/quyền đã duyệt, tạo admin/nhân viên demo riêng; không copy hash/password/tên/điện thoại user thật. Phải xử lý phụ thuộc SuperAdmin11 có kiểm soát. |
| Chi nhánh/bàn | tblBranch, tblArea, tblTables, tblTable_status, tblTable_type, tblBooking_status, tblOrders_status | Danh mục tối thiểu với branch hoạt động, giờ/lịch phù hợp; contact branch được duyệt; bảo toàn PK/FK và active flags. |
| Catalog | tblMenu, tblMenuCategory, tblMenuItem, tblCombo, tblComboItem, tblComboBranch | Copy danh mục bán được duyệt; ảnh/upload được quyền dùng, OrderTypeScope và branchscope; không coi scope-table rỗng là thiếu dữ liệu mặc định. |
| Booking/vận hành | tblBooking, tblOrder, tblOrder_detail, tblOrderComboComponent | Schema bắt buộc; dữ liệu lịch sử thật không copy. Demo mới tạo qua workflow chuẩn hoặc fixture được duyệt, không Booking giả cho Delivery. |
| Giao hàng | tblBranchDeliverySetting, tblOrderDelivery, tblOrderDeliveryEvent | Policyfee/threshold theo branch; không copy recipient/phone/address/note thật. |
| Promotion | tblPromotion, tblPromotionBranch, tblOrderPromotion, tblPromotionUsage | Chương trình mẫu riêng, tôn trọng cảProductScope vàOrderTypeScope; không copy quota usage thực tế. |
| Loyalty | tblCustomer, tblMembershipCard, tblPointHistory | Account/customer mẫu và số dư/history mới có căn cứ; không đổi tên rồi copy tài chính thật. |
| Thanh toán | tblOrderPayment, tblOrderPaymentAdjustment, tblMomoPayment, tblVnpayPayment, tblVnpayIpnEvent, tblVnpayRefund, tblVnpayRefundAudit | Schema giữ đầy đủ; dữ liệu deploy sạch ban đầu rỗng, không copy pending/callback/reference thật. Không fakeSucceeded; chỉ Sandbox cho demo được duyệt. |
| Audit/outbox | BookingCancellation, tblOrder_cancelled, tblBookingConfirmation, tblBookingEmailOutbox, tblBookingRefundRequest | Schema phải giữ. Không copy email/HTMLsnapshot/outbox cũ vào demo để tránh gửi lại hoặc lộ PII. |
| AI | tblAiConversation, tblAiMessage, tblAiAction | Không copy history/action/session binding thật; schema rỗng và APIkey ngoàiDB/source. |
| Nội dung/đánh giá/liên hệ | tblSlider, tblRestaurant_info, tblContact, tblMenuReview | Nội dung công khai được duyệt; contactform/review có thể có PII nên không copy nguyên trạng. |
| Legacy/tooling | tblFeedback; sysdiagrams; sp_*diagram*, fn_diagramobjects; __EFMigrationsHistory | Feedback chờ quyết định; diagram export riêng phục vụ ERD, không chứa credential; history phản ánh provenance thật, không chèn giả migration. |

Quan hệ cho ERD: toàn bộ74FK có nullable, thứ tự cột, ON DELETE/UPDATE và cardinality tính từunique index ở mục11. Ví dụ Delivery.IdOrder là PK+FK → mỗi Delivery có1Order, mỗiOrder có0..1Delivery; BookingConfirmation.BookingId/BookingCancellation.BookingId tương tự. OrderPaymentAdjustment→OrderPayment dùng khóa ghép(IdOrderPayment,IdOrder); VnpayPayment→OrderPayment khóa ghép(OrderPaymentId,IdOrder), không chỉjoinmỗiPaymentId. ComboItem và OrderComboComponent có khóa ghép theo sản phẩm; thành phần là snapshot chuẩn bị, không là khoản doanh thu thứ hai.

Quy tắc toàn vẹn: FK trusted/enabled, CHECK tiền/state/scope, UNIQUE request/transaction/fingerprint, rowversion concurrency; SQL CHECK chỉ kiểm predicate đã khai báo và nullable có thể gây UNKNOWN. Receipt/audit immutable còn dựa KDContext protection và service, không có business trigger SQL bảo vệ mọi update trực tiếp. Least-privilege DB account là điều kiện deploy.

**Admin hủy Booking sau Hotfix:** nhân viên đúngpermission+branch được yêu cầu hủy trước check-in bất kỳ thời điểm nào, kể cảassigned/future; lýdo bắtbuộc. No-show là lựachọn riêng, quágrace15phút mới được ghi. GET vàPOST kiểm lại cùng financialpolicy; chỉLedgerFailed/Canceled cóevidence terminal-unpaid mới không chặn, cònPending/NeedsReview/receipt/refund cần workflowhiệncó. Transaction locks Booking→Orders→Table/Card, scopeaudit-only không sửa receipt; Booking/Order voidaudit, quota release, tableRefresh và cancellationOutbox cùng workflow. Không đổi self-cancel; không tựRefund,không xóa món. Bằng chứng: BookingCancellationPolicy, BookingLedgerCancellation, BookingsController.Cancel/Index/Details, BookingFinancialEvidence, BookingWorkflowJournal, TableAvailability.RefreshAsync. Tham khảo Hotfix148checks trước đó do người dùng nghiệmthu, **không chạy lại trongGĐ2.3**.

### 15.7. Schema baseline Deploy và hai phương án

**Chọn baseline SQL thực tế sau Unicode Hotfix + source GĐ2.2**, chưa coi EF migration history là baseline tạo mới. Chốt các drift ở15.4 trước khi gọi baseline “đồng nhất”. Không cần drop legacy để đạt chạy demo.

**Phương án A — clone SQL hiện tại vào môi trường staging riêng (ít rủi ro tương thích):**
1. Sau phê duyệt mới backupCOPY_ONLY+CHECKSUM,VERIFYONLY; restore vào DB riêng/SQLServer tương thích, không ghi đè DB gốc.
2. Snapshot restore chứa dữ liệu cá nhân và pending thật; **không đưa file backup lên public hosting/Git** hoặc chạy worker/provider trên bảnclone thô. Làm sạch ở staging riêng theo allowlist được duyệt, hoặc dùng clone chỉ để xuất schema và bỏ toàn bộ dữ liệu nghiệp vụ khỏi gói deploy.
3. Tạo DB deployment sạch từ schema đã chốt; nhập duy nhất catalog/rbac/policy đã duyệt + identity demo mới. Chỉ public khi test rằng không còn PII/outbox/providerreference.
4. Native restore cần hosting cho phép RESTORE, compatibleengine/collation/permission; dịch vụ như AzureSQLDatabase không mặc định nhận file.bak. Cần chọn khả năng BACPAC/schema+data selective phù hợp host sau khảo sát, không tự hạ compatibility.

**Phương án B — fresh database từ consolidated schema baseline (khuyến nghị demo công khai sạch):**
- Export schemaSQL hiện tại: table/cột/type/default/identity/PK trước, sau đó FK/CHECK/index/filter, SQLobjects cần thiết. Giữ lịch sử migration provenance riêng, không giả applied migrations; quyết định giữ history row gốc hay provenance mới phải ghi trong manifest, không tự insert các migration chưa chạy.
- Không dùng `KDContext.Database.GenerateCreateScript()` nguyên bản làm chuẩn deploy: sẽ thêm Tender-only và thiếu SQL-only/tooling/constraints drift. Không dùng `Update-Database` từ chuỗi migration cũ.
- Tạo data seed mới có danh mục + tài khoản demo đã được duyệt; không chạy DbSeeder hiện tại tự động vì có dữ liệu/account/quyền mặc định và sideeffect. Các Role/Booking/Table/Order status ID cần đúng ý nghĩa code, branch/table/catalog active, membership/promo được tạo hợp lệ nếu demo cần.
- Dữ liệu cá nhân giả dùng domain.invalid, phone giả và địa chỉmẫu; không tạo hoặc copy giao dịchproviderSucceeded. MoMo newpayments bị khóa bằngPostConfigure; lịch sử schema vẫngiữ.
- Đây là **phương án**, chưa có consolidated deploy script/seed mới được tạo hoặc kiểm thử trongGĐ2.3. Điều kiện kết thúc deploy chưa đạt.

### 15.8. Scripts hiện có và thứ tự phụ thuộc bắt buộc

Với restore đủ schema mới nhất: **không replay lại scripts**. Chỉ chạy schema verification read-only so baseline sau restore. Với fresh DB: cần consolidated baseline hoặc kiểm trạng thái từng delta; bảng dưới là **thứ tự dependency để tái sử dụng định nghĩa**, không là danh sách lệnh được phép chạy thẳng trên hosting.

| Thứ tự | Schema cần có / script tham chiếu | Điều kiện |
| --- | --- | --- |
| 0 | Core tables: user/role/branch/area/table/status/menu/customer/Booking/Order/detail | Export schema SQL thực tế, không có một script core sạch đã chứng minh tạo được từ0; chốt5FK và cácdelete drift trước. |
| 1 | UserBranch, cancellation/service-clock/Void columns, membership/point core; `KD_Restaurant_UserBranch_Proposal.sql`, `KD_Restaurant_BookingCancellation_Review.sql` + source mappings | Tên Proposal/Review không là bằng chứng production-ready; phải chọn object/column definitions đủ và đúngtarget. |
| 2 | Promotion catalog/snapshot/quota: `AddPromotionManagement.sql`, `KD_Restaurant_PromotionPerCustomerUsage_Review.sql`, `KD_Restaurant_PromotionFullQuota_FinalReview.sql` | Phụ thuộc Order/Customer/Branch/User; minimal/oldreview không cộng lặp. |
| 3 | Cost: `KD_Restaurant_OrderDetail_CostSnapshot.sql`; Booking confirmation/refund-demo/outbox: `KD_Restaurant_BookingSelfCancel_Outbox.sql` | Outbox/refund-demo tham chiếu MoMo payment, giữ schema lịch sử. Không triển khai EventType3. |
| 4 | Sáu bảng Ledger/VNPAY/Refund: `KD_Restaurant_LedgerVnpay_Deployment.sql` | Bảndeploy main target, cầnOrder/User keys; không chạy cácproposal LocalDB cũ thaythế. |
| 5 | Combo vàproductscope: `KD_Restaurant_Combo_Additive.sql` | Phụ thuộc menu/orderdetail/promotion; snapshotcomponent,IdMenuItemnullable cho combo. |
| 6 | `KD_Restaurant_DeliveryFoundation.sql` | Phụ thuộcLedger vàPromotion; mở rộng deliveryfee/check; giữ Order không Booking. |
| 7 | `KD_Restaurant_ComboOrderTypeScope.sql` | Phụ thuộcCombo; mặc địnholdcombo3. |
| 8 | `KD_Restaurant_AiFoundation.sql` | Phụ thuộcUser; action/historyowner/FK/rowversion. |
| 9 | `KD_Restaurant_BookingCheckoutLifecycle.sql` → `KD_Restaurant_BookingNotes_Unicode_Hotfix.sql` | Sau coreBooking/Order, giữ CheckoutCompleteddefault1vàUnicode255. |
| 10 | BranchLatitude/Longitude, mọi additive column/index còn lại theoDataDictionary | Không thấy một chuỗiscript đầyđủchứngminh táihiện toàn53bảng; sourceBranchCoordinates vàmetadata làtiềnđiều kiệnđối chiếu, khôngtựphátminhDDL. |

Nhiều script khóa **server/database cụ thể**, đường backup cục bộ và trạng thái “object chưa tồn tại”; một số proposal chỉ fixture/test. **Không sửa guard tại chỗ rồi chạy bulk**. Tách reviewed hosting baseline có targetguard riêng vàfreshbackup mới, không dùng đường backup lịch sử trongscript như bằngchứng backup deployment hiện tại.

Không đưa cácscript `DemoOrder4043_Void`, `SandboxOrders4055_4057_Void`, `ThreeDemoVoid_Proposal`, `OutboxLateReceipt_Proposal`, DemoTender/testfixture vào chuỗi deployschema chính. Giữ chúng trênsource phục vụaudit/rollback, khôngxóa.

### 15.9. Hosting: blocker và quyết định cần người dùng duyệt

- Connection local dùng Windows Integrated Security; hosting cần SQL identity/managed identity phù hợp, database/server endpoint vàTLS được duyệt. `Program.cs:40–49` khóa DeploymentTarget vàSuperAdmin11; không sửacredential/config tronglượt này. Không dùngtênserver cũ ởhostmới hoặc bỏguard.
- Startup verifiers cần quyềnmetadata (`VIEW DEFINITION` theoStore) và đủPK/FK/index/check; worker/outbound/Seeder phải được cấu hình antoàn tronggiaiđoạn deployriêng. Không tắtverificationđểqua lỗi.
- SQLServer16.0.1000.6/compat160; cần hosthỗtrợ phiênbản/schema, backupimport, dunglượnguploads/SQL vàruntime; DB80MiB khôngchứngminh tổngappvừa freehosting/RAM.
- Cần duyệt: (a) xóaFeedback haygiữ; (b) deletepolicy cho5FKsong song và cácmappingdrift; (c) xửlýMODEL-onlyTender màkhônglàmtesthỏng; (d) freshschema/catalogsạch hayrestorestaging; (e) bộdữliệudemomới/tài khoản/quyềnvàhostingtarget.
- Chưa có DROP/CLEAN_DATA được thực thi hoặc đủ điều kiện chạy ngay. Không xóa70NULLcost,không chạm2MoMoPending/3VNPAYPendingdemo hay dữliệugiao dịch khác.
- GĐ2.3 chỉcập nhật tài liệu này. **KhôngDDL/DML,khôngbackupmới,khôngmigration,khôngbuild/test,khôngprovider/email,khôngstop/restart/push. Dừng trước thay đổi database.**
