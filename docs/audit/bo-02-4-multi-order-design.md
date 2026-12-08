# BO-02.4 — Thiết kế Multi-Order trên một Booking

Ngày **18/11/2026**, Asia/Bangkok. **ANALYSIS/DESIGN ONLY.** Bản cập nhật chính sách ngày18/11/2026 chỉ sửa tài liệu BO-02.4 và thêm kế hoạch A–H; không sửa source/test/config, không build/chạy test/app/Seeder, không tạo/chạy migration, không kết nối database hoặc gọi MoMo.

Ký hiệu: **HT** = thấy trong source hiện tại; **XN** =12 chính sách ban đầu và7 nhóm quyết định bổ sung đã phê duyệt; **ĐX** = phương án kỹ thuật để thực thi chính sách, chưa triển khai. Khảo sát kỹ thuật không mở lại quyết định nghiệp vụ. Dòng source tính trên working tree, không phải HEAD sạch. Đã đọc AGENTS.md (rỗng), các Skill aspnet-core-mvc, efcore-sqlserver, restaurant-domain, code-review-testing, báo cáo BO-02.1, BO-02.3 và BO-02.3.1; đối chiếu trực tiếp code liên quan.

## 1. Chính sách cố định và ranh giới bằng chứng

Giữ nguyên cả12 quyết định XN: Booking có nhiều Order độc lập; nhân viên được tạo bổ sung; tối đa một Draft/Unpaid; không sửa/gộp hóa đơn paid; thanh toán riêng mỗi Order; thanh toán tách kết thúc Booking; chỉ kết thúc khi xử lý mọi nghĩa vụ; loyalty per-Order và dùng số dư thực đã gồm điểm hợp lệ của Order trước; giữ chuyển bàn hiện tại; không hủy trực tiếp paid Order, refund riêng; Pending/NeedsReview khóa sửa; giữ snapshot/BO-03/MoMo idempotency. PaymentReceived cũng tiếp tục khóa như guard hiện có, không tạo khoảng trống giữa receipt và Apply.

### Bảng chính sách đã chốt

| Mã | Chính sách đã phê duyệt |
| --- | --- |
| P01 | Một Booking có thể có nhiều Order. |
| P02 | Nhân viên được phép tạo Order bổ sung cho Booking. |
| P03 | Mỗi Booking tối đa một Order chưa thanh toán Draft/Unpaid. |
| P04 | Order bổ sung độc lập, không chỉnh sửa hoặc gộp vào Order đã thanh toán. |
| P05 | Mỗi Order có quy trình thanh toán độc lập. |
| P06 | Thanh toán Order và kết thúc Booking là hai nghiệp vụ riêng. |
| P07 | Chỉ kết thúc Booking khi mọi nghĩa vụ Order đã được xử lý. |
| P08 | Loyalty theo từng Order; Order mới dùng số dư thực tế, gồm điểm đã cộng hợp lệ từ Order trước. |
| P09 | Giữ hành vi chuyển bàn hiện tại. |
| P10 | Không hủy trực tiếp Order đã thanh toán; hoàn tiền là nghiệp vụ riêng. |
| P11 | Pending/NeedsReview tiếp tục khóa chỉnh sửa; giữ cả PaymentReceived lock hiện có. |
| P12 | Giữ snapshot giá, bất biến BO-03 và idempotency MoMo hiện có. |
| S01 | Chỉ tạo Order bổ sung khi Booking Serving. |
| S02 | Draft rỗng được Void có lý do/lưu vết; Order có món chỉ Void sau kiểm trạng thái chế biến và điều kiện nghiệp vụ. |
| S03 | Booking chưa bắt đầu phục vụ được hủy sau xử lý Orders; Booking Serving phải FinishBooking, không dùng CancelBooking thay thế. |
| S04 | Bắt buộc quyền nhân viên theo chi nhánh; khảo sát cơ chế gán nhân viên–chi nhánh vì tblUser chưa có branch scope. |
| S05 | Booking quản lý thời gian phục vụ; Order bổ sung không dùng TimeIn/TimeOut làm clock riêng. |
| S06 | Legacy/unknown/sai tài chính phải đối soát; MVP không refund, trường hợp liên quan bị chặn và có hướng dẫn. |
| S07 | Chủ Booking đăng nhập được xem mọi Order thuộc Booking mình; guest chỉ xem khi có cơ chế cấp quyền rõ ràng. |

Các câu “cần duyệt” trong bản BO-02.4 trước về7 nhóm này được thay thế bằng phê duyệt hiện tại. BO-02.1/BO-02.3/BO-02.3.1 giữ nguyên như hồ sơ lịch sử, không là bằng chứng code đã thực thi chính sách mới. XN không đồng nghĩa tên cột/index, cấu trúc audit hoặc thuật toán khóa đã được nghiệm thu.

Kế hoạch chi tiết: [BO-02.4 — kế hoạch A–H](bo-02-4-implementation-plan.md).

BO-02.1 là đề xuất kỹ thuật cũ, không phải schema đã triển khai; Booking quản lý clock đã được chốt, còn parent/key và cách lưu clock là chi tiết kỹ thuật. BO-02.3 đã sửa identity; BO-02.3.1 đã sửa tổng hiển thị long. Không lặp lại kết luận cũ rằng source vẫn gộp detail theo Booking hoặc vẫn thiếu OriginalPrice: những phần đó đã thay đổi.

**“Schema thực tế” trong báo cáo chỉ là schema khai báo bởi entity, KDContext, migration và snapshot trong repository.** Chưa đọc metadata/data SQL triển khai; chưa xác nhận schema drift, trigger, index thật hay dữ liệu lịch sử. Cần kiểm tra trên bản sao triển khai trước khi tạo migration. Không dùng EnsureCreated/test cũ để khẳng định deployment đúng schema.

## 2. Kiến trúc hiện tại và các xung đột

