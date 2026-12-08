# Payment Ledger Phase 2 — SQL preflight

Ngày: 01/12/2026. **REVIEW ONLY — chưa đủ điều kiện thực thi DDL trên fixture mới.**

Chỉ đọc entity/configuration, guard SaveChanges, các đoạn xác nhận state liên quan, toàn bộ SQL proposal và báo cáo Phase 1/2. Không kết nối database, không build/test, không DDL/DML; không sửa source, SQL hoặc fixture Phase 1.5. File duy nhất tạo trong lượt này là báo cáo này.

## 1. PASS — điểm đã xác minh

**Phạm vi PASS là đối chiếu tĩnh trên file, không phải xác nhận schema SQL đã triển khai hoặc runtime đã chạy đúng.**

### Kiểu và nullable

`Models/VnpayPayment.cs`, `Models/KDContext.Vnpay.cs` khớp proposal như sau. N=NOT NULL, Y=NULL.

| Bảng | Cột | SQL type / nullable |
| --- | --- | --- |
| tblVnpayPayment | Id, OrderPaymentId | uniqueidentifier / N |
| tblVnpayPayment | IdOrder, CustomerUserId, Amount | int / N |
| tblVnpayPayment | TxnRef | nvarchar(32) / N |
| tblVnpayPayment | TmnCode | nvarchar(8) / N |
| tblVnpayPayment | Environment | nvarchar(10) / N |
| tblVnpayPayment | OrderInfo | nvarchar(255) / N |
| tblVnpayPayment | Currency | char(3) / N |
| tblVnpayPayment | State | tinyint / N |
| tblVnpayPayment | CreatedAtUtc, ExpiresAtUtc | datetime2(7) / N |
| tblVnpayPayment | ConfirmedAtUtc, IpnReceivedAtUtc | datetime2(7) / Y |
| tblVnpayPayment | TransactionNo | nvarchar(20) / Y |
| tblVnpayPayment | ResponseCode, TransactionStatus | char(2) / Y |
| tblVnpayPayment | ReviewReason | nvarchar(100) / Y |
| tblVnpayPayment | RowVersion | rowversion / N |
| tblVnpayIpnEvent | Id, VnpayPaymentId | uniqueidentifier / N |
| tblVnpayIpnEvent | Fingerprint | char(64) / N |
| tblVnpayIpnEvent | AmountMinor | bigint / N |
| tblVnpayIpnEvent | TransactionNo | nvarchar(20) / Y |
| tblVnpayIpnEvent | ResponseCode, TransactionStatus | char(2) / N |
| tblVnpayIpnEvent | ReceivedAtUtc | datetime2(7) / N |
| tblVnpayIpnEvent | Outcome | nvarchar(100) / N |

`datetime2` không ghi precision trong proposal tương ứng mặc định (7), khớp mapping EF hiện tại. Amount là VND nguyên int, AmountMinor là bigint theo đơn vị ×100. CLR nullable reference types được bật trong csproj. GUID do ứng dụng sinh, ValueGeneratedNever; SQL không IDENTITY hoặc DEFAULT sinh GUID. Giá trị khởi tạo CLR như Currency/Environment không phải SQL DEFAULT. RowVersion được SQL sinh và EF cấu hình concurrency token bằng IsRowVersion.

### PK, FK, index và quan hệ

