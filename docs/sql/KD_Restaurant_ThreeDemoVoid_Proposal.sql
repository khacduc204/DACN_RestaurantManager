/*
REVIEW ONLY / BLOCKED -- KHONG THUC THI DU LIEU.
Target: KHACDUC204\SQLEXPRESS / KD_Restaurant.
Chi 3 cap: (4055,4067), (4043,4053), (4057,4069).

METADATA DA DOC:
Void: VoidedAtUtc datetime2(7) NULL, VoidedByUserId int NULL,
VoidReason nvarchar(500) NULL. Booking IdStatus int NULL, isActive bit NOT NULL,
ServiceEndedAtUtc datetime2(7) NULL, FinishedByUserId int NULL.
BookingCancellation: BookingId PK/FK, actor FK tblUser, datetime2(7),
Reason nvarchar(255) NULL. Order_cancelled Id IDENTITY; IdOrder/CancelledBy
NOT NULL va FK; CancellDate datetime NULL, Description nvarchar(500) NULL;
CancellReason legacy nvarchar(255) NULL. Table.IdStatus tham chieu table_status.
Order.Status con FK tblOrders_status; KHONG tu dat ma Void moi vao Status.
Khong thay trigger tren 5 bang du kien cap nhat/audit khi doc metadata.
Tat ca Order chua co PaymentTime/TotalCost/Void marker, point history count=0.

KET QUA DOC DATABASE:
4055 / 4067: Booking Serving, Table 7 / NT-02 Serving, 600000 VND.
  VnpayPayment dbdca1b8-02b8-4a23-9ba9-50dc330999e7 Sandbox Pending;
  OrderPayment 5970f713-7a93-4290-8307-8d21bc95e443 Pending.
4043 / 4053: Booking Reserved, khong ban, tien mon 535000 VND;
  promotion snapshot 53500 VND; MoMo Id=2 Pending Amount=481500.
  PartnerCode=MOMO khong chung minh moi truong Sandbox cua attempt lich su.
4057 / 4069: Booking Reserved, khong ban, 444000 VND.
  VnpayPayment 7bcb2f58-73a1-4235-8344-5ef61efd0448 Sandbox Pending;
  OrderPayment 1e6cdf51-53b5-444d-a3b1-d36230d8c0ef Pending.
Ca 3: PaymentTime/VoidedAtUtc NULL, khong point history, khong usage row.
Khong co khoan thu Confirmed/Succeeded trong cac chung tu da kiem tra.
Day KHONG phai bang chung provider chua thu tien.

BLOCKER UNG DUNG -- KHONG THE GIAI QUYET BANG DOI STATUS SQL:
Services/InternalTestOrder3043Cancellation.cs: HasAuditShape/CancelAsync
chi nhan Order 3043 / Booking 3053 / Payment 1 / ban T1-02.
Services/BookingFinancialEvidence.cs: Classify chi nhan audit ngoai le do;
nhanh Ledger van kiem tra receipt Pending, khong tu chap nhan Void moi.
Khong gia mao ly do "khach tu huy" de lot vao nhanh policy khac.
Khong sua guard, khong tao audit gia, khong doi Pending thanh Failed.

CAN DUYET TRUOC KHI BIEN PROPOSAL THANH SCRIPT CHAY:
1. Chung minh attempt MoMo Id=2 chi thu nghiem, khong co tien that/thu da xac minh.
   Cau hinh MoMo hien tai khong chung minh moi truong cua attempt lich su.
2. Chon phuong an tuong thich ung dung: bo phan loai hien tai khong ho tro
   ngoai le ba Order nay. Neu tiep tuc cam sua source thi proposal van BLOCKED.
   Khong duoc chi danh dau Void trong SQL roi tuyen bo ung dung nhat quan.
3. Xac nhan actor audit that co quyen, khong tu gan nguoi thuc hien la User 11.
4. Backup COPY_ONLY WITH CHECKSUM thanh file timestamp+GUID moi, khong ghi de;
   RESTORE VERIFYONLY WITH CHECKSUM thanh cong truoc bat ky DML nao.
   Chua tao backup trong nhiem vu nay vi da dung truoc buoc cap nhat.
5. Khi duoc phe duyet, tao ban script thuc thi da review rieng: target/ONLINE,
   schema/FK/trigger, row fingerprint va payment evidence phai kiem tra lai
   tren cung ket noi va trong transaction truoc khi ghi.

DU KIEN KHONG DOI: Order.Status, tong tien/snapshot/chi tiet/khuyen mai,
points/Card/PointHistory, tat ca payment va provider audit, Confirmation,
EmailOutbox (khong enqueue), migration history, schema, Booking 4066.
Pending giu nguyen; callback that den sau phai theo review guard hien co.
Khong thuc hien QueryDR/Reconcile/Refund/provider/email tu script nay.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

IF @@TRANCOUNT <> 0
    THROW 51000, 'Can ket noi rieng khong co transaction mo.', 1;
IF DB_NAME() <> N'KD_Restaurant'
   OR CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')) <> N'KHACDUC204\SQLEXPRESS'
   OR CONVERT(nvarchar(60), DATABASEPROPERTYEX(DB_NAME(), 'Status')) <> N'ONLINE'
    THROW 51001, 'Sai target hoac database khong ONLINE.', 1;

-- Chan vo dieu kien: file chi la proposal, khong duoc xem la script da duyet.
THROW 51002, 'REVIEW ONLY: audit exception khong tuong thich source hien tai; MoMo Sandbox chua chung minh. Khong DML.', 1;

/*
PHAC THAO DML DE DUYET -- TOAN BO NAM TRONG COMMENT, KHONG THUC THI.
Khong phai phuong an da an toan; chi cho thay bang/cot phai tac dong.
Chi duoc chuyen thanh script thuc thi sau khi giai quyet tat ca blocker tren.
Backup va VERIFYONLY phai hoan tat NGOAI transaction nay.

DECLARE @Scope TABLE (OrderId int PRIMARY KEY, BookingId int UNIQUE,
                      BranchId int, TableId int NULL, Goods int);
INSERT @Scope VALUES (4055,4067,2,7,600000),
                     (4043,4053,2,NULL,535000),
                     (4057,4069,1,NULL,444000);
DECLARE @ActorId int = NULL; -- Bat buoc xac nhan nguoi thuc hien audit.
DECLARE @Now datetime2(7) = SYSUTCDATETIME();
DECLARE @Reason nvarchar(255) =
    N'Xu ly ngoai le don demo do an theo phe duyet chu du an; giu nguyen giao dich Pending, chua xac minh ket qua provider.';

BEGIN TRY
    SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
    BEGIN TRANSACTION;

    -- Gate/lock theo thu tu Booking -> Order -> payment -> Table;
    -- moi cap scope phai ton tai dung 1 Order, khong Order phu trong Booking.
    -- Kiem tra lai schema, actor active/quyen, Table 7 NT-02 branch 2;
    -- diem, deposit, audit, refund, captured receipt deu phai dung baseline.
    -- Chup BEFORE protected data va counters cung transaction de EXCEPT/hash
    -- doi chieu AFTER. Provider proof/RowVersion phai khong thay doi.
    -- Chi bat ky preflight nao sai: THROW, khong co UPDATE mot phan.

    IF @ActorId IS NULL
        THROW 51003, 'Chua xac nhan actor audit.', 1;

    -- Khoa cac Booking chi dinh, khong ghi Booking 4066.
    SELECT b.IdBooking FROM dbo.tblBooking b WITH (UPDLOCK,HOLDLOCK)
        JOIN @Scope s ON s.BookingId=b.IdBooking ORDER BY b.IdBooking;
    SELECT o.IdOrder FROM dbo.tblOrder o WITH (UPDLOCK,HOLDLOCK)
        JOIN @Scope s ON s.OrderId=o.IdOrder AND s.BookingId=o.IdBooking
        ORDER BY o.IdOrder;

    IF (SELECT COUNT(*) FROM dbo.tblOrder o JOIN @Scope s
        ON s.OrderId=o.IdOrder AND s.BookingId=o.IdBooking) <> 3
        THROW 51004, 'Khong du dung ba cap Order/Booking.', 1;

    -- KHONG THAY THE cac gate con thieu bang gia dinh thanh cong.
    THROW 51005, 'Draft: chua co proof Sandbox MoMo va application compatibility; rollback.', 1;

    UPDATE o SET VoidedAtUtc=@Now, VoidedByUserId=@ActorId, VoidReason=@Reason
    FROM dbo.tblOrder o JOIN @Scope s
      ON s.OrderId=o.IdOrder AND s.BookingId=o.IdBooking
    WHERE o.PaymentTime IS NULL AND o.TotalCost IS NULL
      AND o.VoidedAtUtc IS NULL AND o.VoidedByUserId IS NULL AND o.VoidReason IS NULL;
    IF @@ROWCOUNT<>3 THROW 51006, 'So dong Void khong dung.', 1;

    UPDATE b SET isActive=0, IdStatus=3,
        ServiceEndedAtUtc=CASE WHEN b.ServiceStartedAtUtc IS NOT NULL THEN @Now ELSE NULL END,
        FinishedByUserId=CASE WHEN b.ServiceStartedAtUtc IS NOT NULL THEN @ActorId ELSE NULL END
    FROM dbo.tblBooking b JOIN @Scope s ON s.BookingId=b.IdBooking
    WHERE b.isActive=1 AND b.ServiceEndedAtUtc IS NULL;
    IF @@ROWCOUNT<>3 THROW 51007, 'So dong Booking khong dung.', 1;

    INSERT dbo.BookingCancellation(BookingId,CancelledByUserId,CancelledAtUtc,Reason)
      SELECT BookingId,@ActorId,@Now,@Reason FROM @Scope;
    INSERT dbo.tblOrder_cancelled(IdOrder,CancelledBy,Description,CancellDate)
      SELECT OrderId,@ActorId,@Reason,CONVERT(datetime,DATEADD(hour,7,@Now)) FROM @Scope;
    -- CancellReason la cot legacy nullable; khong dung thay Description.

    -- Chi free ban khi KHONG con Booking active nao tren ban 7.
    -- Neu co Booking khac: rollback de review, khong ghi de serving/reserved.
    IF EXISTS(SELECT 1 FROM dbo.tblBooking WITH(UPDLOCK,HOLDLOCK)
              WHERE IdTable=7 AND isActive=1 AND ServiceEndedAtUtc IS NULL)
        THROW 51008, 'Ban NT-02 con Booking khac; khong tu giai phong.', 1;
    UPDATE dbo.tblTables SET IdStatus=1
      WHERE IdTable=7 AND TableName=N'NT-02' AND IdStatus=3;
    IF @@ROWCOUNT<>1 THROW 51009, 'Ban NT-02 khong dung baseline.', 1;

    -- Bat buoc AFTER: 3 Void + 3 cancellation audit + 3 Order audit;
    -- old receipt/provider/detail/promotion/points giu nguyen;
    -- ung dung phai phan loai dung Voided trong khi payment van Pending.
    -- Chua chung minh duoc hau kiem ung dung, KHONG COMMIT.
    ROLLBACK TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
*/