| Source / class-method | HT hiện tại | Xung đột/rủi ro nếu bật tạo nhiều Order ngay |
| --- | --- | --- |
| Models/tblBooking.cs:8–36; tblOrder.cs:9–44; snapshot:605,666,1163 | Booking collection Order; IdBooking nullable FK/index không unique; TimeIn/TimeOut trên Order | Database lưu được1–n nhưng ứng dụng chưa quản lý lifecycle nhiều hóa đơn |
| Services/BookingOrderIdentity.cs:10–28 | Explicit OrderId kiểm Booking; legacy Booking-only Take(2), ambiguity409 | Giữ adapter; không đổi thành latest khi có nhiều Order |
| Services/OrderItemEditGuard.cs:16–75 | Khóa/transaction, cardinality>1 từ chối; paid/closed/receipt/unknown khóa | Phải thay riêng discovery/cardinality bằng guard đúng Order, bảo toàn mọi state/money check |
| BookingsController.CheckIn:349–440 | Booking U lock/Serializable; tạo đầu tiên hoặc tái dùng một Order; >1 từ chối; ghi TimeIn/IdTable | CheckIn phải trở thành service operation Booking; không lựa một hóa đơn lịch sử để ghi giờ/bàn |
| BookingsController.CompleteOrder:444–514 | Order U lock; kiểm cardinality1; cash/paid-close rồi TimeOut, Booking inactive/status4, trả bàn | Không thể dùng cho SettleOrder: thu A sẽ đóng Booking khi B còn nghĩa vụ |
| BookingsController.AddMenuItem:516; UpdateOrderItem:617 | Có OrderId/Detail mapping; D/H/G đồng bộ trong lease; Add có nhánh tạo Order đầu tiên | Không bỏ guard để Add tự tạo bổ sung; cần intent/key tạo riêng và thống nhất mọi creator |
| BookingsController.Cancel:709–775 | Hủy Booking/trả bàn, chọn latest PaymentTime??OrderDate gắn cancellation; không paid/outstanding guard | Log sai đối tượng, có thể đóng Booking còn receipt/Order chưa xử lý; không có refund |
| BookingsController.AssignTable:268–343 | Đổi Booking/bàn, có thể bổ sung Branch khi thiếu; không sửa Order.IdTable | Giữ đúng hành vi này, không rewrite paid history; cần đưa vào protocol khóa chung |
| BookController.Index/History:61–64,118–121; OrderSummaryHelper:21–32 | Một summary/Booking, chỉ selected Order khi duy nhất; ambiguity cảnh báo | Cần Booking summary và danh sách Order riêng, không chỉ gỡ cảnh báo |
| BookingsController.CurrentOrder:1230, Invoice:1315, lookup:1427 | Đã đọc theo explicit OrderId, lookup detail key OrderId | Tái dùng; legacy thiếu ID vẫn fail-closed, GET Booking cần điều hướng sang danh sách |
| Views/Bookings/Index.cshtml:19–27 | Tổng Amount hiển thị long, không gộp Order mơ hồ; NonNegative giữ nguyên | Long không thay cho policy cộng nhiều invoice; tổng chưa biết không được coi0 |
| CartController.Checkout:355, ConfirmPayment:385–505 | Per-Order ownership; lock Order; BO-03; request snapshot; preview điểm chỉ MoMo/online | Có thể tái dùng identity/money, nhưng protocol khóa và điều kiện đóng phải đồng bộ với Booking lifecycle |
| MomoSettlementService:33–67,89–231 | Xác thực/match request; Order lock; receipt commit trước Apply; Use/Earn/Order/Succeeded trong Apply transaction | Đã per-Order; không thay callback identity thành Booking. Phải xử lý gate/lifecycle sao cho không mất receipt |
| MembershipService:13–29,79–201 |1 điểm/10.000đ net,1 điểm dùng=1.000đ; ReferenceId=OrderId; Card lock + history checks | Giữ rates và per-Order; preview chưa reserve, shared-card cần kiểm lại lúc settle |
| HomeController:38–116,160–163; Home/Index.cshtml | Paid Orders; loại Booking status3; lọc OrderDate; ưu tiên H dương rồi detail.Amount; cost catalog hiện tại; nhãn doanh thu món trước điểm | Hủy Booking có paid có thể làm mất doanh thu trên báo cáo dù chưa refund; không tự đổi định nghĩa trong feature |
| Security/PermissionAuthorizeAttribute.cs:43–65; Models/tblUser.cs; EmployeeController:48 | Permission theo role; nhân viên là tblUser; không có tblEmployee/IdBranch trên User | Chưa có bằng chứng quyền theo chi nhánh. Không giả định role Staff có branch scope sẵn |

Luồng hiện tại: PlaceOrder tạo Booking+Order/detail mới; WalkIn tạo Booking+Order có TimeIn; CheckIn/Admin Add có thể tạo Order đầu tiên. ConfirmPayment/cash/IPN chỉ xử lý Order; riêng CompleteOrder hiện gộp thêm đóng phục vụ. Không có service/endpoint create bổ sung, FinishBooking, CancelOrder hoặc refund được tìm thấy trong phần nghiệp vụ này.

## 3. Mô hình mục tiêu và state machine

ĐX mở rộng các controller/service hiện có, không dựng hệ thống thanh toán thứ hai. Booking là aggregate điều phối phục vụ; Order là hóa đơn độc lập. DTO `BookingDetail` chứa `Orders[]` với OrderId, trạng thái, tổng và receipt của riêng Order. Mọi writer nhận OrderId nếu tác động hóa đơn; ID từ client không cấp quyền.

### 3.1 Booking

```mermaid
stateDiagram-v2
  [*] --> Reserved
  Reserved --> Serving: POST CheckIn
  Reserved --> Cancelled: POST CancelBooking / policy hợp lệ
  Serving --> Serving: Create/Settle/CancelOrder/AssignTable
  Serving --> Finished: POST FinishBooking / mọi nghĩa vụ đã xử lý
  Finished --> [*]
  Cancelled --> [*]
```

Đây là trạng thái **logic mục tiêu**, không tự gán enum/ý nghĩa mới vào IdStatus triển khai. Reserved/Serving đối chiếu status1/2 và isActive hiện tại; Finished/Cancelled đối chiếu4/3. Trạng thái không xác định/mâu thuẫn là review, chặn writer nguy hiểm. Không mở lại Booking đã kết thúc/hủy bằng tạo Order.

### 3.2 Order và payment là hai trục

ĐX một `FinancialState` mới: Open=0 (gồm Draft rỗng/Unpaid có món), Paid=1, Voided=2; legacy chưa phân loại=null. Draft/Unpaid là hai nhãn trong **cùng một slot Open**, không là hai slot. Không tái dùng Status null/1 hiện tại vì MarkOrderPaid vẫn gán1 và nguồn tạo có nhiều giá trị.

```mermaid
stateDiagram-v2
  [*] --> Open: CreateInitial/CreateAdditional
  Open --> Open: Add/Update/Remove khi không payment lock
  Open --> Paid: settle atomic + PaymentTime + Use/Earn
  Open --> Voided: CancelOrder được duyệt, không receipt/outstanding
  Paid --> Paid: replay/read-only, không chỉnh hóa đơn
  Voided --> Voided: replay/read-only, không mở lại
```

Payment overlay giữ enum hiện có: Pending0 → PaymentReceived3 → Succeeded1; Apply business lỗi → NeedsReview4 → Succeeded khi đối soát có bằng chứng; final failure → Failed2 theo MomoResultCodes. NeedsReview/PaymentReceived vẫn **Open về nghĩa vụ**, chiếm slot; lỗi/timeout/Failed payment không tự void Order. Unknown state hoặc Paid mâu thuẫn ledger phải review và chặn finish/create theo đề xuất fail-closed. Không đổi giá trị enum MoMo hay chữ ký.

Paid chưa kết thúc phục vụ là bình thường. Sau paid, slot được giải phóng trong cùng transaction settle; Booking vẫn Serving. Không dùng TimeOut của một Order để kết thúc Booking hoặc cấm create B. Refund nếu có là ledger/trạng thái xử lý riêng, không Paid→Open/Voided và không xóa PaymentTime.

## 4. Tạo Order bổ sung

