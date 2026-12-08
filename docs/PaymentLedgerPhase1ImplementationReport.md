# Payment Ledger Phase 1 — implementation report

Ngày: 30/11/2026. Phạm vi: source, build và kiểm thử cô lập; không triển khai Production.

## Kiến trúc và phạm vi

Trước đây Order được thanh toán qua Cash/MoMo legacy; tender Cash/ATM TEST có gate và schema demo riêng. Phase 1 bổ sung ledger dùng chung cho các khoản Cash/BankTransfer do nhân viên xác minh. Không chuyển bảng demo thành bảng thu thật, không thay CHECK IsTest=1 và không dùng AtmTest thay VNPAY.

Hai entity mới: `OrderPayment` và `OrderPaymentAdjustment`, mapping `dbo.tblOrderPayment` / `dbo.tblOrderPaymentAdjustment`. Chưa tạo `VnpayPayment`: chưa có provider/metadata contract cần lưu trong Phase 1; enum dự phòng không cho phép nhân viên xác nhận VNPAY.

Receipt có snapshot nghĩa vụ, actor, UTC, idempotency key, rowversion. Khóa ngoại NO ACTION đến Order/User; adjustment dùng FK ghép payment/order để không ghép nhầm Order. Unique request key, payment/revision; CHECK money, method/provider, confirmation, bank evidence và thời hạn adjustment. Receipt tài chính không được ghi đè/xóa qua EF; audit append-only. Các cờ dispute/refund/reconciled/closed dành cho guard, chưa có API xử lý những nghiệp vụ đó.

## Quy tắc tính và settlement

- `P = Max(TotalAmount - PromotionDiscount - RedeemAmount, 0)`; TotalAmount là giá bán đã chốt, không thay bằng OriginalAmount.
- `C` cộng Confirmed; `H` cộng Pending/NeedsReview/ReceivedUnallocated. `Available = P-C-H`. Snapshot sai, trạng thái không hỗ trợ hoặc C+H>P bị từ chối.
- Chỉ nhân viên active, có quyền thao tác và phạm vi chi nhánh phía server mới được xác nhận Cash/BankTransfer. Phải xác nhận đã kiểm tra tiền thực nhận; bank cần evidence. Không có API ngân hàng.
- Transaction Serializable, lock Booking → Order → thẻ khi settlement. Chỉ khi C=P, H=0 và các guard đạt mới gọi core settlement hiện có trong scope ledger nội bộ. Partial không Paid, không tích điểm, không consume quota.
- Tại quầy giữ chính sách hiện có: không mở thêm tiêu điểm; Order có RedeemAmount/PointsRedeemed khác 0 không chuyển sang manual ledger. Luồng đổi điểm online cũ được giữ. Earn tính trên P khi thu đủ, một lần; promotion giữ Reserved khi partial và Redeemed khi full.
- P=0 không tạo receipt 0 hoặc tiền giả. Giữ luồng zero-pay hiện có cho Order legacy, không bổ sung chính sách zero-pay/redemption mới.

## Ledger / legacy và các reader, writer

Bất kỳ ledger row nào, kể cả Failed/Cancelled, chọn ledger mode; không lấy header PaymentMethod/PaymentTime thay cho chứng từ. Header PaymentTime chỉ chứng minh settlement đã áp dụng khi ledger và điểm khớp, không chứng minh đã thu tiền nếu đứng riêng. Order có bất kỳ MoMo attempt nào, kể cả Failed, không được chuyển sang ledger.

Legacy Cash, Cart payment, direct settlement và demo tender bị chặn khi Order có ledger. Scope settlement nội bộ chỉ được mở sau khi aggregate thu đủ; không phải quyền do request client cấp. SaveChanges guard bảo vệ tiền, món, quote, khách và liên kết Order khi đã có ledger. Các nhánh điểm trực tiếp cũng không được áp dụng lại ngoài scope này.

