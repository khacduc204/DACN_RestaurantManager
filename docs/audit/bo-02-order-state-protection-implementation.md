# BO-02 — Bảo vệ chi tiết đơn theo trạng thái

Ngày: **17/11/2026**, Asia/Bangkok. Áp dụng trên working tree hiện có sau BO-01 và phân tích BO-02/BO-03.

## 1. Kết quả và phạm vi

Đã triển khai guard phía server cho AddMenuItem, UpdateOrderItem và Remove trên đơn hiện có; bổ sung kiểm tra trong transaction/khóa SQL, phản hồi JSON và trạng thái khóa chỉnh món trên CurrentOrder. Đã kiểm thử thực tế HTTP/MVC và SQL Server LocalDB.

**Không triển khai tạo đơn phát sinh.** Model cho phép nhiều Order/Booking nhưng các caller hiện tại chưa chọn Order thống nhất; bật chức năng này sẽ ảnh hưởng Invoice, CurrentOrder, CompleteOrder và vòng đời Bookcing. Đây là phần được hoãn theo điều kiện ở mục 4 của yêu cầu, không phải tính năng đã hoàn thành. Đề xuất kỹ thuật ở mục 7 cần chủ dự án duyệt trong nhiệm vụ riêng.

Không triển khai BO-03: không đồng bộ header, không đổi cách tính/lưu OriginalAmount, không sửa invoice/revenue, loyalty hoặc callback contract. Ghi nhận quyết định **OriginalAmount là tổng giá gốc trước khuyến mãi**, nhưng code BO-03 hiện vẫn chưa thực hiện đúng định nghĩa mới này.

Đã đọc AGENTS.md (rỗng), bốn Skill aspnet-core-mvc, efcore-sqlserver, restaurant-domain, code-review-testing; đọc audit Booking–Order–CheckIn, phân tích BO-02/BO-03 và kết quả BO-01. Không sử dụng database nhà hàng, không chạy startup/Seeder production, không gọi MoMo thật, không cài package, không tạo/chạy migration hoặc thay schema.

## 2. Nguyên nhân và file thay đổi

Lỗi P1 trước sửa: Add/Update/Remove chỉ kiểm đầu vào và tổng tiền, không ràng buộc với PaymentTime/TimeOut/Booking/receipt. Serializable cũ không thay cho state guard hoặc giao thức khóa chung với thanh toán.

| File | Thay đổi BO-02 |
| --- | --- |
| `Services/OrderItemEditGuard.cs` — mới | Lease transaction; khóa/tải trạng thái; guard fail-closed; kiểm tra đọc cho UI |
| `Areas/Admin/Controllers/BookingsController.cs` | AddMenuItem và UpdateOrderItem dùng lease tới commit; bắt lỗi trạng thái/khóa; CurrentOrder dựng CanEditItems và lý do |
| `ViewModels/BookingManagementViewModel.cs` | Thêm CanEditItems, ItemEditBlockedReason; không đổi mapped entity |
| `Areas/Admin/Views/Bookings/CurrentOrder.cshtml` | Thông báo khóa, disable nút/field thêm-sửa-xóa; không khóa chuyển bàn hoặc CompleteOrder theo PaymentTime |
| `Tests/PaymentChecks/OrderStateChecks.cs` — mới | Ma trận HTTP, preservation, prepaid completion/transfer; SQL lock barriers và conflict |
| `Tests/PaymentChecks/WebChecks.cs` | Gắn suite HTTP mới sau các suite cũ |
| `Tests/PaymentChecks/Program.cs` | Thêm chế độ --orderstate; lỗi suite mới in exception và exit 1 để script vẫn dọn instance |
| `Tests/PaymentChecks/SqlServerChecks.cs` | Dispatch suite mới trên database cô lập |
| `Tests/PaymentChecks/Run-SqlServerChecks.ps1` | Thêm switch -OrderState, giữ các mode cũ |
| Báo cáo này | Kết quả và giới hạn |

Điểm review: Guard.OpenAsync dòng16; Booking NOWAIT dòng40; BlockReasonAsync dòng55; BookingsController:507/602 sử dụng guard, 580/662 phản hồi conflict, 1246–1254 model UI; ViewModel:63–64; Razor:61 trở đi. Số dòng tính ở bản cuối đợt này.