**XN:** do nhân viên, nhiều hóa đơn độc lập, tối đa một Open. **XN S01:** chỉ tạo bổ sung khi Booking Serving; Reserved không được tạo bổ sung. Khảo sát luồng Order đầu tiên riêng, không dùng đường này để lách Serving. Không ép ParentOrderId hoặc số tiền tối thiểu tự đặt.

Contract ĐX: `POST CreateAdditionalOrder(bookingId, creationRequestId)` với antiforgery; server lấy Customer/Branch/Table từ Booking, creator từ principal. Kiểm User còn active, role/permission đã duyệt, Booking thuộc branch được phép; không nhận CustomerId/BranchId/parent tùy ý làm authoritative. Chưa mở public/guest create.

1. Authorize rồi begin transaction; lấy Booking UPDLOCK/HOLDLOCK bằng PK, reload Booking.
2. Tìm CreationRequestId persisted **trước kiểm Booking đã đóng/Open hiện tại** để replay cùng intent trả đúng Order cũ, kể cả Order đó đã paid/void. Vẫn kiểm quyền hiện tại và key bound đúng Booking/creator/intent; khác payload409, không lộ Order của Booking khác.
3. Booking còn hợp lệ; kiểm toàn bộ Orders/ledger ở scope Booking cho legacy unknown/outstanding bất thường. Nếu đã có một Open: trả409 kèm ID được phép xem và hướng dẫn mở nó; không silently tạo key mới hoặc coi đó là replay của lệnh khác.
4. Nếu không Open và đủ điều kiện: insert Open mới với key, Customer/IdTable snapshot tại tạo, H=G=R=0, points0, detail rỗng. Không copy detail/discount/receipt từ hóa đơn trước. Giá chỉ chốt khi thêm dòng theo quy tắc BO-03 hiện tại.
5. Commit; trả OrderId/URL. Unique index là hàng rào thứ hai; lỗi unique rollback toàn tx, mở context mới đọc key/slot rồi trả replay/conflict phù hợp. Không retry Add tạo món mù quáng.

Hai click cùng key chỉ tạo1 Order; hai key khác cũng không tạo2 Open. Key giữ nguyên sau timeout/mất response, persisted qua restart. Key là UUID ngẫu nhiên do client giữ cho intent, không phải auth token hoặc secret; DB unique không thay mapping/authorization. ĐX lưu CreatedByUserId (nullable legacy, FK Restrict/NoAction phù hợp), CreatedAtUtc cho audit; OrderDate cũ vẫn giữ semantics hiện tại.

**Draft rỗng — XN S02:** được Void khi có lý do và lưu vết. Thiết kế giữ slot cho đến xử lý hợp lệ, không tự hết hạn/auto-delete/auto-paid vì H=0. Người dùng mở lại hoặc POST CancelOrder rỗng có audit; FinishBooking báo blocker và yêu cầu xử lý rõ. Một Order có món giá snapshot0 không tự được coi “rỗng”. Void có món bắt buộc kiểm trạng thái chế biến và điều kiện nghiệp vụ theo S02; nguồn dữ liệu/fresh-check/audit cần khảo sát, không phải quyền bỏ qua kiểm tra.

Tất cả creator cũ PlaceOrder/WalkIn/CheckIn/Add-initial phải khởi tạo state/key phù hợp và tham gia cơ chế slot. Không cho Add booking-only âm thầm sinh hóa đơn B sau paid; create bổ sung là lệnh riêng có intent. Legacy nhiều Order chỉ read/quarantine, không tự chứng nhận hợp lệ.

## 5. Thanh toán Order độc lập

### Tiền mặt / SettleOrder

ĐX `POST SettleOrder(bookingId, orderId, commandId, paymentMethod, amountGiven, ...)`. Khóa/reload đúng Order và Booking, kiểm mapping/branch/permission, invariant D/H/G/R, Open, không outstanding. Giữ policy quầy hiện tại: preview điểm chưa dùng có thể reset và thu đủ hàng; không tự mở redeem tại quầy. Nếu muốn cash+points là yêu cầu mới cần duyệt riêng.

Chuyển phần thu tiền từ CompleteOrder sang service dùng chung, giữ MarkOrderPaid/Membership và transaction atomic. **Không ghi TimeOut/Booking inactive/status4/bàn** ở SettleOrder. Paid replay trả kết quả đã ghi, giữ PaymentTime/method/points; nếu cần tender/change audit/replay trả đúng số cũ, dùng persisted command/receipt, không overwrite Notes bằng request mới. Phần command/receipt tiền mặt là đề xuất persistence bổ sung, không claim model hiện tại đã lưu đủ.

### MoMo / Receipt / Loyalty

Giữ ConfirmPayment theo OrderId, snapshot request H/R/P và các identifier riêng; không tạo request B bằng ID của A. ValidateCallback trước lookup nghiệp vụ, Matches/TransId/unique indexes hiện tại giữ nguyên. MomoReturn chỉ hiển thị/redirect, không tự paid từ query string. Không dùng ExtraData làm xác thực.

Receipt transaction vẫn commit độc lập trước Apply. Apply chỉ khóa/tải `payment.IdOrder`, kiểm BO-03 và preview/balance, trừ/cộng điểm, PaymentTime/FinancialState=Paid và payment.Succeeded trong **cùng transaction**. Apply lỗi rollback Order/card/history nhưng receipt tồn tại; business lỗi NeedsReview, lỗi hạ tầng có thể giữ PaymentReceived cho retry. Không đánh Failed để mở slot/thu tiền lại.

Callback A dù tới sau B đã tạo/paid chỉ xét request A; replay không thay A timestamp/điểm, không chạm B. Pending event tới sau receipt không quay lui state. Pending/received/review giữ khóa; timeout local không là final failure. Code hiện tại coi Failed terminal trong AcceptVerifiedResultAsync; **không được giả định callback success trái terminal Failed sẽ tự được ghi receipt bởi code cũ**. Nếu provider gửi kết quả trái terminal đã xác minh: giữ sự kiện đối soát có kiểm soát theo cơ chế đối soát/audit cần khảo sát kỹ thuật, không sửa hóa đơn khác, không force Succeeded hoặc đổi idempotency rules để che mâu thuẫn.

## 6. FinishBooking và nghĩa vụ

`POST FinishBooking(bookingId, commandId)` tách riêng, token/quyền, transaction Booking gate. Query **mọi Order và mọi payment liên quan**, không chọn một Order/không chỉ unpaid latest; khóa Orders theo Id tăng dần, đọc fresh payment. Điều kiện ĐX:

| Order/payment | Nghĩa vụ đã xử lý? | Finish |
| --- | --- | --- |
| Paid hợp lệ, không unresolved receipt, có thể chưa TimeOut | Có | Cho xét tiếp mọi Order; chưa TimeOut không phải unpaid |
| Voided hợp lệ theo S02, audit đầy đủ, không paid/receipt/outstanding chưa xử lý | Có | Cho xét tiếp; không tự Void tại Finish |
| Draft rỗng/Open có món | Chưa | Chặn; không tự void/paid |
| Pending, PaymentReceived, NeedsReview | Chưa | Chặn, kể cả một Order khác đã paid |
| Unknown/legacy state chưa phân loại, orphan/mapping hoặc Paid/ledger mâu thuẫn | Chưa xác định | Chặn/review |
| Failed payment nhưng Order còn Open | Chưa | Chặn; Failed payment không xử lý nghĩa vụ Order |
| Booking0 Order | Không có nghĩa vụ Order, vẫn kiểm lifecycle/giao dịch bất thường | Chưa Serving: CancelBooking sau kiểm tra; Serving: FinishBooking, không Cancel để né quy trình |