`BookingFinancialEvidence` phân loại ledger trước legacy; `BookingOrderGuards` nhận readiness trung lập. Partial/review chặn FinishBooking, sửa món, mở Additional Order và hủy có nghĩa vụ. Full Paid vẫn mở Additional Order theo luật cũ; khi mọi Order đủ điều kiện thì FinishBooking hoạt động. Self-cancel có ledger phải chuyển xử lý tài chính phù hợp, không áp refund MoMo vào ledger.

`OrderMoneyDisplay` và Invoice hiển thị các khoản thu/audit. `RestaurantStatisticsService` loại ledger Order khỏi legacy projection, tổng hợp doanh thu một dòng/Order; breakdown theo khoản thu và revision phân loại cuối. Không nhân doanh thu hoặc giá vốn theo số receipt. Các header dùng hiển thị danh sách không thay thế verified evidence cho quyết định tài chính.

Schema hoàn toàn chưa có: reader tiếp tục legacy. Schema chỉ có một bảng hoặc sai cấu trúc được kiểm tra: fail closed, không trả rỗng giả. Metadata guard kiểm tra cột, kiểu/nullability/length, key/index và FK/CHECK hiện hữu, enabled/trusted. Guard cần quyền VIEW DEFINITION; không thay thế bước review toàn bộ định nghĩa DDL/FK/CHECK trước một deployment tương lai.

## Adjustment 60 phút

Chỉ Cash ↔ BankTransfer; có quyền adjust, reason/evidence, request key và expected revision. Mốc gốc là ConfirmedAtUtc của khoản thu, inclusive 60 phút, không reset bởi adjustment/replay. Booking Finished không tự khóa adjustment nếu Order chưa đóng tài chính. Pending/review/provider/disputed/refunded/reconciled/closed hoặc Order void/TimeOut bị chặn. Ghi audit mới; không đổi amount, receipt, provider, thời điểm thu hay gọi lại points/promotion/settlement.

## File của Phase 1

Tạo mới:

- `Models/OrderPayment.cs`
- `Models/KDContext.PaymentLedger.cs`
- `Models/KDContext.PaymentLedgerProtection.cs`
- `Options/PaymentLedgerOptions.cs`
- `Services/OrderPaymentService.cs`
- `Services/PaymentLedgerSummary.cs`
- `Services/PaymentLedgerStore.cs`
- `Services/IStatisticsPaymentSchema.cs` — cho phép test SQL translation chỉ rõ schema offline; không đăng ký override trong runtime.
- `Areas/Admin/Controllers/PaymentLedgerController.cs` — endpoint foundation, mặc định tắt; POST AntiForgery, quyền và branch server.
- `Tests/PaymentLedgerPhase1Checks/PaymentLedgerPhase1Checks.csproj`
- `Tests/PaymentLedgerPhase1Checks/Program.cs`
- `Tests/PaymentLedgerPhase1Checks/Fixture.cs`
- `Tests/PaymentLedgerPhase1Checks/LedgerIntegrationChecks.cs`
- `Tests/PaymentLedgerPhase1Checks/LedgerHttpChecks.cs`
- `Tests/PaymentLedgerPhase1Checks/LedgerSchemaChecks.cs`
- `docs/PaymentLedgerPhase1Review.md` và báo cáo này; các log kiểm thử/build đi kèm.

Cập nhật tích hợp:

- `Models/KDContext.cs`, `Models/KDContext.CostSnapshots.cs`
- `Program.cs` — chỉ đăng ký DI/options, không bật tính năng hoặc Worker.
- `Security/PermissionCatalog.cs` — route mapping tới quyền settle/adjust hiện có, không cấp quyền mới cho tài khoản.
- `Services/BookingFinancialEvidence.cs`, `Services/BookingOrderGuards.cs`
- `Services/MomoSettlementService.cs` — guard core settlement; không thay signature/IPN/network adapter.
- `Services/MembershipService.cs`, `Services/PromotionUsageService.cs`, `Services/TenderPaymentService.cs`
- `Services/OrderMoneyDisplay.cs`, `Services/RestaurantStatisticsService.cs`
- `Services/BookingSelfCancellationService.cs`
- `Controllers/CartController.cs`, `Areas/Admin/Controllers/BookingsController.cs`
- `ViewModels/OrderMoneySummaryViewModel.cs`, `Areas/Admin/Views/Bookings/Invoice.cshtml`