- Hai PK trên Id, đúng entity/configuration.
- FK ghép `(OrderPaymentId, IdOrder)` → `dbo.tblOrderPayment(Id, IdOrder)`, đúng alternate key Phase 1. Không thể ghép receipt của Order khác nếu FK được tạo đúng.
- Unique OrderPaymentId làm quan hệ cơ sở dữ liệu **OrderPayment 1 → 0..1 VnpayPayment**; VnpayPayment bắt buộc có một OrderPayment. Fluent API ghi WithMany nhưng unique index giới hạn tối đa một provider row/receipt ở database; không phải mọi receipt Cash/Bank bắt buộc có provider row. Cách gọi “1-1” trong báo cáo Phase 2 cần hiểu theo giới hạn này.
- `VnpayPayment 1 → 0..n VnpayIpnEvent`; mỗi event bắt buộc tham chiếu một provider row. Event không cần IdOrder riêng vì xác định qua FK provider.
- CustomerUserId tham chiếu `tblUser.IdUser`, CLR int và PK model đúng. Schema tham chiếu trong proposal có điểm cần sửa ở B3.
- Cả ba FK model là DeleteBehavior.NoAction. SQL không ghi ON DELETE thì mặc định NO ACTION; không có CASCADE.
- **7 secondary index** khớp tên, thứ tự cột và unique/filter: 6 trên provider, 1 trên event. Trong đó **4 unique**: OrderPaymentId; TxnRef; `(Environment,TmnCode,TransactionNo)` WHERE TransactionNo IS NOT NULL; `(VnpayPaymentId,Fingerprint)`. Ba nonunique: CustomerUserId, `(IdOrder,State)`, `(OrderPaymentId,IdOrder)`. Không tính hai index hỗ trợ PK vào 7 secondary index.

### Enum và CHECK

- `VnpayState : byte`: Created=0, Pending=1, Succeeded=2, Failed=3, Expired=4, NeedsReview=5; khớp CHECK State IN(0..5).
- **Không nhầm với LedgerStatus**: Confirmed=1, Failed=2, NeedsReview=4, ReceivedUnallocated=5. Hai enum khác nghĩa; relation không tự đồng bộ state ở SQL.
- Bốn CHECK trong proposal trùng nội dung Fluent API: money/currency; state/expiry/environment; success; event AmountMinor>=0. Money, state/expiry/environment và event amount đều dùng cột NOT NULL nên không có lỗ hổng NULL giống success.
- Code `VnpayCallback.Success` dùng ResponseCode=="00" **AND** TransactionStatus=="00"; khớp ý định báo cáo. CHECK success trùng model nhưng chưa cưỡng chế đầy đủ ý định này vì B2.
- Cross-table amount/currency/actor/state consistency do service/reader kiểm tra; FK chỉ đảm bảo định danh, không thể tự chứng minh IPN có chữ ký hoặc settlement hợp lệ. DDL không được mô tả như bằng chứng thanh toán thành công.

### Append-only và transaction

- `Models/KDContext.Vnpay.cs:43`: mọi scalar property event có AfterSaveBehavior.Throw.
- `Models/KDContext.PaymentLedgerProtection.cs:15`: chặn event Modified/Deleted; SaveChanges sync/async trong `KDContext.CostSnapshots.cs` đều gọi guard. VnpayTransitionPaymentId **không** cho bỏ guard event; scope này chỉ cho provider metadata/receipt status được xử lý nội bộ.
- **Append-only được bảo vệ ở EF tracked SaveChanges.** Proposal không có trigger/DENY để chặn SQL UPDATE/DELETE trực tiếp, ExecuteUpdate/Delete hoặc raw SQL bypass tracker. Unique fingerprint chống trùng, NO ACTION ngăn xóa parent khi còn child; chúng không làm event tự bất biến. Báo cáo Phase 1 đã nêu ranh giới source guard/phân quyền SQL; không được tuyên bố database-level append-only. Không đề xuất tự thêm trigger hoặc permission trong lượt này.
- Proposal có SET XACT_ABORT ON, từ chối @@TRANCOUNT<>0; một BEGIN TRANSACTION trong TRY; toàn bộ CREATE TABLE/index và kiểm tra hậu tạo trước COMMIT; CATCH rollback khi XACT_STATE<>0 rồi THROW. **Không GO**, không dynamic SQL, không DROP/ALTER/DML hoặc ghi migration history.
- Đối với lỗi thực thi đi vào CATCH, cấu trúc rollback đúng. Đây chưa phải test rollback trên SQL; lỗi compile/cancel/đứt kết nối không được mặc nhiên coi đã được CATCH xác nhận. Bước chạy sau phải kiểm tra trạng thái kết nối/transaction sau lỗi, không tự retry.
- Hash file SQL đọc được: `715B0DFE392B805A1465BC3CBDCA675E9375A9DF1B5E889D94985B90135C7C39`, khớp báo cáo Phase 2. Kết quả test/build cũ chỉ được tham chiếu từ báo cáo, không chạy lại hoặc dùng thay cho nghiệm thu SQL.