Đã tìm toàn bộ điểm ghi detail: PlaceOrder tạo detail cho **Order mới** trong transaction BO-01; AddMenuItem thêm detail cho đơn Admin; UpdateOrderItem sửa hoặc Remove. Không tìm thấy writer production khác. PlaceOrder không chỉnh Order cũ nên giữ nguyên; không thêm guard cho giỏ Session hoặc thay nghiệp vụ tạo đơn mới.

## 3. Chính sách đã thực thi

| Trạng thái | Add / Update / Remove |
| --- | --- |
| Unpaid, open, Booking active/status1 hoặc2, không MoMo outstanding | Cho phép nếu BO-01 validation và liên kết dữ liệu hợp lệ |
| Pending | Từ chối |
| PaymentReceived | Từ chối; không coi receipt là đơn đã hoàn tất |
| NeedsReview | Từ chối |
| Paid + Open | Từ chối chỉnh đơn cũ; thông báo phần gọi thêm cần đơn phát sinh riêng |
| Paid + Closed | Từ chối |
| Unpaid + TimeOut | Từ chối |
| Booking inactive/status3,4 hoặc status null/khác1,2 | Từ chối |
| Unknown payment state / Succeeded nhưng Order chưa paid | Từ chối an toàn |
| Nhiều Order cùng Booking / liên kết customer không khớp / Order mất Booking | Từ chối an toàn |
| Order.Status ngoài null/1 hoặc trường tiền/điểm âm, redeem lớn hơn header | Từ chối an toàn |
| Chỉ có các giao dịch Failed, đơn vẫn unpaid/open/hợp lệ | Cho phép lại |

`Order.Status` không được dùng như bằng chứng đã/chưa thanh toán. null và1 là hai giá trị quan sát được ở các đường tạo hiện tại (CheckIn/Admin và PlaceOrder/WalkIn); guard vẫn kiểm PaymentTime, TimeOut, Booking và ledger riêng. Các giá trị chưa xác định bị chặn. Không áp dụng giả định PaymentTime có nghĩa phục vụ đã kết thúc.

Guard đọc ledger mới dưới transaction. Mọi state khác Failed đều chặn khi Order chưa paid: ba state outstanding bắt buộc, unknown state, và Succeeded nhưng thiếu PaymentTime là dữ liệu không nhất quán. Nếu nhiều giao dịch, chỉ một outstanding cũng chặn; một Failed không mở khóa khi còn receipt/request khác. Kho MoMo chưa tồn tại vẫn giữ fallback hiện có cho nghiệp vụ tại nhà hàng; lỗi truy vấn kho/DB không được coi là đã kiểm tra thành công mà trả lỗi, không ghi detail.

Không có thao tác đổi state MoMo để mở khóa, không xóa receipt hoặc PaymentTime. Đối soát hiện có tiếp tục quyết định giao dịch Failed hay Succeeded/NeedsReview. Nếu đối soát thành Succeeded, đơn paid vẫn bị khóa chỉnh món.

Phản hồi: state conflict **409**, JSON `success=false` kèm thông báo. Xung đột khóa/lỗi đọc transaction trả **503** JSON, không tự retry thao tác Add. Validation lượng/tiền và xử lý lỗi lưu hiện có tiếp tục giữ contract BO-01. Role AdminManagerStaff, permission BookingManagement, HttpPost và ValidateAntiForgeryToken giữ nguyên.

## 4. Transaction và cạnh tranh

### Order đã tồn tại

1. Query mapping ID trước transaction để xác định mục tiêu, không giữ shared detail/Order lock khi bắt đầu chờ Order U. Mapping này không cấp quyền chỉnh sửa.
2. Mở transaction Serializable qua PaymentTransaction.BeginAsync.
3. Lấy Order `UPDLOCK,HOLDLOCK` giống ConfirmPayment, CompleteOrder và settlement.
4. Tải mới Booking/Order bằng AsNoTracking, xác nhận cardinality/mapping, kiểm trạng thái/ledger trong transaction.
5. Chỉ sau đó đọc/ghi detail; SaveChanges và commit dưới cùng lease. Guard không dùng entity đang cache trong ChangeTracker làm nguồn trạng thái.

Update/Remove đối chiếu lại detail.IdOrder với Order đã khóa trước khi ghi. Đơn không xác định được duy nhất bị từ chối thay vì sửa Order đầu tiên tùy ý.

