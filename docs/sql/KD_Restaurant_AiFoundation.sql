-- Additive AI Phase 2 only. Set SESSION_CONTEXT(N'AI_VerifiedBackup') to the
-- NEW COPY_ONLY/CHECKSUM backup path verified immediately before deployment.
-- No business data writes, migration replay, history mutation or provider call.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 10000;
IF @@TRANCOUNT<>0 OR DB_NAME()<>N'KD_Restaurant'
 OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'KHACDUC204\SQLEXPRESS'
 OR CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))<>N'ONLINE'
 THROW 51000,'Wrong target/offline/open transaction.',1;
DECLARE @Backup nvarchar(4000)=CONVERT(nvarchar(4000),SESSION_CONTEXT(N'AI_VerifiedBackup'));
IF @Backup IS NULL OR NOT EXISTS(SELECT 1 FROM msdb.dbo.backupset b JOIN msdb.dbo.backupmediafamily f ON f.media_set_id=b.media_set_id
 WHERE b.database_name=N'KD_Restaurant' AND b.type='D' AND b.is_copy_only=1 AND b.has_backup_checksums=1
 AND f.physical_device_name=@Backup AND b.backup_finish_date>DATEADD(hour,-1,GETDATE()))
 THROW 51001,'New COPY_ONLY CHECKSUM backup required.',1;
RESTORE VERIFYONLY FROM DISK=@Backup WITH CHECKSUM;
IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblUser') AND name=N'IdUser' AND system_type_id=56 AND is_nullable=0)
 OR NOT EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
 WHERE i.object_id=OBJECT_ID(N'dbo.tblUser') AND i.is_primary_key=1 AND k.key_ordinal=1 AND COL_NAME(k.object_id,k.column_id)=N'IdUser'
 AND (SELECT COUNT(*) FROM sys.index_columns a WHERE a.object_id=i.object_id AND a.index_id=i.index_id AND a.key_ordinal>0)=1)
 THROW 51002,'User FK prerequisite differs.',1;