Theo S06, legacy/unknown/sai tài chính phải được đối soát; khi chưa xác minh đủ thì chặn thao tác liên quan và hướng dẫn xử lý. Source BO-03 hiện có ngoại lệ kết thúc phục vụ paid legacy thiếu OriginalPrice; đây là hiện trạng phải khảo sát tương thích, không là quyền tự động bỏ qua yêu cầu đối soát trong thiết kế mới. Sau đối soát có bằng chứng, không tạo giao dịch tài chính mới hoặc backfill G để ép khớp. Không coi HasOutstanding=false một mình là đủ chứng minh nghĩa vụ hoàn tất.

Nếu hợp lệ: ghi ServiceEndedAtUtc lần đầu, Booking inactive/status4 và trả đúng bàn hiện tại, commit atomic. Replay trả kết quả cũ, không đổi clock/bàn mới hoặc phát email lần nữa. CreateAdditionalOrder và Finish dùng **cùng Booking gate**: create thắng thì finish thấy Open và chặn; finish thắng thì create thấy ended và chặn. Không có cửa sổ chèn B sau bước kiểm rồi vẫn finish.

Giữ chuyển bàn hiện tại; trước trả bàn kiểm tham chiếu phục vụ thực tế để không giải phóng bàn đang có lượt khác. Nếu có Booking khác dùng bàn/dữ liệu lịch xung đột, phải xác minh dữ liệu và cơ chế bảo vệ theo hành vi chuyển bàn đã chốt, không tự coi một status Table là khóa nghiệp vụ. Notifications/in ngoài transaction; nếu cần bảo đảm delivery dùng outbox/task riêng, không phát network khi giữ lock.

## 7. Sequence diagram mục tiêu

Các sơ đồ là ĐX, chưa chạy. B=Booking gate; O=Order lock; C=Card lock.

```mermaid
sequenceDiagram
  actor Staff
  participant MVC
  participant DB
  Staff->>MVC: POST CreateAdditionalOrder(bookingId,key) + token
  MVC->>MVC: Role/permission/branch/user validation
  MVC->>DB: Begin; lock B; reload; lookup key
  alt Key tồn tại và đúng intent/quyền
    DB-->>MVC: OrderId cũ, kể cả paid/void
  else Key mới
    MVC->>DB: Kiểm Booking, Open slot, legacy/ledger; insert Open + key
    DB-->>MVC: Unique slot/key enforce; commit
  end
  MVC-->>Staff: OrderId hoặc conflict rõ ràng
```

```mermaid
sequenceDiagram
  actor Caller
  participant MVC
  participant DB
  participant MoMo
  Caller->>MVC: Settle/Confirm đúng OrderId
  MVC->>DB: B rồi O; kiểm invariant/ledger; snapshot request
  alt Cash hoặc toàn điểm
    MVC->>DB: C khi cần; Use/Earn + Paid atomic; commit
  else MoMo
    MVC->>DB: Commit request Pending
    MVC->>MoMo: Create ngoài transaction
    MoMo->>MVC: IPN được xác thực và match snapshot
    MVC->>DB: TX receipt: O + payment; commit PaymentReceived
    MVC->>DB: TX Apply: B rồi O rồi C; invariant; Use/Earn/Paid/Succeeded
    alt Apply lỗi
      MVC->>DB: Rollback Apply; receipt giữ; review/retry đúng payment.IdOrder
    else Apply thành công
      MVC->>DB: Commit; Booking vẫn Serving
    end
  end
```

```mermaid
sequenceDiagram
  actor Staff
  participant MVC
  participant DB
  Staff->>MVC: POST FinishBooking(bookingId) + token
  MVC->>DB: Begin; B gate; reload lifecycle
  MVC->>DB: Lock mọi O theo Id tăng; đọc mọi ledger
  alt Có Open/receipt/review/unknown
    MVC->>DB: Rollback, không trả bàn
    MVC-->>Staff: Danh sách blocker theo OrderId
  else Mọi nghĩa vụ xử lý
    MVC->>DB: End clock + status4 + bàn hiện tại; commit
    MVC-->>Staff: Kết thúc hoặc kết quả replay cũ
  end
```

```mermaid
sequenceDiagram
  actor Staff
  participant MVC
  participant DB
  Staff->>MVC: POST CancelOrder hoặc CancelBooking, target ID + reason + key
  MVC->>DB: Begin; B; O liên quan theo Id; ledger fresh
  alt Paid/receipt/Pending/review hoặc điều kiện Void chưa được xác minh
    MVC->>DB: Rollback; không void/refund/đảo điểm
    MVC-->>Staff: Từ chối hoặc đưa sang quy trình đối soát riêng
  else Đủ điều kiện Void hoặc CancelBooking trước phục vụ theo chính sách XN
    MVC->>DB: Void Order cụ thể và audit Order; hoặc audit Booking + mọi chuyển tiếp rõ
    MVC->>DB: Commit; giữ toàn bộ hóa đơn/detail/history gốc
    MVC-->>Staff: Kết quả có target và ID audit, replay ổn định
  end
```

## 8. Cancel Booking, Void Order, refund: chính sách đã chốt

**XN P10/S02/S03/S06:** không hủy trực tiếp paid Order, MVP không refund. Draft rỗng được Void có lý do/lưu vết; có món phải kiểm chế biến và điều kiện nghiệp vụ. CancelBooking chỉ dành cho Booking chưa bắt đầu phục vụ sau xử lý Orders. Serving luôn dùng FinishBooking.

| Target/tình huống | Quy tắc áp dụng | Chi tiết kỹ thuật cần khảo sát |
| --- | --- | --- |
| Draft rỗng, không vướng request/receipt | Được Void có lý do/audit, không tự động Void | Actor/reason/target/command, replay một sự kiện |
| Open có món chưa paid | Chỉ Void sau kiểm chế biến/điều kiện và không outstanding/receipt vướng xử lý | Nguồn trạng thái, độ tin cậy, fresh-check và bằng chứng audit; chưa xác minh thì không cho qua |
| Payment Failed thật, Order Open | Failed không tự Void; vẫn điều kiện S02 | Chứng cứ final failure; không dùng timeout local |
| Pending/unknown | Khóa và đối soát trước; không fake Failed để mở slot | Hướng dẫn và phân luồng đối soát |
| PaymentReceived/NeedsReview, Apply lỗi | Giữ receipt/Order; không hủy hoặc kết thúc khi nghĩa vụ chưa rõ | Retry/review có lưu vết; không thu lại |
| Paid | Không Void/CancelOrder | Nếu yêu cầu refund: chặn trong MVP và hướng dẫn xử lý riêng |
| Booking chưa phục vụ, Orders đã xử lý hoặc0 Order hợp lệ | Có thể CancelBooking, audit đúng Booking | Recheck lifecycle và tất cả Orders trong transaction |
| Booking chưa phục vụ nhưng còn Order chưa xử lý | Chưa được CancelBooking | Trả blocker cụ thể; không mặc định batch Void các Order |
| Booking Serving, kể cả0 Order/toàn Voided | Chỉ FinishBooking, không Serving→Cancelled | Kiểm mọi nghĩa vụ, clock và bàn trước kết thúc |
| Legacy/unknown/sai tiền hoặc refund chưa xử lý | Chặn thao tác liên quan và hướng dẫn đối soát | Chứng cứ, audit, định tuyến xử lý; không tự repair/refund |