### Booking chưa có Order

Khóa Booking `UPDLOCK,HOLDLOCK`, cùng khóa tạo đơn của CheckIn; kiểm lại chưa có Order trước khi tạo. Nếu trong lúc chờ đã có Order được tạo thì trả409 yêu cầu tải lại, không chuyển sang chờ Order khi đang giữ Booking U. Transaction giữ cả lần tạo Order và lưu detail như BO-01.

### Thứ tự khóa Booking/Order

Thanh toán dùng Order trước; CheckIn dùng Booking trước. Vì vậy truy vấn Booking của guard dùng `HOLDLOCK,NOWAIT`: nếu bên khác đã giữ Booking X thì edit không chờ theo thứ tự ngược Order→Booking mà rollback/trả503. Nếu lấy được shared Booking lock, lock được giữ tới cuối transaction để trạng thái Booking không đổi giữa check và ghi detail. CheckIn, Cancel, AssignTable không bị sửa trong nhiệm vụ này.

Không có mutex trong memory hoặc cơ chế chỉ dựa vào AnyAsync. Những khóa này hoạt động ở SQL Server trên các connection khác nhau; SQLite HTTP không được dùng làm bằng chứng concurrency.

**Kết quả giới hạn:** 12 interleaving Order có barrier (4 mode × Add/Update/Remove), 2 interleaving tạo Order/CheckIn, 1 kiểm tra Booking X/NOWAIT đều đạt. Khi thanh toán/IPN thắng khóa, edit chờ rồi bị từ chối; khi edit thắng, nó commit trước thanh toán và thu ngân đọc detail mới. Không có trường hợp edit vượt trạng thái khóa trong các test đó. Không khẳng định toàn ứng dụng không bao giờ deadlock hoặc đã có stress test.

## 5. Giao diện, CompleteOrder và chuyển bàn

CurrentOrder GET vẫn chỉ đọc. CanEditItems là advisory cho giao diện; POST luôn kiểm tra lại trong transaction. Trang hiển thị lý do và disable controls thêm/sửa/xóa cùng form thêm món. Bố cục/CSS hiện tại được giữ; không thêm luồng JS hoặc nút tạo đơn phát sinh.

Không disable cả trang vì PaymentTime. Paid-open vẫn có nút chuyển bàn và luồng CompleteOrder hiện tại. HTTP test xác nhận:

- AssignTable đổi Booking/table, giữ Order.IdTable theo hành vi cũ; không tự đồng bộ Booking/Order ngoài phạm vi.
- Paid-open CompleteOrder với AmountGiven=0 vẫn thành công khi header/detail khớp và không outstanding.
- Giữ PaymentTime, PaymentMethod, RedeemAmount, PointsRedeemed, PointsEarned, card/history, detail và ledger.
- Complete lặp trên đơn đóng không mở lại đơn hoặc ghi lại timestamp.

Không chỉnh nội dung/formula hóa đơn, nhãn thực thu, tỷ lệ điểm hoặc callback. Các vấn đề UX thu ngân trả trước đã ghi trong audit trước không được refactor trong nhiệm vụ này.

## 6. Test đã chạy thực tế

Các con số dưới là số assertion/check in PASS của executable PaymentChecks, không giả định là xUnit test case độc lập. Kết quả ở bản cuối; các lần thử lỗi ban đầu được ghi ở cuối mục này.

| Nhóm | Pass | Fail cuối | Skip trong suite | Môi trường/phạm vi |
| --- | ---: | ---: | ---: | --- |
| BO-02 HTTP | 71 | 0 | 0 | Production MVC/action/Razor/filter, SQLite cô lập |
| BO-02 SQL | 48 | 0 | 0 | SQL Server LocalDB, connection/context độc lập, barrier trên lệnh SQL thật |
| Offline payment/Membership/ownership/cashier | 39 | 0 | 0 | Bao gồm replay, điểm một phần/toàn phần, receipt recovery |
| HTTP payment | 12 | 0 | 0 | MVC/filter/token, fake gateway |
| HTTP Logout | 24 | 0 | 0 | Production Login/Logout/session lifecycle |
| HTTP CurrentOrder/CheckIn | 29 | 0 | 0 | Read-only GET, POST/token/permission/prepaid |
| HTTP MenuItem | 56 | 0 | 0 | Các checks hiện có |
| HTTP Menu | 60 | 0 | 0 | Các checks hiện có |
| HTTP Slider | 47 | 0 | 0 | Các checks hiện có; ảnh fixture tự dọn |
| HTTP BO-01 | 47 | 0 | 0 | Quantity/overflow/giá snapshot/financial snapshots |
| SQL BO-01 | 14 | 0 | 0 | Cột int thật, rollback lần lưu muộn, snapshot, dashboard |
| SQL payment/Membership hiện có | 4 | 0 | 0 | Callback đồng thời/replay/shared-card |
| Đơn phát sinh — nhóm F | 0 | 0 | Hoãn cả nhóm | Chưa có implementation an toàn, chưa tạo test case để giả vờ pass |