DECLARE @HistoryBefore varbinary(32)=HASHBYTES('SHA2_256',(SELECT * FROM dbo.__EFMigrationsHistory ORDER BY MigrationId FOR JSON PATH));
BEGIN TRY
 BEGIN TRANSACTION;
 DECLARE @Lock int;
 EXEC @Lock=sys.sp_getapplock @Resource=N'KD_AI_FOUNDATION_DDL',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000;
 IF @Lock<0 THROW 51003,'DDL lock unavailable.',1;
 IF EXISTS(SELECT 1 FROM sys.objects WHERE schema_id=SCHEMA_ID(N'dbo') AND name IN
 (N'tblAiConversation',N'tblAiMessage',N'tblAiAction',N'PK_tblAiConversation',N'PK_tblAiMessage',N'PK_tblAiAction',
 N'FK_tblAiConversation_tblUser_IdUser',N'FK_tblAiMessage_tblAiConversation_ConversationId',N'FK_tblAiAction_tblAiConversation_ConversationId',
 N'CK_tblAiConversation_Title',N'CK_tblAiMessage_Role',N'CK_tblAiMessage_Content',N'CK_tblAiAction_Codes',N'CK_tblAiAction_Payload'))
 THROW 51004,'AI object already exists; do not overwrite or rerun.',1;
 CREATE TABLE dbo.tblAiConversation(
 Id uniqueidentifier NOT NULL,IdUser int NOT NULL,Title nvarchar(200) NOT NULL,
 CreatedAtUtc datetime2(7) NOT NULL,UpdatedAtUtc datetime2(7) NOT NULL,IsArchived bit NOT NULL,RowVersion rowversion NOT NULL,
 CONSTRAINT PK_tblAiConversation PRIMARY KEY(Id),
 CONSTRAINT FK_tblAiConversation_tblUser_IdUser FOREIGN KEY(IdUser) REFERENCES dbo.tblUser(IdUser) ON DELETE NO ACTION,
 CONSTRAINT CK_tblAiConversation_Title CHECK(LEN(LTRIM(RTRIM(Title)))>0 AND UpdatedAtUtc>=CreatedAtUtc));
 CREATE INDEX IX_tblAiConversation_IdUser_UpdatedAtUtc_Id ON dbo.tblAiConversation(IdUser,UpdatedAtUtc,Id);
 CREATE TABLE dbo.tblAiMessage(
 Id bigint IDENTITY(1,1) NOT NULL,ConversationId uniqueidentifier NOT NULL,Role tinyint NOT NULL,Content nvarchar(max) NOT NULL,
 CreatedAtUtc datetime2(7) NOT NULL,ClientRequestId uniqueidentifier NULL,Model nvarchar(100) NULL,InputTokens int NULL,OutputTokens int NULL,
 CONSTRAINT PK_tblAiMessage PRIMARY KEY(Id),
 CONSTRAINT FK_tblAiMessage_tblAiConversation_ConversationId FOREIGN KEY(ConversationId) REFERENCES dbo.tblAiConversation(Id) ON DELETE NO ACTION,
 CONSTRAINT CK_tblAiMessage_Role CHECK(Role IN(1,2)),
 CONSTRAINT CK_tblAiMessage_Content CHECK(DATALENGTH(Content) BETWEEN 2 AND 24000 AND (InputTokens IS NULL OR InputTokens>=0) AND (OutputTokens IS NULL OR OutputTokens>=0)));
 CREATE INDEX IX_tblAiMessage_ConversationId_Id ON dbo.tblAiMessage(ConversationId,Id);
 CREATE UNIQUE INDEX IX_tblAiMessage_ConversationId_ClientRequestId ON dbo.tblAiMessage(ConversationId,ClientRequestId) WHERE ClientRequestId IS NOT NULL;
 CREATE TABLE dbo.tblAiAction(
 Id uniqueidentifier NOT NULL,ConversationId uniqueidentifier NOT NULL,ActionType tinyint NOT NULL,PayloadJson nvarchar(max) NOT NULL,Status tinyint NOT NULL,
 CreatedAtUtc datetime2(7) NOT NULL,ExpiresAtUtc datetime2(7) NOT NULL,ResultReference nvarchar(200) NULL,RowVersion rowversion NOT NULL,
 CONSTRAINT PK_tblAiAction PRIMARY KEY(Id),
 CONSTRAINT FK_tblAiAction_tblAiConversation_ConversationId FOREIGN KEY(ConversationId) REFERENCES dbo.tblAiConversation(Id) ON DELETE NO ACTION,
 CONSTRAINT CK_tblAiAction_Codes CHECK(ActionType IN(1,2,3) AND Status IN(0,1,2,3)),
 CONSTRAINT CK_tblAiAction_Payload CHECK(ISJSON(PayloadJson)=1 AND DATALENGTH(PayloadJson)<=16000 AND ExpiresAtUtc>CreatedAtUtc));
 CREATE INDEX IX_tblAiAction_ConversationId_Status_ExpiresAtUtc ON dbo.tblAiAction(ConversationId,Status,ExpiresAtUtc);
 -- Postconditions inside the SAME transaction: wrong schema never commits.
 DECLARE @Ids table(Id int PRIMARY KEY);
 INSERT @Ids VALUES(OBJECT_ID(N'dbo.tblAiConversation')),(OBJECT_ID(N'dbo.tblAiMessage')),(OBJECT_ID(N'dbo.tblAiAction'));
 IF (SELECT COUNT(*) FROM sys.columns WHERE object_id IN(SELECT Id FROM @Ids))<>25
 OR (SELECT COUNT(*) FROM sys.key_constraints WHERE parent_object_id IN(SELECT Id FROM @Ids) AND type='PK')<>3
 OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(SELECT Id FROM @Ids) AND delete_referential_action=0 AND is_disabled=0 AND is_not_trusted=0)<>3
 OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(SELECT Id FROM @Ids) AND is_disabled=0 AND is_not_trusted=0)<>5
 OR (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(SELECT Id FROM @Ids) AND is_primary_key=0 AND index_id>0 AND is_disabled=0)<>4
 OR (SELECT COUNT(*) FROM sys.columns WHERE object_id IN(SELECT Id FROM @Ids) AND system_type_id=189 AND is_nullable=0)<>2
 OR NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.tblAiMessage') AND name=N'IX_tblAiMessage_ConversationId_ClientRequestId' AND is_unique=1 AND has_filter=1)
 THROW 51005,'AI schema postconditions failed.',1;
 IF @HistoryBefore<>HASHBYTES('SHA2_256',(SELECT * FROM dbo.__EFMigrationsHistory ORDER BY MigrationId FOR JSON PATH)) THROW 51006,'Migration history changed.',1;
 COMMIT;
 SELECT N'AI Foundation COMMITTED: 3 tables, 3 PK, 3 FK, 5 CHECK, 4 secondary indexes, 2 rowversion; business schema/history untouched.' Result;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;
