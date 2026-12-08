-- PROPOSAL ONLY. NOT APPROVED OR EXECUTED.
-- Minimal schema decision for the new late-payment-email requirement.
-- Current approved schema supports EventType 1/2 only.
-- Proposed EventType 3: one late-receipt alert per Booking; UQ(BookingId,EventType) retained.
-- This does NOT provide one email per distinct Payment. That requires a separate design.
-- Execute only after separate approval, fresh verified backup, and review of the exact file.
SET XACT_ABORT ON;
SET NOCOUNT ON;
IF ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),N'') COLLATE Latin1_General_100_BIN2<>N'KHACDUC204\SQLEXPRESS'
 OR DB_NAME() COLLATE Latin1_General_100_BIN2<>N'KD_Restaurant' OR DATABASEPROPERTYEX(DB_NAME(),'Status')<>N'ONLINE' OR @@TRANCOUNT<>0
 THROW 51800,N'Wrong target/state.',1;
BEGIN TRY
 BEGIN TRANSACTION;
 IF OBJECT_ID(N'dbo.tblBookingEmailOutbox',N'U') IS NULL
  OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.tblBookingEmailOutbox') AND name=N'CK_tblBookingEmailOutbox_Event' AND is_disabled=0 AND is_not_trusted=0)
  THROW 51801,N'Expected existing outbox constraint missing.',1;
 IF EXISTS(SELECT 1 FROM dbo.tblBookingEmailOutbox WHERE EventType NOT IN(1,2))
  THROW 51802,N'Unexpected preexisting event data.',1;
 ALTER TABLE dbo.tblBookingEmailOutbox DROP CONSTRAINT CK_tblBookingEmailOutbox_Event;
 ALTER TABLE dbo.tblBookingEmailOutbox WITH CHECK ADD CONSTRAINT CK_tblBookingEmailOutbox_Event CHECK(EventType IN(1,2,3));
 IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.tblBookingEmailOutbox') AND name=N'CK_tblBookingEmailOutbox_Event' AND is_disabled=0 AND is_not_trusted=0)
  THROW 51803,N'Constraint verification failed.',1;
 COMMIT;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;