Lịch sử: hủy Booking phải FK Booking, hủy Order phải FK đúng Order. Không dùng Order latest, null IdOrder hoặc Notes để giả định target Booking của sự kiện mới. ĐX thêm bảng BookingCancellation cho target Booking, dùng tblOrder_cancelled cho void Order mới với IdOrder bắt buộc ở application; legacy rows không sửa/reparent. Event actor/time/reason/commandId; replay không thêm log lặp. Cancellation existing ExcludeFromMigrations phải kiểm clone trước lựa chọn migration mapping; nếu bổ sung key/constraint thì additive nullable cho legacy, không xóa row orphan để ép schema.

MVP không triển khai refund/reversal. Ghi chú sau chỉ dành cho công việc ngoài MVP trong tương lai, không mở rộng phạm vi hiện tại: nếu làm refund riêng, bảng refund/adjustment gắn đúng Order và original payment, provider refund ID/idempotency, trạng thái yêu cầu/confirmed/failed; Loyalty reversal là entry bù liên kết history gốc, không xóa Use/Earn hoặc đổi ReferenceId sang Booking. Paid vẫn paid, refund không mở lại slot Open. Partial refund, thời điểm ghi nhận, điểm đã tiêu ở B và số dư thiếu/âm cần policy riêng. MVP chặn và hướng dẫn đối soát, không giả vờ đã hoàn tiền.

## 9. Loyalty, bàn và thời gian

### Loyalty

Giữ rate và ReferenceId=OrderId; Earn tính trên net payable của từng Order như MembershipService/MarkOrderPaid hiện tại, không cộng tròn theo Booking. A net100.000 cộng10 điểm sau commit; B được preview theo số dư mới bao gồm10 điểm đó. Preview không phải Use/reservation; refresh Card trong transaction khi Apply. Nếu A chưa Apply/NeedsReview thì điểm dự kiến A chưa có trong balance B.

Một Open/Booking giảm cạnh tranh nội Booking nhưng không giải quyết cùng Customer ở hai Booking; giữ Card U lock, fresh balance, history checks trong tx. Receipt B thiếu điểm rollback Apply, giữ NeedsReview, không sửa preview request sau receipt để thu lại. Callback trùng cùng Order chỉ một Use/Earn; hai Order khác nhau phải có hai history riêng khi đủ điều kiện. Refund/cancel không đảo điểm bằng cách xóa history. Xem xét unique filtered `(IdCard, ReferenceId, ChangeType)` chỉ cho ReferenceId khác null và Use/Earn sau preflight duplicates; đây là hardening tùy chọn, không thay Card lock hay mở rộng sang reversal chưa có semantics. Kiểm overflow Points int khi tích nhiều Order, không đổi rate để né lỗi.

### Bàn / clock

Booking.IdTable là bàn hiện tại. Giữ AssignTable đổi Booking/table, không sửa Order.IdTable lịch sử, kể cả Order unpaid theo hành vi hiện tại. Order mới snapshot bàn hiện tại ở thời điểm tạo; UI ghi rõ “bàn hiện tại” và “bàn lúc tạo hóa đơn”. Không dùng Order.IdTable cũ để chiếm/trả bàn.

**XN S05:** Booking quản lý clock; Order bổ sung không dùng TimeIn/TimeOut làm đồng hồ phục vụ riêng. ĐX kỹ thuật thêm ServiceStartedAtUtc/ServiceEndedAtUtc nullable, UTC cho dữ liệu mới: CheckIn set Started một lần, Finish set Ended một lần; tạo B không reset clock. Khảo sát mapping nullable/timezone và adapter UI, không khảo sát lại đối tượng sở hữu clock. TimeIn/TimeOut lịch sử giữ nguyên; không backfill bằng min/max Order hoặc assume DateTime.Now cũ là UTC. Không ghi clock riêng cho B hoặc rewrite paid Order cũ để “đồng bộ”. Hiển thị unknown khi thiếu chứng cứ. AssignTable không đổi clock.

## 10. Database đề xuất và cơ chế khóa

### 10.1 Schema hiện có đối chiếu

| Thành phần | Source schema/index/FK | Giới hạn |
| --- | --- | --- |
| Booking→Order | snapshot HasIndex(IdBooking) không unique; nullable FK; không cascade được khai báo trong quan hệ này | Chưa có unique Open, key tạo hoặc FinancialState |
| Order→detail | IdOrder required FK cascade; Amount int, Quantity/PriceSale/OriginalPrice nullable int | Không đổi cột tiền; không delete Order để void |
| Order→MoMo | KDContext:48–62; migration AddMomoPaymentRequests: FK Restrict; Amount bigint, State int; unique RequestId/MomoOrderId/PartnerCode+TransId not null; unique Pending per-Order | Không enforce một Open trên Booking; không đổi thành unique Pending theo Booking |
| Customer→Card→History | KDContext:199–220, snapshot:285,771–776: unique Card.Customer/CardNumber; history FK Card cascade, ReferenceId không FK Order/unique Use/Earn hiện có | Không sửa history khi void/refund; không coi AnyAsync ngoài tx đủ concurrency |
| Cancellation | KDContext:164–181, snapshot:694–701,1185–1190: FK Order cascade, actor SetNull; ExcludeFromMigrations | Không có FK Booking; không đủ để log cancellation Booking trực tiếp |
| User/branch | Models/tblUser.cs không IdBranch; EmployeeController dùng tblUser; permission filter theo Role | XN S04 bắt buộc branch scope; cần khảo sát User–Branch assignments và enforcement |

### 10.2 Đề xuất tối thiểu có bảo đảm database