Cập nhật fixture hồi quy, không bỏ assertion:

- `Tests/BookingRefactorChecks/BookingDomainChecks.cs`: đăng ký service tự hủy và TempData/ViewData mà controller hiện tại cần.
- `Tests/PromotionCoreChecks/PromotionIntegrationChecks.cs`: đăng ký service/options tự hủy trong HTTP test host.
- `Tests/StatisticsChecks/Program.cs`: schema override offline cho SQL translation, tránh kết nối `statistics.invalid`.
- `Tests/BookingWorkflowChecks/Program.cs`: chế độ `--ledger-regression` chọn đúng tiền tố LocalDB được duyệt.

Workspace đã có nhiều thay đổi từ nhiệm vụ trước. Danh sách trên chỉ mô tả phần Phase 1; không quy toàn bộ git diff, appsettings, docs cũ hoặc binary cũ cho nhiệm vụ này.

## Build và kiểm thử thực hiện

Build solution:

```text
dotnet build KD_Restaurant.sln -c Release --no-restore -p:OutputPath=bin/PaymentLedgerPhase1FinalBuild/ --nologo -v minimal
```

PASS: 0 warning, 0 error; 14,52 giây. Output riêng, không publish đè instance. Log: `docs/PaymentLedgerPhase1Build.log`.

Các lệnh test đều dùng Release, `--no-restore` và OutputPath riêng:

| Suite | Kết quả cuối | Bằng chứng |
| --- | --- | --- |
| PaymentLedgerPhase1Checks | 96 — PASS; LocalDB + HTTP cô lập | `docs/PaymentLedgerPhase1Checks.log` |
| BookingRefactorChecks, không có argument | 110 Booking; 34 customer quota; 61 cancellation source/UI/HTTP; 35 mapping/workflow; 155 promotion integration; 275 security HTTP/cookie; 16 UserBranch — PASS | `docs/PaymentLedgerBookingRegression.log` |
| StatisticsChecks, không có argument | 122 — PASS; InMemory + SQL translation offline | `docs/PaymentLedgerStatisticsRegression.log` |
| BookingWorkflowChecks `--ledger-regression` | 118 — PASS; SQL/callback/email capture | `docs/PaymentLedgerWorkflowRegression.log` |

Ledger suite kiểm tra: partial/full; C/H/Available; không overcollect/fallback; Failed/Cancelled; any MoMo attempt; nhận tiền bank có xác minh; actor/UTC; exact full settlement; points/quota một lần; request đồng thời và cùng key; revision race; inclusive deadline/+1 tick; Finished; flags cấm adjust; receipt/audit immutability; rollback kiểm tra bằng context mới; Finish/Additional controller; scoped HTTP/AntiForgery; Customer/cross-branch/revocation; SQL report/Invoice; schema absent/partial/wrong. Provider-shaped receipt chỉ là fixture âm để chứng minh không được đổi sang Cash/BankTransfer hoặc đánh Order Paid, không có IPN/provider thật.

Fixture ledger cuối: `KD_LedgerPhase1_Test_f6804b8b13ab47b996671509a19a7b26`; fixture metadata âm: `KD_LedgerPhase1_Test_6ea9a856860d4f219692d664362a1253`; fixture hồi quy workflow: `KD_LedgerPhase1_Test_e369de45598a4fbe90c609f898c4dd8b`. Tất cả trên LocalDB được duyệt. `git diff --check` cho phạm vi source/test thay đổi: PASS (chỉ cảnh báo chuyển LF/CRLF, không có lỗi whitespace).

Không chạy default PaymentChecks dùng SQLite/EnsureCreated; không chạy các mode SQL/production/read-only opt-in của suite khác. Các nhánh MoMo callback, cancellation và pending/review được kiểm tra bằng BookingWorkflowChecks trên LocalDB/no-network. Không chạy browser Production hoặc VNPAY vì chưa triển khai/kích hoạt.

## Lỗi gặp trong quá trình kiểm tra