## 2. BLOCKER — cần xử lý trước khi chạy SQL

### B1 — Đích script là fixture Phase 1.5 cũ, không phải fixture mới

`docs/sql/KD_Restaurant_VnpayPhase2_LocalDb_Proposal.sql:5` chỉ cho DB `KD_LedgerPhase1_Test_f6804b8b13ab47b996671509a19a7b26`. Điều này đúng với phạm vi đề xuất cũ trong báo cáo Phase 2 nhưng **không đáp ứng mục tiêu fixture mới, độc lập** của bước hiện tại. Chạy file này trên DB mới sẽ THROW; không được né guard hoặc dùng lại fixture Phase 1.5 để tiến hành.

Cần duyệt tên DB LocalDB mới cụ thể, cách chuẩn bị schema phụ thuộc và một phiên bản script riêng khóa đúng đích đó. Cập nhật thông tin target/hash trong tài liệu triển khai tương ứng; giữ file hiện tại nguyên vẹn trong lượt review này. Chưa có DB mới hoặc quyền tạo DB/schema mới trong nhiệm vụ này.

### B2 — CHECK success cho phép UNKNOWN khi mã kết quả NULL

Vị trí: `Models/KDContext.Vnpay.cs:19` và proposal SQL dòng 44.

Ví dụ logic: State=2, ConfirmedAtUtc/IpnReceivedAtUtc/TransactionNo có giá trị nhưng ResponseCode=NULL, TransactionStatus='00'. Vế success thành UNKNOWN, vế State<>2 là FALSE; toàn CHECK là UNKNOWN. SQL Server CHECK chỉ từ chối FALSE nên hàng này có thể được chấp nhận. Tương tự khi TransactionStatus=NULL hoặc cả hai NULL. Như vậy **model và script khớp nhau nhưng cùng thiếu ràng buộc** so với báo cáo “Succeeded phải có cả hai mã 00”.

Cần sửa đồng bộ Fluent API và script mới: trong nhánh State=2 thêm `ResponseCode IS NOT NULL AND TransactionStatus IS NOT NULL` trước các so sánh bằng '00', hoặc biểu thức tương đương loại UNKNOWN. Giữ hai cột nullable cho Created/Pending nếu đó là contract; không đổi tất cả sang NOT NULL một cách tùy tiện. Không sửa trong lượt này.

### B3 — FK User và pre/postflight chưa chứng minh đúng schema/key

Proposal dòng 15 preflight `dbo.tblUser`, nhưng FK dòng 46 viết `REFERENCES [tblUser]` không chỉ rõ schema. DDL không chứng minh độc lập rằng đối tượng bind là dbo như preflight; model tblUser cũng đang dùng schema mặc định. Cần chỉ rõ schema mong muốn trong bản triển khai mới và đối chiếu mapping/default schema tương ứng, không sửa bảng User.

Preflight chỉ kiểm tra IdUser int NOT NULL, chưa xác minh PK/unique key một cột IdUser. Kiểm tra ledger chỉ dựa tên `AK_tblOrderPayment_Id_IdOrder`, chưa xác minh unique key enabled và thứ tự/cột `(Id uniqueidentifier, IdOrder int)` NOT NULL. SQL sẽ từ chối nhiều trường hợp FK không hợp lệ, nhưng đó không thay cho việc chứng minh prerequisites đúng trước tạo trên fixture mới.

Hậu kiểm hiện chỉ đếm 4 CHECK và 3 FK; chưa đối chiếu đủ 2 PK, 7 index (unique/filter/cột), referenced schema/table/columns, types/nullability và định nghĩa CHECK. Cần bổ sung preflight/hậu kiểm có đối chiếu chính xác theo model trong **bản đề xuất mới**, để COMMIT chỉ sau khi kết quả khớp. Runtime VnpayStore không thay thế kiểm tra trước COMMIT của script.