| Thay đổi dự kiến | Mục đích / constraint |
| --- | --- |
| tblOrder.FinancialState tinyint nullable legacy |0 Open,1 Paid,2 Voided; check giá trị; new writer luôn set. Check liên hệ Paid/PaymentTime và không Void paid phải thiết kế/test cả null legacy, không mặc định Status1=Paid |
| Unique filtered index trên tblOrder.IdBooking, filter FinancialState=0 AND IdBooking IS NOT NULL | Một slot chung Draft/Unpaid, bao gồm Pending/received/review; paid/void giải phóng slot trong tx. Không dùng computed field dựa bảng payment hoặc filter theo trạng thái request |
| tblOrder.CreationRequestId uniqueidentifier nullable; unique filtered non-null | Idempotency durable; key mới không backfill legacy; cùng key khác Booking/intent409 |
| tblOrder.CreatedByUserId nullable legacy, CreatedAtUtc nullable legacy | Audit lệnh tạo; không tự dùng IdUser cũ như creator vì hiện có thể là cashier. New rows bắt buộc qua app |
| Booking.ServiceStartedAtUtc/ServiceEndedAtUtc nullable | Tách clock phục vụ. Check End>=Start cho dữ liệu mới khi đủ hai giá trị |
| BookingCancellation mới: Booking FK Restrict, actor FK, UTC time, reason, CommandId unique | Lịch sử đúng Booking, không giả gắn latest Order. Có thể thêm command key nullable vào order cancellation hoặc command log nhỏ dùng chung sau đánh giá kỹ thuật ở B |

**ParentOrderId không bắt buộc**: XN là hóa đơn độc lập cùng Booking, không yêu cầu phả hệ. Đề xuất bỏ khỏi MVP. Nếu cần trace nguồn tạo sau này: nullable self FK Restrict và index, validate cùng Booking/nguồn paid, không backfill theo min/latest. Không dùng parent để cấp quyền hoặc tính tiền.

Không đề xuất filtered index chỉ `[PaymentTime] IS NULL`: sẽ tính cả Voided/legacy bất thường. Không unique `(BookingId, Status)` vì cấm nhiều Paid và Status hiện tại không phân loại đúng. Không filter chỉ “Draft” rồi bỏ sót “Unpaid/NeedsReview”. FinancialState mới tránh các lỗi đó, nhưng **legacy null là lỗ hổng nếu writer coi như không có nghĩa vụ**: Booking có null/unknown phải bị chặn create/finish cho tới phân loại có chứng cứ trên clone/quy trình duyệt. Tất cả writer cũ phải được nâng cấp trước bật feature/index, không chạy hỗn hợp phiên bản bỏ FinancialState.

Cash/bank receipt hoặc command log là phương án kỹ thuật cần đánh giá ở B theo dữ liệu hiện có; không mặc định đã được phê duyệt thêm nghiệp vụ cashflow mới. Refund ledger không triển khai trong MVP theo S06. Không suy thực thu từ Notes hoặc coi danh sách4 cột BO-02.1 là đủ cho mọi cơ chế mới.

### 10.3 Transaction, khóa và deadlock

ĐX protocol business writer thống nhất: **Booking U → Orders theo Id tăng → đọc/ghi payment của các Order đã khóa → Card U**. Khóa bằng PK, fresh state sau khóa, Serializable cho create/finish/void và các writer bảo toàn aggregate; unique index là bảo vệ bổ sung cho slot. Edit/Confirm/Settle/Apply cũng phải lấy Booking gate trước Order để không đảo với Finish/CheckIn. Một Booking chỉ có một draft không thay cho range/parent lock.

**Ngoại lệ có chủ đích cho receipt transaction**: giữ receipt hiện tại Order-first/Order-only rồi payment, commit; không lấy Booking/Card trong khi đang giữ Order. Apply là transaction mới Booking→Order→Card. Receipt không đòi Booking còn active để lưu bằng chứng; trước Finish thấy Pending thì đã chặn, nếu receipt thắng Order lock thì Finish đọc được receipt mới và chặn. Finish giữ tất cả Order U ngăn receipt đổi trạng thái trong khoảng kiểm/commit; creator/payment-request insert cùng Booking gate ngăn phantom Order/request. Không giữ Order rồi chờ Booking ở catch/mark-review hoặc RecordCreationResult; những đường Order-only phải kết thúc mà không đi tiếp vào business tx đang dùng lock cũ.

Protocol này là **đề xuất cần test**, không chứng minh deadlock-free. Không triển khai nửa Booking-first/nửa Order-first cũ rồi bật feature. Reconcile network ngoài transaction; sau response reload/payment identity lại dưới khóa. Không giữ Card rồi quay lại Booking/Order; check membership standalone callers/enrollment tham gia cùng yêu cầu order-context. Finish không cần ghi điểm, không lấy Card vô cớ. AssignTable phải khóa Booking và bàn liên quan theo thứ tự ID thống nhất, recheck availability; các đường table assignment khác cùng protocol. Không tự sửa policy chuyển bàn.

Retry SQL1205/1222 chỉ sau rollback xác định, context mới, bounded, với intent idempotent. Không retry toàn action có network/receipt commit. AddMenuItem chưa có command key: double-submit thêm dòng không được coi idempotent chỉ vì có Booking key. Dùng CreationRequestId cho create không tự giải quyết cash/void/finish command idempotency.

## 11. UI, API, báo cáo và phạm vi file

### Contract và navigation đề xuất

| Luồng | Contract/hiển thị |
| --- | --- |
| GET BookingDetails/BookingOrders | Booking/customer/table/clock + Orders[]; chỉ đọc; không tự tạo/chọn latest |
| GET CurrentOrder/Invoice | OrderId bắt buộc ở caller mới; optional BookingId phải khớp; invoice chỉ detail của Order đó |
| POST CreateAdditionalOrder | BookingId + persisted creation key; route nội bộ nhân viên |
| POST Add/Update/Remove | OrderId; DetailId phải thuộc Order; không implicit create B |
| POST SettleOrder | OrderId/BookingId + method/tender/command; không trả bàn |
| POST FinishBooking | BookingId + command; trả danh sách blocker theo Order nếu chưa đủ |
| POST CancelOrder/CancelBooking | Target rõ, reason/command; không latest cancellation |
| Legacy adapters |0/1 như policy tương thích được duyệt, >1 GET chuyển trang danh sách hoặc409, POST409; không auto chọn Open/latest chỉ vì hiện có một draft |

Tạo service nhỏ cho lifecycle/creation/finish/cancel và guard per-Order trong cấu trúc MVC hiện có, không repository/payment engine thay thế. Chưa chốt tên class là API bắt buộc.

### Tiền và báo cáo

Giữ mỗi Order: D=sum stored Amount, H=TotalAmount phải khớp D khi tài chính mới; G=sum OriginalPrice snapshots; R=giảm điểm; P=H−R. Snapshot missing là unknown, không fallback catalog/zero. Booking totals dùng nullable long và count unknown/cảnh báo; không chỉ sum các Order đủ dữ liệu rồi gắn nhãn “tổng đầy đủ”. Voided goods hiển thị riêng, không tự lẫn vào nghĩa vụ còn thu.

Các chỉ tiêu refund dưới đây chỉ mô tả ranh giới với nghiệp vụ ngoài MVP, không yêu cầu xây luồng refund trong A–H. Tách tổng hàng trước điểm, khuyến mãi G−H khi biết, preview điểm, giảm điểm đã Use, tổng net hóa đơn, số đã ghi nhận paid, receipt chờ Apply, còn cần thanh toán, refund requested và refund confirmed. Pending không phải đã nhận tiền; NeedsReview có receipt thì không yêu cầu trả lần hai. Receipt dedup PartnerCode/TransId, không cộng lại Succeeded receipt vào net paid đã tính. Hoàn toàn bằng điểm có paid nhưng tiền gateway0.