BO-02 HTTP có 17 trạng thái fixture, chạy cả Add/Update/Remove: open và Failed được phép; các state bị khóa/không nhất quán đều trả409 và so snapshot trước/sau. Snapshot gồm Booking, Order, detail, table, card, history và ledger, không chỉ status HTTP. Các trường PaymentTime/method/snapshot/Amount nằm trong so sánh scalar đó. Có kiểm tra rendered controls và preservation khi transfer/complete.

SQL BO-02:

- Thu ngân thắng khóa → Add/Update/Remove chờ rồi từ chối.
- IPN thắng khóa → Add/Update/Remove chờ rồi từ chối; receipt được áp dụng Succeeded.
- ConfirmPayment dùng toàn bộ điểm thắng khóa → Add/Update/Remove bị chặn; đúng một Use history, balance và redemption chính xác.
- Edit thắng khóa → CompleteOrder chờ, sau đó thu/đóng với detail đã commit.
- Add tạo Order thắng Booking lock rồi CheckIn tái sử dụng; CheckIn thắng trước thì Add từ chối tải lại. Không tạo hai Order.
- Booking X đang giữ → Update trả503 trong thời gian kiểm tra, snapshot nghiệp vụ giữ nguyên.

Barrier dựa DbCommandInterceptor báo khi SQL đã lấy được khóa đầu tiên và khi connection thứ hai bắt đầu đòi khóa; không dùng helper giả lập mutex. Có xác nhận transaction thứ hai chưa hoàn tất khi khóa đầu còn giữ. SQL tests gọi controller/service production; authorization và antiforgery được kiểm qua HTTP suite, không suy từ lời gọi controller trực tiếp.

Instance BO-02 bản cuối: `KD_PaymentChecks_dcbdc0aa` (SQL 15.0.4382.1); BO-01: `KD_PaymentChecks_6abf5789`; payment/Membership: `KD_PaymentChecks_95f24151`. Các database đã DROP và instance đã stop/delete bằng fixture/script. Không dùng tên/connection string database nhà hàng.

**Không che giấu các lần lỗi:**

- HTTP lần đầu không chạy được suite BO-02 vì fixture MenuItem thiếu CreatedDate/ModifiedDate, SQLite không có hàm getdate mặc định của SQL Server. Đã đặt ngày trong fixture và chạy lại; không sửa mapping production.
- SQL lần đầu có một assertion thất bại ở cash-first Add: fixture thiếu status4 nên CompleteOrder rollback FK, không phải edit vượt paid. Đã seed đủ bốn status trong DB test, chạy lại tới 48 assertion đạt.
- Một build trung gian lỗi copy DLL (MSB3021/MSB3027) khi tiến trình test lỗi còn giữ file; chuyển sang OutDir cuối riêng và build thành công. Không sửa/xóa bin/obj để làm sạch.
- SQL payment/shared-card hồi quy có **1 lần SQL RETRY** do test hiện có phát hiện SqlException1205 hoặc1222 và phát lại callback bằng context mới. Log hiện tại không phân biệt hai mã nên không khẳng định không có deadlock/timeout. Sau retry, balance và hai receipt được kiểm tra đúng. Không thêm retry production hoặc sửa thuật toán thanh toán.

## 7. Đơn phát sinh: giới hạn và phương án cần duyệt

`tblBooking.tblOrder` là collection, snapshot `tblOrder.IdBooking` có index không unique. Điều này cho phép lưu nhiều Order về mặt quan hệ, **không chứng minh nghiệp vụ hỗ trợ an toàn**:

