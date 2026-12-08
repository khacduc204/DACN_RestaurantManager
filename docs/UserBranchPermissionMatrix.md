# User–Branch — quyền và phạm vi đã triển khai

Ngày 24/11/2026. Database và provider đã triển khai; trạng thái tổng thể **DEPLOYED BUT NOT FULLY VERIFIED** theo [báo cáo](UserBranchImplementationReport.txt).

| IdUser | UserName | Role | Phạm vi thực tế |
|---:|---|---|---|
| 11 | admin | Admin / Super Admin cấu hình rõ ràng | Toàn chuỗi, không cần bản ghi phân công |
| 14 | duc | Manager | 1 và 2 |
| 15 | ckduc | Staff | 1 |
| 17 | test | Staff | 2 |

Bốn phân công đã COMMIT, tất cả active. Không `(15,2)`, `(17,1)`, Customer hoặc bản ghi User11.

Quyền cho phép = xác thực + account active + Role hiện tại + permission module/hành động + phạm vi tài nguyên + trạng thái nghiệp vụ. Thiếu quyền/DB lỗi/unknown key không mở fallback. Super Admin chỉ bypass grant đối với key đã biết; không bypass ownership hoặc nghiệp vụ tài chính.

| Module/thao tác | Super Admin | Admin thường | Manager | Staff | Customer |
|---|---|---|---|---|---|
| Dashboard/report | Toàn chuỗi | Grant + scope | Grant + chi nhánh cấp | Grant + chi nhánh cấp | Không nội bộ |
| Booking/Order/Detail/Table | Theo nghiệp vụ | Từng grant + scope | Từng grant + scope | Từng grant + scope | Chỉ luồng sở hữu/guest hợp lệ |
| Thanh toán tiền mặt/hóa đơn | Theo nghiệp vụ | Grant riêng + scope | Grant riêng + scope | Grant riêng + scope | Checkout của mình |
| MoMo reconcile | Theo nghiệp vụ | Grant + scope | Grant + scope | Từ chối | Không reconcile nội bộ |
| Branch xem | Toàn chuỗi | Grant + scope | Grant + scope | Grant + scope | Không nội bộ |
| Branch sửa/xóa | Theo nghiệp vụ | Grant + scope | Grant + scope | Từ chối | Từ chối |
| Branch Create | Cho phép | Từ chối | Từ chối | Từ chối | Từ chối |
| Promotion/catalog global chưa branch-aware | Theo quyền đã biết | Global grant rõ ràng | Từ chối | Từ chối | Chỉ luồng công khai/áp mã đủ điều kiện |
| Role/Employee/UserBranch | Theo nghiệp vụ | Admin có grant/global authority rõ ràng | Từ chối | Từ chối | Từ chối |
| Checkout/ConfirmPayment công khai | Không bypass ownership | Không bypass ownership | Không bypass ownership | Không bypass ownership | Chính mình/guest hợp lệ |

`employee.manage` là gate xem phân công; `employee.manage.assign` là quyền ghi riêng. Menu/controller/service dùng cùng catalog. Không seed grant mới cho Manager/Staff; các action grant chưa có vẫn bị từ chối. Super Admin có thể quản lý quyền qua UI Role.

Admin thường không tự phân công, không cấp cho Super Admin/Admin cấp cao hơn, không sửa roster ngoài phạm vi mình hoặc cấp chi nhánh ngoài scope. Customer/inactive user không được cấp chi nhánh. Thu hồi toàn bộ cần xác nhận riêng. Thu hồi là `IsActive=false`, không DELETE và không đổi Booking/Order.

Nguồn scope chỉ là `tblUserBranch` đang active + Branch active; không union/fallback `BranchesByUser`. Mỗi request đọc lại, cookie không chứa grant chi nhánh có thẩm quyền. Chuyển Role sang Customer vô hiệu hóa phân công trong transaction tài khoản; khóa/đổi Role/password thu hồi phiên.

Module global chưa branch-aware bị deny với Manager/Staff, kể cả có cấu hình global sai. Không có module kho/bếp/refund mới. `table.manage.edit` vẫn bao gồm sửa bàn/đổi trạng thái; không tự hứa một quyền tách riêng chưa tồn tại.

SQL/HTTP thật đã kiểm tra scope bốn tài khoản, thu hồi/cấp lại rồi rollback; cookie/Role/password đổi được kiểm thử bằng cookie thật với fixtures InMemory. Không tuyên bố đã đăng nhập bằng mật khẩu người dùng thật hoặc đã chạy full legacy PaymentChecks.