Ví dụ: A H100.000, Use50.000, MoMo50.000 đã settle; B H80.000 chưa trả → hàng180.000, điểm Used50.000, tiền có receipt50.000, B cần80.000. Nếu B receipt80.000 NeedsReview → receipt tổng130.000, chờ Apply80.000, không gọi thêm80.000 là khoản cần thu lại. Không gọi180.000 là thực thu tiền mặt.

Dashboard hiện **doanh thu món trước điểm**, lọc OrderDate và Booking status!=3, cost theo catalog hiện tại (HomeController:38–116). Giữ định nghĩa hiện tại khi feature chưa có quyết định báo cáo mới; mỗi Order tính đúng một lần, Booking count riêng, preaggregate detail/payment/history theo OrderId trước join. Không sum header sau join nhiều detail/receipts. Nêu rõ fallback H<=0 sang detail hiện có và unknown là giới hạn báo cáo lịch sử, không dùng để settle/repair. Thực thu cash/bank từ header/Notes chưa có bằng chứng ngân hàng độc lập; refund không trừ doanh thu bằng cách đổi Booking.status3. Chỉ thêm báo cáo cashflow/refund sau duyệt định nghĩa, nguồn receipt và mốc thời gian.

### File cần đổi khi triển khai, chưa đổi lần này

- Models/tblBooking.cs, tblOrder.cs, KDContext.cs và migration/designer/snapshot mới sau duyệt; cancellation model/mapping và audit mới; branch assignments bắt buộc khảo sát/thiết kế theo S04; receipt structure vẫn là đánh giá kỹ thuật.
- Areas/Admin/Controllers/BookingsController.cs: Create, CheckIn, Complete→Settle/Finish, Cancel split, Add/Update, Details/CurrentOrder/Invoice/history; AssignTable chỉ thêm transaction coordination, không đổi bàn lịch sử.
- Areas/Admin/Controllers/BookController.cs: danh sách Booking/Order, WalkIn initial metadata; Controllers/CartController.cs: PlaceOrder initial metadata và Booking gate cho Confirm; không mở public additional create.
- Services/OrderItemEditGuard.cs, PaymentTransaction.cs: per-Order + protocol; MomoSettlementService.cs: booking-aware Apply và FinancialState atomic, giữ receipt protocol; MembershipService chỉ integration lock/consistency/hardening cần thiết, không rates.
- Services/BookingOrderIdentity.cs, OrderAccess.cs, OrderMoneyDisplay.cs, Utilities/OrderSummaryHelper.cs: explicit Order vs Booking aggregate; không cấp guest grant B tự động. Authenticated owner của Booking hiện có thể truy cập Order mới cùng Booking qua OrderAccess; phải test rõ, không tự sửa Customer liên kết. Theo S07, owner đăng nhập được xem mọi Order thuộc Booking mình; guest chỉ xem qua grant rõ ràng. Khảo sát phát hành/thu hồi/scope grant, không suy thêm quyền tạo hoặc thanh toán từ quyền xem.
- ViewModels/BookingManagementViewModel.cs, DTO Orders[]/aggregate; Views Bookings/Index,Details,CurrentOrder,Invoice,History; Book/Index,History; Shared/_OrderMoneySummary và Cart/Checkout khi cần ngữ cảnh; mọi JS/form/link gửi đúng OrderId và token.
- HomeController/AdminDashboardViewModel/View, MomoPaymentsController/View, CustomerController/AccountController history: rà scope/nhãn/count/navigation; không tự đổi doanh thu/permissions.
- Security/permission definitions và User-branch assignment theo S04 sau khảo sát ở A; Program đăng ký service DI; Tests/PaymentChecks giữ baseline và thêm suite Multi-Order.

## 12. Migration, kiểm thử dự kiến và thứ tự triển khai

### Migration/legacy — kế hoạch, chưa tạo

1. Read-only preflight trên clone có phép: schema/index/trigger thực; Booking0/1/n, nhiều Open, null/unknown/mapping Customer, receipt terminal mâu thuẫn, missing snapshots, cancellation orphan, duplicate history/key. Không đọc secret vào báo cáo.
2. Add nullable columns/audit additive đã duyệt, feature tắt. Đối chiếu ExcludeFromMigrations và migrations cũ trước generation; không scaffold drop/create bảng legacy vô tình.
3. Phân loại legacy theo chứng cứ trong quy trình riêng: không đổi tiền/IDs/PaymentTime/history; không tự suy void từ inactive hoặc paid từ Status1. Booking chưa phân loại bị quarantine cho create/finish; reader vẫn đọc rõ unknown. Không tự backfill snapshot/clock/parent. Nếu cần projection metadata state từ chứng cứ phải có script được duyệt, log và clone tests, không là tác vụ hiện tại.
4. Deploy mọi writer hiểu state/key, kiểm slot; xử lý duplicates bằng quy trình duyệt, không xóa Order. Tạo/validate unique indexes khi preflight đạt; new rows không thể lách bằng FinancialState null. Gate kiểm unknown vẫn bắt buộc dù index filtered bỏ legacy null.
5. Bật theo branch/cohort sau nghiệm thu; backup và rollback drill. Sau có multi data, không rollback app về single-order/latest; tắt create mới, dùng reader/receipt handler hiểu multi, forward-fix. Down mất key/clock/audit/state có thể mất idempotency/ý nghĩa, không mặc định an toàn và không xóa Order B để rollback.

### Ma trận test cần thực hiện — chưa chạy

| Nhóm | Kịch bản / chứng cứ bắt buộc |
| --- | --- |
| Identity/auth | OrderA/B cùng Booking và OrderC khách khác; đổi BookingId/OrderId/DetailId;0/1/n adapters; User inactive, Staff khác branch, permission denied, guest/session/logout, token thiếu/sai; HTTP thật + scalar snapshots |
| Create/slot | Same key double-click/restart/retry sau paid/void trả ID cũ; different key conflict; key payload khác; hai request/context/instance; DB unique thật; receipt/unknown vẫn giữ slot; rollback save/commit không Order mồ côi |
| Writers ban đầu | PlaceOrder/WalkIn/CheckIn/Add-first không bypass slot/key; create vs CheckIn; draft rỗng không auto-paid; no GET write |
| Món/tiền | Chỉ B thay đổi; A paid frozen; D=H/G, sale0 rule, snapshot NULL/0, overflow header int và aggregate long/unknown; fault-save rollback; Pending/received/review locks |
| Settle | A paid không đóng Booking, B mở; cash/points/MoMo từng Order; tender replay không đổi time/method; invalid invariant từ chối; chỉ một Use/Earn |
| Receipt | A duplicate sau khi B tạo/paid, khác TransId/amount/request; out-of-order; callback giữa receipt/Apply; card thiếu điểm giữ review; hạ tầng lỗi giữ receipt; mâu thuẫn terminal không force state hoặc tác động B |
| Finish | Paid-open được kết thúc; bất kỳ Open/empty/Pending/review/unknown chặn; all Void policy; Booking0 policy; all Orders khóa/query; paid legacy thiếu G giữ exception phục vụ; no table/time rewrite khi replay |
| Races SQL | Create vs Finish/Cancel; Apply vs Finish/void; Cash vs IPN; edit vs request; shared Card hai Booking; Assign vs Finish và table allocation; lock barrier trên SQL command thật, deadlock1205/timeout1222 và retry ghi rõ |
| Cancel/refund | Mọi dòng bảng quyết định đã duyệt; đúng FK target; no latest; audit/key replay; paid không void; receipt không mất; không giả reversal/refund; cashflow không biến mất do status Booking |
| Loyalty | A commit Earn rồi B dùng được; A chưa Apply không dùng điểm tương lai; Use/Earn per-order, làm tròn không cộng Booking; shared-card và Points overflow; history gốc không sửa |
| UI/report | Booking list tách invoice list; A/B links đúng, long sums/unknown, preview≠Use, paid≠cash, receipt≠thu lại; dedup receipt; doanh thu không nhân dòng, Booking count riêng; filter ngày/hủy/cost theo định nghĩa được duyệt |
| Migration | SQL clone Up/Down trước/sau feature data, duplicate Open/history, nullable legacy, real FK/index/check, excluded cancellation, backup/restore/rollback-reader; không chạy nhà hàng |