- Add/Complete/Invoice đang tìm Order bằng IdBooking và FirstOrDefault.
- CurrentOrder dùng Order đầu tiên để xét state, nhưng BuildOrderLookup gom detail của mọi Order cùng Booking.
- Details/History có chỗ chọn latest Order, summary có fallback khác.
- CompleteOrder đóng Booking và trả bàn sau một Order; có thể đóng khi phần phát sinh chưa trả.
- MoMo/điểm có ReferenceId/IdOrder riêng, nhưng UI/route thanh toán phải chọn đúng Order và giữ receipt Order cũ.

Do đó **không tạo Order phát sinh, không thêm migration, không dùng Booking mới giả làm đơn phát sinh**. Hệ thống hiện trả thông báo rõ và giữ nguyên hóa đơn cũ; chức năng gọi thêm sau prepaid bị giới hạn ở đây.

Đề xuất nhiệm vụ riêng: chọn OrderId rõ ràng cho mọi action/route; tách danh sách hóa đơn theo Booking, phần paid chỉ đọc; tạo phần phát sinh riêng có line/snapshot/receipt/điểm độc lập; Invoice theo OrderId; xác định khi nào đóng phục vụ Booking nếu còn Order mở. Rà soát CurrentOrder, Add/Update, CompleteOrder, Invoice, Book.Index/History, summary, checkout và reconciliation trước khi bật. Chưa cần ép unique/cascade hoặc thêm schema chỉ để ghi được nhiều Order; nếu cần quan hệ parent/version mới phải trình thiết kế riêng.

## 8. Build và lệnh chạy lại

SDK thực tế **10.0.103**. Solution có project app `net8.0`; test project build riêng cũng `net8.0`. Tiến trình test thực tế dùng **Microsoft.NETCore.App và Microsoft.AspNetCore.App 8.0.25** từ `.runtime8/dotnet.exe`. Test project giữ RollForward=Major hiện có; bằng chứng runtime là stdout thực tế .NET8.0.25, không suy luận từ target.

| Build | Kết quả |
| --- | --- |
| KD_Restaurant.sln target net8.0 | Đạt, 0 lỗi, 0 cảnh báo |
| Tests/PaymentChecks/PaymentChecks.csproj target net8.0 | Đạt, 0 lỗi, 1 NU1900 |

NU1900 do không lấy được NuGet vulnerability advisory; không kết luận đã kiểm toán an toàn dependency.

```powershell
dotnet build KD_Restaurant.sln --no-restore --framework net8.0 --verbosity quiet -p:OutDir=D:/DACN/KD_Restaurant/KD_Restaurant/Tests/PaymentChecks/.artifacts/bo02-final/
dotnet build Tests/PaymentChecks/PaymentChecks.csproj --no-restore --framework net8.0 --verbosity quiet -p:OutDir=D:/DACN/KD_Restaurant/KD_Restaurant/Tests/PaymentChecks/.artifacts/bo02-final/
& Tests/PaymentChecks/.runtime8/dotnet.exe Tests/PaymentChecks/.artifacts/bo02-final/PaymentChecks.dll
& Tests/PaymentChecks/.runtime8/dotnet.exe Tests/PaymentChecks/.artifacts/bo02-final/PaymentChecks.dll --http
& ./Tests/PaymentChecks/Run-SqlServerChecks.ps1 -OrderState -TestAssembly '.artifacts/bo02-final/PaymentChecks.dll'
& ./Tests/PaymentChecks/Run-SqlServerChecks.ps1 -Money -TestAssembly '.artifacts/bo02-final/PaymentChecks.dll'
& ./Tests/PaymentChecks/Run-SqlServerChecks.ps1 -TestAssembly '.artifacts/bo02-final/PaymentChecks.dll'
```

Log HTTP cuối nằm ở `Tests/PaymentChecks/.artifacts/bo02-final-http.log`. Đã đếm PASS từng nhóm từ log này, tiến trình exit0. Các nhóm nêu trên đã chạy lại trong nhiệm vụ này, không kế thừa kết quả cũ làm bằng chứng.

## 9. BO-03 và các giới hạn còn lại

