# Payment Ledger Phase 1 — source review

Phạm vi được duyệt: source + test LocalDB riêng, không triển khai runtime/database thật. Chủ dự án xác nhận cho phép tạo schema fixture trên `(localdb)\MSSQLLocalDB`, tên `KD_LedgerPhase1_Test_<GUID>`. Không migration/replay hoặc VNPAY.

## Trước thay đổi

Cash writer: `BookingsController.SettleOrderCoreAsync`; online writer: `CartController.Payment`; receipt/apply writer: `MomoSettlementService`; demo writer/adjustment: `TenderPaymentService`. `MarkOrderPaidAsync` là điểm chung ghi PaymentMethod/PaymentTime, áp dụng promo và Use/Earn. `PaymentTransaction` là helper SQL lock, không phải bảng.

Readers: `BookingFinancialEvidence`, `BookingOrderGuards`, `OrderItemEditGuard`, `OrderMoneyDisplay`, `RestaurantStatisticsService`, `OrderRevenue`, Invoice/CurrentOrder/Details, `BookController` (header PaymentTime cho danh sách), `PromotionUsageService`, cancellation/self-cancel. `FinishBooking/CreateAdditionalOrder` dùng verified evidence. Các projection header chỉ là hiển thị; không được dùng để xác nhận ledger Paid.

Demo có IsTest=1, gate DB riêng; không chuyển thành ledger thật. Migration source khác lịch sử database; không tạo migration trong Phase 1 vì diff có thể bao gồm các phần cũ chưa đồng bộ. Model/config mới để review và tạo schema fixture, không sửa snapshot hoặc migration cũ.

## Thiết kế thay đổi

- Hai bảng đề xuất `tblOrderPayment`, `tblOrderPaymentAdjustment`; receipt immutable + audit append-only, FK NO ACTION, unique request và revision. Không tạo `VnpayPayment` thừa khi chưa có provider.
- Feature `PaymentLedger:Enabled` mặc định false, không thêm vào appsettings/launch/runtime. Schema absent: legacy tiếp tục như cũ. Schema partial/incompatible: fail closed; không ngầm nhận là chưa có ledger.
- Ledger-mode khi bất kỳ row ledger tồn tại, kể cả Failed/Cancelled: không fallback header, không chuyển Order có bất kỳ MoMo attempt sang ledger. Legacy Cash/MoMo/demo phải chặn writer với ledger.
- Ledger Cash/BankTransfer có actor active, explicit permission settle/adjust và branch server; xác minh đã nhận tiền + reference bắt buộc cho bank. Cộng C/H và lock Booking→Order→Card; reject vượt available. Full settle dùng core điểm/promo hiện có một lần, dưới scope ledger nội bộ.
- Phân loại neutral aggregate cho nhiều khoản, không đưa nhiều khoản vào enum MoMo để giả split. Partial/unknown khóa sửa món/quote/khách/tiền, cancel và Finish; paid mới cho Additional Order theo luật cũ.
- Tại quầy giữ chính sách cũ không tiêu điểm: R/PointsRedeemed>0 phải block; không mở thêm redemption hoặc reservation điểm mới. Earn tính trên payable tổng khi full settle. P0 không tạo payment giả; giữ nhánh zero-pay đã có, không mở cơ chế đổi điểm mới tại quầy.
- Adjustment Cash↔BankTransfer có evidence/reason, inclusive60 phút từ first ConfirmedAtUtc, khóa Order/revision. Booking Finished được phép nếu Order không void/TimeOut/closed finance và không reconciled/refunded/disputed. Không gọi settlement/points lại.
- Báo cáo một Order một dòng, ledger confirmed tổng hợp riêng và legacy disjoint; method breakdown riêng không nhân COGS. Invoice/read model bổ sung từng khoản và audit, không rewrite original header method khi adjust.

## Rủi ro và kiểm soát

Reader bỏ sót ledger hoặc schema false-negative gây dual writer: store metadata và evidence chung, guard writer/header mutation, isolated tests raw header contradiction. Race collect/adjust: Serializable row locks + DB unique + idempotency payload/revision. Hết giờ/clock: TimeProvider, UTC fixed. Unknown khoản thu: giữ hold/review, không tự finalize hoặc sửa receipt. Không dùng build PASS thay bằng chứng isolation.

## Hoãn sang Phase 2

VNPAY entity/Options/merchant/signature/URL/IPN/Return/network; refund/late receipt tự động; bank API/query; EventType3; migration/DDL deployment; activation/publish/restart; backfill legacy; mixed MoMo+ledger và chính sách tiêu điểm mới tại quầy. Không cấp thêm quyền role hoặc sửa schema điểm hiện tại.

Baseline và kết quả build/test được ghi riêng trong implementation report; review không đánh PASS cho test chưa chạy.