- Test fixture HTTP/controller thiếu service/options tự hủy, TempData và URL helper. Bổ sung dependency của fixture; giữ nguyên assertion nghiệp vụ. Không có baseline checkout sạch riêng trước mọi thay đổi, nên không khẳng định đã chứng minh baseline sản phẩm PASS trước Phase 1.
- SQL method projection Concat khác bộ property: lỗi source mới, đã sửa hai vế projection khớp nhau; SQL report test chạy thành công.
- Clock fixture ban đầu sớm hơn thời điểm áp promotion: sửa thời gian giả sau Apply, không nới guard quote.
- FinishBooking fixture chia sẻ bàn với nhiều Booking giả đang serving: cấp bàn riêng cho scenario, giữ guard xung đột bàn.
- Một lượt metadata query LocalDB bị RESOURCE_SEMAPHORE, đã dừng đúng test process của tác vụ. Query được giới hạn đúng hai object_id, bỏ sort SQL, timeout 10 giây và MAXDOP 1 cho index metadata; các lượt sau chạy qua. Không dừng process đang phục vụ.
- Các log attempt thất bại/interrupted được giữ; không tính chúng là PASS. Kết quả cuối nằm ở các log nêu trên.

## Bảo vệ môi trường và schema

Không tạo migration mới, không sửa migration cũ/ModelSnapshot/history. Entity/config dừng ở source vì history/schema drift đã nêu trong review; migration/DDL triển khai phải review và duyệt riêng.

Ngoại lệ được người dùng cho phép: tạo schema fixture CHỈ trên `(localdb)\MSSQLLocalDB`, database mới `KD_LedgerPhase1_Test_<GUID>`. Các test tự tạo dữ liệu giả ở đó, không đọc connection string Production; không Migrate/EnsureCreated/Seeder. Fixture được giữ lại, không tự xóa database/file.

Không kết nối ghi hoặc thực hiện DDL/DML trên `KHACDUC204\SQLEXPRESS / KD_Restaurant`; không sửa dữ liệu thật. Không dùng production startup, không gửi SMTP, không retry Outbox, không đổi Worker/credential/config, không restart/kill app hoặc publish. Không cấu hình/gọi VNPAY, tạo URL, HMAC, Return/IPN hay EventType3.

`PaymentLedgerOptions.Enabled` mặc định false. Không thêm giá trị bật vào appsettings hoặc environment. Các thay đổi source chưa được đưa vào instance Production.

## Điều kiện còn lại trước Production / Phase 2

1. Review DDL đúng hai bảng với schema thực và migration history drift; backup, quyền metadata/runtime và kế hoạch rollback. Phê duyệt riêng trước bất kỳ triển khai database nào.
2. Review publish/config, quyền settle/adjust hiện có và nghiệm thu browser bằng tài khoản thật. Không cấp quyền hoặc bật feature tự động.
3. Phase 2: provider VNPAY/metadata/signature/URL/IPN/Return, network và credential riêng; không trộn MoMo history.
4. Chưa có giao diện thu/adjust hoàn chỉnh cho vận hành; Phase 1 cung cấp domain/service + endpoint và Invoice/read model. Chưa có API refund/đối soát/giải phóng hold ledger; khoản review tiếp tục bị khóa an toàn.
5. Source guard/audit immutability không thay thế phân quyền SQL chống sửa dữ liệu trực tiếp. Metadata guard không chứng minh toàn bộ định nghĩa constraint bất kỳ là giống DDL được duyệt; deployment cần đối chiếu riêng.

**PHASE 1 COMPLETE — SOURCE + ISOLATED TESTS ONLY.**

Build, ledger/settlement/adjustment và các bộ hồi quy đã chạy đều PASS; không còn test thất bại chưa xử lý trong những lượt cuối nêu trên. Các suite/mode không chạy và giới hạn kiểm chứng được ghi rõ ở trên. Chưa triển khai schema, chưa bật feature, chưa publish hoặc nghiệm thu Production. Các điều kiện Production là cổng phê duyệt của giai đoạn sau, không phải bằng chứng đã triển khai trong Phase 1.