- Unpaid/open vẫn có thể sửa detail rồi giữ header tổng cũ. BO-02 chặn sửa sau khi request/receipt/paid đã khóa, **không sửa sai lệch xuất hiện trước khi thanh toán**. ConfirmPayment vẫn có thể dùng header cũ; cần BO-03 riêng trước khi khẳng định toàn bộ số tiền thanh toán đúng.
- OriginalAmount hiện chưa là tổng giá gốc trước khuyến mãi theo quyết định mới; chưa bổ sung snapshot giá gốc. Không backfill dữ liệu cũ.
- Invoice/Details/dashboard còn cách trình bày/nguồn tiền khác nhau như audit trước; không thay trong nhiệm vụ này.
- Pending/received/review đang khóa sẽ không tự hết hạn ở guard; phải đối soát theo cơ chế hiện có. Không gọi MoMo thật để chứng minh tích hợp live.
- Đơn phát sinh chưa hỗ trợ; nhóm F hoãn. Không tuyên bố toàn bộ yêu cầu gọi thêm đã hoàn thành.
- Chưa chạy browser tương tác, load/stress kéo dài, mọi query plan/lock escalation hoặc mọi loại lỗi hạ tầng. Các interleaving SQL đã chạy chỉ bao phủ tình huống xác định ở mục6; không khẳng định không thể deadlock ở mọi module.
- ConfirmPayment cạnh tranh được kiểm bằng toàn phần điểm; tạo URL MoMo mới đồng thời với edit chưa có barrier test riêng. IPN/settlement và các state Pending/receipt có test tương ứng; không gọi API thật.
- Không bổ sung idempotency key cho Add khi đơn còn mở: hai request Add hợp lệ tuần tự vẫn là hai lần thêm như trước. Đây không phải bảo vệ trạng thái paid và không được tự đổi contract ngoài phạm vi.
- Không triển khai chính sách Cancel/refund, đồng bộ bàn BO-06, hoặc thay CheckIn; chỉ bảo vệ phía edit và kiểm tra giao điểm khóa.

## 10. Git và kiểm tra thủ công

Đã đọc Git status trước sửa: workspace có 55 tracked file thay đổi và nhiều untracked từ các nhiệm vụ trước. Sau sửa, cùng các file cũ vẫn còn; có thêm `Services/OrderItemEditGuard.cs`, test mới và báo cáo này (Tests/docs đã untracked từ trước). Không reset, checkout, clean, commit hoặc ghi đè các thay đổi cũ.

Đã đọc git diff, git status --short và git diff --stat. Toàn workspace tại kiểm tra cuối: **55 tracked files, 5.380 insertions, 589 deletions**; bao gồm nhiều thay đổi trước và file build, không phải thống kê riêng BO-02; untracked không nằm trong diff stat.

`git diff --check -- Areas Controllers Models Services Utilities ViewModels Views Tests`: đạt. `git diff --check` toàn workspace vẫn lỗi trailing whitespace ở `obj/Debug/net8.0/KD_Restaurant.GeneratedMSBuildEditorConfig.editorconfig:155` đã có trước; không sửa file sinh tự động để làm sạch. Các output build thay đổi theo công cụ, không chỉnh thủ công.

Kiểm tra thủ công trên database thử nghiệm: mở đơn unpaid/open, thêm/sửa/xóa bình thường; chuyển từng fixture sang Pending/received/review/paid/closed rồi gửi lại POST có token hợp lệ, kiểm JSON từ chối và dữ liệu trước/sau. Mở paid-open: controls chỉnh món bị khóa, chuyển bàn vẫn hoạt động; CompleteOrder không thu thêm, giữ time/method/điểm/receipt. Không thực hiện các thử nghiệm sửa dữ liệu hoặc giá trị biên trên database nhà hàng.

## 11. Kết luận nghiệm thu

Phần **bảo vệ thêm/sửa/xóa đơn cũ theo trạng thái** đã triển khai và có bằng chứng HTTP/SQL, cùng các regression nêu trên. Không thay đổi schema, dữ liệu thật hoặc nghiệp vụ thanh toán/điểm/Chuyển bàn/CompleteOrder ngoài phạm vi guard.

Phần **tạo Order phát sinh** dừng ở đánh giá và đề xuất theo ràng buộc đã cho; cần duyệt nhiệm vụ riêng vì các luồng tra cứu/đóng Booking chưa hỗ trợ nhiều Order an toàn. BO-03 còn tồn tại; kết quả này không đủ để tuyên bố toàn bộ thanh toán hoặc ứng dụng production-ready.