HTTP SQLite chứng minh routing/filter/render và assertions, không chứng minh SQL locks. SQL LocalDB/staging isolated phải dùng nhiều context/connection, barrier và snapshot Booking/Order/detail/table/card/history/payment/audit, không chỉ status code. Fake gateway chỉ loopback/mock; không gọi MoMo thật. Giữ regression BO-01/02/03/02.3/02.3.1/MoMo/Logout/Seeder/Menu* và CheckIn; cập nhật expectation **chỉ** khi có thay đổi policy đã duyệt, không để “test xanh” bằng bỏ guard.

### Kế hoạch triển khai A–H theo phụ thuộc

Xem [kế hoạch A–H chi tiết](bo-02-4-implementation-plan.md). Đây là kế hoạch chưa thực hiện code.

| Giai đoạn | Mục tiêu | Phụ thuộc |
| --- | --- | --- |
| A | Khảo sát legacy, nhân viên/quyền/branch, nguồn chế biến và clock | P01–P12/S01–S07 đã chốt |
| B | Persistence/state/key/audit, branch mapping, clock/legacy compatibility | A |
| C | Lock/transaction, Open slot, kiểm soát mọi creator | A+B; feature tắt |
| D | Tách SettleOrder và FinishBooking; receipt/loyalty atomic | C và contract B |
| E | Void theo S02, CancelBooking chỉ trước Serving, audit đúng target | C+D; nguồn chế biến xác minh ở A/B |
| F | Create bổ sung Serving-only, đúng branch/key, tối đa một Open | C+D+E |
| G | UI/Booking history/invoices/report, clock và quyền xem S07 | D+E+F |
| H | Tích hợp/concurrency/fault/legacy/rollback trên dữ liệu thử nghiệm | A–G |

## 13. Khảo sát kỹ thuật còn lại và kết luận sau phê duyệt

**Toàn bộ P01–P12 và S01–S07 đã chốt. Không còn7 nhóm “chờ duyệt nghiệp vụ” của bản trước.** Những việc còn lại là thiết kế/xác minh để thực thi:

1. User–Branch entity/index/FK, cấp/thu hồi assignment và enforcement ở MVC/service/query. Phải kiểm branch; không fallback Staff global, không suy scope từ branch client gửi hoặc chỉ từ role.
2. Nguồn trạng thái chế biến và điều kiện Void có món: writer, freshness, kiểm tra atomic và bằng chứng audit. Không bịa trạng thái “chưa chế biến” khi không có dữ liệu.
3. FinancialState/Open slot, CreationRequestId và command audit: kiểu cột, SQL constraints/index, replay, rollout mọi writer, legacy null; ParentOrderId không bắt buộc cho hóa đơn độc lập, vẫn là lựa chọn kỹ thuật.
4. Clock Booking: timestamp/timezone, nullable legacy và reader; không đồng hồ riêng cho Order bổ sung, không sửa giờ lịch sử.
5. Đối soát legacy/unknown/sai tiền: taxonomy blocker, chứng cứ, audit và hướng dẫn xử lý. MVP không thêm refund/reversal và không auto-repair.
6. Guest grant rõ ràng theo target: phát hành/thu hồi/session; owner đăng nhập xem mọi Order thuộc Booking mình. Quyền xem không tự mở rộng thành quyền tạo hoặc trả tiền.
7. Protocol Booking/Order/receipt/Card/table, query plan, fault/retry và schema drift: cần xác minh trên môi trường thử nghiệm, không coi sơ đồ là bằng chứng đã chạy.
8. Nguồn cash evidence và aggregate nullable: giữ định nghĩa báo cáo hiện có, chống đếm trùng; không tự thêm nghiệp vụ cashflow/refund.

Nếu thiếu nguồn dữ liệu hoặc phát hiện mâu thuẫn, ghi thành vấn đề kỹ thuật và chặn thao tác chưa chứng minh điều kiện; không tự đặt chính sách thay thế. Không biến chi tiết storage chưa chọn thành câu hỏi mở lại Serving-only/branch/clock/Void/refund/ownership đã chốt.

**Kết luận:** đủ cơ sở chính sách để lập và bắt đầu các nhiệm vụ A–H khi được giao riêng. Bước tiếp theo đề xuất: **BO-02.4-A — khảo sát legacy và thiết kế quyền nhân viên theo chi nhánh, kèm nguồn chế biến/clock**. Chưa có bằng chứng Multi-Order đã triển khai, kiểm thử hay sẵn sàng bật; các gate kỹ thuật/nghiệm thu vẫn phải hoàn thành.

Bản cập nhật này chỉ sửa tài liệu:0 source/test/config thay đổi,0 build/test,0 migration,0 database/API access. Kết quả530 HTTP/41 offline BO-02.3.1 là bằng chứng lịch sử, không phải test mới hoặc nghiệm thu Multi-Order. Giữ bốn sequence diagram; state Booking đã bỏ Serving→Cancelled theo S03. Các audit cũ giữ nguyên để bảo toàn lịch sử, bản XN này là tham chiếu hiện hành.

Git baseline có62 tracked dirty files và nhiều untracked, stat7857 insertions/746 deletions toàn workspace; không phải diff riêng của cập nhật tài liệu. Đã đối chiếu SHA-256 tổng hợp source/views/test/project/script trong các thư mục nghiệp vụ và Tests/PaymentChecks (loại output build/runtime): khớp trước/sau; Git status/stat giữ nguyên vì docs đã là thư mục untracked. Không reset/checkout/clean/commit hoặc sửa file build. Kiểm tra cấu trúc tài liệu đạt19 dòng chính sách,8 giai đoạn đủ7 trường yêu cầu,4 sequence diagram, không còn transition Serving→Cancelled và không có trailing whitespace. Đây là kiểm tra tài liệu, không phải build/test tính năng.
