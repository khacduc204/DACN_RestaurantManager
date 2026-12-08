# Design System Booking — KD Restaurant

Phạm vi: Bookings, phục vụ tại bàn (Book), bàn (Tables), phiếu/hóa đơn, đặt bàn từ Cart và lịch sử cá nhân Reservations. Giữ shell Admin hiện hữu, không thay sidebar/quyền hoặc giao diện các module khác. Title trình duyệt của Book/Bookings/Tables dùng tên trang và KD Restaurant.

## Tokens và thành phần

Nguồn chung: `wwwroot/assets/css/booking-domain.css`, phạm vi `.booking-domain`.

| Token | Giá trị / cách dùng |
|---|---|
| Nền | `#f6f5f2`, bề mặt trắng |
| Chữ chính / phụ | `#252b30` / `#647078` |
| Accent | `#936c36`, nút viền bronze, nút chính xanh than `#34453d` |
| Border / radius | `#e4e3df` / 14px, nút 9px |
| Typography | Font local/hệ thống hiện có; h1 responsive 1.6–2.15rem, body 15px, eyebrow .72rem |
| Spacing | Panel 24px, mobile 17px, khoảng nhóm 14–24px |
| Shadow | Nhẹ, không gradient mới hoặc animation mới |
| Trạng thái | Paid xanh lá; chưa xác minh/đối soát/quá hạn amber; Booking và Payment là hai nhãn riêng |

Card/panel, toolbar GET, bảng responsive, empty state, status badge, nhóm nút và pagination dùng chung. Modal và thư viện Bootstrap local hiện có được giữ, không thêm CDN. Một override `!important` cho `.bg-success` là để thắng Bootstrap utility cùng tên, không dùng để vá layout.

Các style/interaction cũ có giá trị được chuyển từ Razor ra file `booking-details`, `booking-progress`, `booking-invoice`, `booking-service`, `booking-tables`; không viết lại thuật toán tính tiền trong CSS/JS. Font Google import riêng của trang bàn được bỏ; fallback local vẫn dùng được.

## Bố cục

- **Quản lý:** header + thao tác có quyền → 6 KPI query theo branch scope → bộ lọc server → bảng → phân trang. Default “Cần xử lý”; lịch sử vẫn có tab/link, không bị xóa.
- **Chi tiết:** mã Booking, hành động hợp lệ, thông tin/lịch hẹn/timeline/audit hiện hữu, rồi từng Order riêng. Không tự chọn Order đầu cho mutation. Không có Order thì empty state, không có invoice giả.
- **Phục vụ:** giữ các form kiểm tra quyền, thêm món/thu tiền/finish. Booking chưa có Order có nút “Gọi món / tạo Order đầu tiên”, không mở Draft rỗng để có giao diện.
- **Hóa đơn:** danh sách theo Booking, mỗi Order riêng; invoice number theo Order ID. Bản chưa đủ bằng chứng là phiếu Order, không gắn Paid chỉ từ Booking Finished. Auto-print chỉ cho Paid đã xác minh.
- **Khách hàng:** lịch sử Booking có filter/phân trang, xem từng Order/giá snapshot/giảm giá/điểm/phương thức/attempt MoMo. Không có ảnh local thì giữ văn bản, không gán ảnh hay món giả.

## CSS/JS và an toàn

Không tạo hệ màu global mới cho sidebar/header. Shared CSS chỉ tác động vào vùng Booking; legacy print CSS vẫn giữ. Bảng cuộn bên trong `.table-responsive`, không ép document rộng trên mobile. Focus-visible rõ, alert có role, các nút wrap thay vì che nhau.

Booking workspace/progress/service/tables/history/invoice dùng JavaScript ngoài Razor. Dữ liệu Razor cần cho JS được truyền qua attribute đã HTML-encode, không nhúng TimeSlot vào string JavaScript có thể thực thi. Alert mới dùng textContent. Form AJAX khóa nút trong request và hiển thị lỗi mạng; đây là UX, không được coi là bảo đảm idempotency server.

`booking-time.js` dùng timezone Asia/Ho_Chi_Minh để hỗ trợ validation, không tự sửa giờ đã nhập. Backend vẫn là nguồn quyết định, không tin đồng hồ/client validation.

## Bằng chứng và giới hạn

`docs/booking-browser-fixture/results.json`: Chrome headless thật, 9 trang × 1440/768/390px; kiểm tra JS exceptions/console error, HTTP nội bộ >=400, document overflow, 29 options và nhập HH:mm bằng bàn phím. Có screenshot từng trang, PDF `invoice-order100.pdf` từ print engine.

Đây là dữ liệu/phiên **fixture cô lập**, không phải nghiệm thu tài khoản hoặc giao dịch thật. Đã xem ảnh desktop/mobile, nhưng vẫn cần chủ dự án kiểm tra thao tác modal, bàn phím, máy in thực tế và dữ liệu thật sau phê duyệt triển khai. Chưa thay thế kết quả đó bằng tuyên bố VERIFIED production.