**Không coi append-only SQL trực tiếp là blocker DDL riêng nếu phạm vi bảo vệ được chốt là EF SaveChanges như source hiện tại.** Nếu yêu cầu là bất biến ở cấp database thì contract hiện tại chưa đáp ứng, cần duyệt giải pháp riêng; không suy diễn đã có trigger/permission bảo vệ.

## 3. Đề xuất SQL test tối thiểu — fixture mới độc lập

Chỉ thực hiện sau khi duyệt fixture mới, script đã sửa và quyền thao tác. Không chạy bất kỳ test nào dưới đây trong lượt review.

| Nhóm | Kiểm tra tối thiểu / kỳ vọng |
| --- | --- |
| Đích và prerequisites | DB mới LocalDB đúng tên, ONLINE, connection riêng @@TRANCOUNT=0. Schema User/OrderPayment/key phụ thuộc được chuẩn bị bằng dữ liệu giả trong DB mới; không query/copy dữ liệu thật, không dùng fixture Phase 1.5. Sai tên DB/instance hoặc thiếu key phải dừng trước CREATE. |
| DDL thành công | Chạy bản được duyệt một lần; đối chiếu tất cả cột/type/nullability, 2 PK, 3 FK NO ACTION, 4 CHECK trusted/enabled, 7 secondary index với 4 unique và đúng filter. |
| Transaction rollback | Trên DB thử mới còn sạch, gây lỗi có kiểm soát sau CREATE bảng/index và ở kiểm tra hậu tạo bằng test harness riêng được duyệt; xác nhận không còn object của lượt DDL, @@TRANCOUNT=0; prerequisites/dữ liệu nền không đổi. Không thêm tự DROP vào script rollback. |
| State/success CHECK | Dữ liệu giả Pending mã NULL hợp lệ; State=2 đủ evidence và cả mã 00 hợp lệ. State=2 với một/hai mã NULL, mã khác 00, thiếu timestamp/transaction number phải bị từ chối. State ngoài 0..5 và expiry<=created bị từ chối. |
| Money/type | Amount<=0, Currency khác VND, AmountMinor<0 bị từ chối; xác nhận bigint lưu minor amount mà không overflow int. Nullable fields và rowversion hoạt động đúng. |
| Quan hệ/unique | FK orphan User/provider/event bị từ chối; receipt khác Order bị FK ghép chặn. Trùng OrderPaymentId, TxnRef, merchant/environment/transaction number hoặc provider/fingerprint bị từ chối. Nhiều TransactionNo=NULL được phép. NO ACTION chặn xóa parent có child. |
| Audit append-only | Qua EF sync và async SaveChanges: UPDATE/DELETE event bị chặn, event mới được thêm; provider scope không bỏ bảo vệ event. Không gọi đây là test SQL-level bất biến nếu chưa có cơ chế SQL được duyệt. |
| Provider/ledger state | Pending provider ↔ Pending ledger; success ↔ Confirmed; failure/expiry ↔ Failed; NeedsReview ↔ held/review. Test service chứng minh cross-table amount/currency/order không khớp không thể trở thành Paid, vì FK/CHECK riêng lẻ không cưỡng chế toàn bộ quan hệ trạng thái. |

Mọi ghi dữ liệu test chỉ trên DB mới và bản ghi giả. Không chạy full regression/96 ledger checks; không cần gọi Sandbox hay mạng provider để kiểm tra các constraint/transaction này.

## 4. Kết luận

**BLOCKED — CHƯA ĐỦ ĐIỀU KIỆN THỰC THI DDL TRÊN FIXTURE MỚI.**

Types/nullability, enum, PK/index và cấu trúc quan hệ phần lớn khớp model; transaction có cấu trúc phù hợp. Tuy nhiên phải xử lý B1–B3, đặc biệt lỗ hổng NULL trong CHECK success và target đang trỏ fixture cũ, rồi review lại bản script mới/hash trước khi cho phép thực thi.

Lượt này chỉ tạo báo cáo. Không sửa file đã review, không kết nối Production hoặc LocalDB, không DDL/DML, không thay fixture Phase 1.5, không chạy test suite/build và không tự thực hiện bước tiếp theo.
