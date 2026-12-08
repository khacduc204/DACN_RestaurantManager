# Phase 2 VNPAY — SQL proposal revision

Ngày: 01/12/2026. **REVISION COMPLETE — CHƯA THỰC THI, CHỜ PHÊ DUYỆT RIÊNG.**

## File đã sửa/tạo

- Sửa `Models/KDContext.Vnpay.cs`: chỉ bổ sung hai điều kiện NOT NULL trong CHECK success (B2).
- Tạo `docs/sql/KD_Restaurant_VnpayPhase2_NewFixture_Revision.sql`: proposal riêng xử lý B1–B3.
- Tạo báo cáo này. Không sửa entity nullable, service, nghiệp vụ khác, migration hoặc proposal cũ.

## Kết quả B1, B2, B3

| Blocker | Kết quả revision |
| --- | --- |
| B1 | Đề xuất đúng một DB mới **`KD_VnpayPhase2_Test_6a1bf55ec5ec4c9c981cc89ccf7e72b1`** trên `(localdb)\MSSQLLocalDB`. Script khóa tên DB bằng so sánh binary, kiểm tra instance LocalDB/ONLINE/quyền metadata và không có transaction mở. Không chứa CREATE DATABASE; không dùng fixture Phase 1.5. |
| B2 | EF và SQL mới cùng yêu cầu State=2 có ConfirmedAtUtc, IpnReceivedAtUtc, TransactionNo, **ResponseCode IS NOT NULL**, **TransactionStatus IS NOT NULL**, cả hai mã bằng '00'. ResponseCode/TransactionStatus vẫn nullable cho trạng thái chưa hoàn tất. Khi State=2 mà một/hai mã NULL, nhánh success thành FALSE nhờ IS NOT NULL và nhánh còn lại cũng FALSE; CHECK không chấp nhận UNKNOWN từ hai mã này. |
| B3 | FK User ghi rõ **REFERENCES [dbo].[tblUser] ([IdUser])**. Preflight đối chiếu các cột được tham chiếu: built-in type/length/nullability, không computed; User có PK/UQ enabled/unfiltered đúng một cột IdUser; ledger có UQ `AK_tblOrderPayment_Id_IdOrder`, đúng Id rồi IdOrder, unique/enabled/unfiltered. Không chỉ kiểm tra tên key. |

Hậu kiểm trước COMMIT:

- **29 cột** của hai bảng: type, length, scale, nullable; không thừa/thiếu cột, không identity/computed/default ngoài model.
- **2 PK** đúng tên/key, **7 secondary index** gồm **4 unique**: đúng tên, thứ tự key, ASC, UNIQUE, FILTER, không INCLUDE, enabled/nonhypothetical và loại clustered/nonclustered dự kiến.
- **3 FK** đúng tên, schema/table tham chiếu, từng cặp cột/thứ tự, NO ACTION cả delete/update, enabled/trusted, không NOT FOR REPLICATION.
- **4 CHECK** đúng tên, bảng, nội dung và enabled/trusted. So sánh định nghĩa có chuẩn hóa định dạng và hai danh sách IN đã biết (State/Environment) nếu SQL Server lưu dưới dạng chuỗi OR, không chỉ đếm constraint.
- Sai bất kỳ đối chiếu nào: THROW; TRY/CATCH rollback transaction rồi phát lại lỗi. Một transaction, không GO; COMMIT nằm sau toàn bộ hậu kiểm. Không sửa bảng/prerequisite cũ hoặc migration history.

DB mới phải được chuẩn bị riêng với schema nền và dữ liệu giả đã duyệt (đặc biệt dbo.tblUser và dbo.tblOrderPayment cùng key); proposal này chỉ tạo hai bảng provider, **không tự tạo schema nền hoặc copy dữ liệu**. Chưa tạo DB mới hoặc thực hiện bước chuẩn bị đó.

## Hash và kiểm tra giới hạn

Script mới: `docs/sql/KD_Restaurant_VnpayPhase2_NewFixture_Revision.sql`.

**SHA-256:**

```text
4EAF39A754290CE7E7DC414A1353909326BC7BD5B0888ABFBD7CF6A14AA9300C
```

Proposal cũ giữ nguyên; hash trước/sau đều:

```text
715B0DFE392B805A1465BC3CBDCA675E9375A9DF1B5E889D94985B90135C7C39
```

Đã kiểm tra tĩnh đúng B1–B3 bằng đọc file và đối chiếu nội dung/cấu trúc: target mới, CHECK khớp Fluent API, FK dbo, số đối tượng, một transaction, không GO hoặc lệnh thay đổi bảng/dữ liệu cũ. `git diff --check` cho file Fluent API đã sửa: PASS. **Không chạy SQL parser/engine, không build, không chạy test suite; chưa có bằng chứng thực thi constraint/hậu kiểm/rollback trên SQL Server.**

Không kết nối LocalDB hoặc Production, không thực thi SQL/DDL/DML, không tạo database, không migration/Seeder, không thay fixture Phase 1.5/config/process Production hoặc publish. Không sửa proposal cũ và không mở rộng review toàn dự án.

**Dừng tại revision; chờ người dùng phê duyệt riêng tên fixture mới, việc chuẩn bị schema nền và thực thi proposal trước mọi bước database tiếp theo.**
