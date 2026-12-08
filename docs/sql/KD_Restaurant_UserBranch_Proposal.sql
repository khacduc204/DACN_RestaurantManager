-- REVIEW ONLY. Not executed. Runtime currently uses explicit Security:BranchesByUser configuration.
-- Creating this table alone does not switch the application to database-backed assignments.
-- Composite PK permits many users per branch and many branches per user; no duplicate pair.
-- Revoke by IsActive=0, not physical deletion. Missing/inactive assignments deny access.
-- Employee-only assignment is a mandatory application rule using the current tblRole relation.
-- A CHECK constraint cannot query tblUser/tblRole; the FKs alone DO NOT reject Customers.
-- Do not switch providers until assignment writes, role changes and read queries enforce that rule.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF ISNULL(DB_NAME(), N'') COLLATE Latin1_General_100_BIN2 <> N'KD_Restaurant'
   OR ISNULL(CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')), N'') COLLATE Latin1_General_100_BIN2 <> N'KHACDUC204\SQLEXPRESS'
    THROW 51000, 'Wrong server/database. No changes permitted.', 1;
IF @@TRANCOUNT <> 0 THROW 51001, 'An existing transaction is not allowed.', 1;
BEGIN TRY
    BEGIN TRANSACTION;
    IF ISNULL(CONVERT(nvarchar(60), DATABASEPROPERTYEX(DB_NAME(), N'Status')), N'') <> N'ONLINE'
       OR ISNULL(CONVERT(nvarchar(60), DATABASEPROPERTYEX(DB_NAME(), N'Updateability')), N'') <> N'READ_WRITE'
        THROW 51008, 'Expected an ONLINE READ_WRITE database.', 1;
    IF ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), N'DATABASE', N'VIEW DEFINITION'), 0) <> 1
       OR ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), N'DATABASE', N'CREATE TABLE'), 0) <> 1
       OR ISNULL(HAS_PERMS_BY_NAME(N'dbo', N'SCHEMA', N'ALTER'), 0) <> 1
       OR ISNULL(HAS_PERMS_BY_NAME(N'dbo.tblUser', N'OBJECT', N'REFERENCES'), 0) <> 1
       OR ISNULL(HAS_PERMS_BY_NAME(N'dbo.tblBranch', N'OBJECT', N'REFERENCES'), 0) <> 1
        THROW 51009, 'Insufficient DDL or metadata visibility permissions.', 1;
    IF OBJECT_ID(N'dbo.tblUserBranch') IS NOT NULL THROW 51002, 'tblUserBranch already exists. Review schema before proceeding.', 1;
    IF EXISTS (SELECT 1 FROM sys.objects WHERE schema_id = SCHEMA_ID(N'dbo') AND name IN
        (N'PK_tblUserBranch', N'FK_tblUserBranch_tblUser', N'FK_tblUserBranch_tblBranch',
         N'DF_tblUserBranch_IsActive', N'DF_tblUserBranch_AssignedAtUtc'))
        THROW 51010, 'A proposed constraint name already exists in dbo.', 1;
    -- Index names are local to a table. An index on another table is not a collision.
    IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
        JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name = N'dbo' AND t.name = N'tblUser'
        AND c.name = N'IdUser' AND c.system_type_id = TYPE_ID(N'int') AND c.is_nullable = 0)
        THROW 51003, 'Expected dbo.tblUser.IdUser int NOT NULL is missing.', 1;
    IF NOT EXISTS (SELECT 1 FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
        JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name = N'dbo' AND t.name = N'tblBranch'
        AND c.name = N'IdBranch' AND c.system_type_id = TYPE_ID(N'int') AND c.is_nullable = 0)
        THROW 51004, 'Expected dbo.tblBranch.IdBranch int NOT NULL is missing.', 1;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes i JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE i.object_id = OBJECT_ID(N'dbo.tblUser') AND i.is_primary_key = 1 AND i.is_unique = 1 AND i.is_disabled = 0 AND c.name = N'IdUser'
        AND ic.key_ordinal = 1 AND (SELECT COUNT(*) FROM sys.index_columns k WHERE k.object_id = i.object_id AND k.index_id = i.index_id AND k.key_ordinal > 0) = 1)
        THROW 51005, 'tblUser primary key differs from the source mapping.', 1;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes i JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE i.object_id = OBJECT_ID(N'dbo.tblBranch') AND i.is_primary_key = 1 AND i.is_unique = 1 AND i.is_disabled = 0 AND c.name = N'IdBranch'
        AND ic.key_ordinal = 1 AND (SELECT COUNT(*) FROM sys.index_columns k WHERE k.object_id = i.object_id AND k.index_id = i.index_id AND k.key_ordinal > 0) = 1)
        THROW 51006, 'tblBranch primary key differs from the source mapping.', 1;

    CREATE TABLE dbo.tblUserBranch
    (
        IdUser int NOT NULL,
        IdBranch int NOT NULL,
        IsActive bit NOT NULL CONSTRAINT DF_tblUserBranch_IsActive DEFAULT (1),
        AssignedAtUtc datetime2(7) NOT NULL CONSTRAINT DF_tblUserBranch_AssignedAtUtc DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_tblUserBranch PRIMARY KEY (IdUser, IdBranch),
        CONSTRAINT FK_tblUserBranch_tblUser FOREIGN KEY (IdUser) REFERENCES dbo.tblUser(IdUser) ON DELETE NO ACTION,
        CONSTRAINT FK_tblUserBranch_tblBranch FOREIGN KEY (IdBranch) REFERENCES dbo.tblBranch(IdBranch) ON DELETE NO ACTION
    );
    CREATE INDEX IX_tblUserBranch_IdBranch_IsActive ON dbo.tblUserBranch(IdBranch, IsActive, IdUser);
    -- Every post-create assertion is inside the transaction and before COMMIT.
    DECLARE @assignmentObjectId int = OBJECT_ID(N'dbo.tblUserBranch', N'U');
    IF @assignmentObjectId IS NULL THROW 51007, 'Post-create table verification failed.', 1;
    IF (SELECT COUNT(*) FROM sys.columns WHERE object_id = @assignmentObjectId) <> 4
       OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = @assignmentObjectId AND is_nullable = 0
            AND is_identity = 0 AND is_computed = 0 AND
            ((name IN (N'IdUser', N'IdBranch') AND user_type_id = TYPE_ID(N'int'))
             OR (name = N'IsActive' AND user_type_id = TYPE_ID(N'bit'))
             OR (name = N'AssignedAtUtc' AND user_type_id = TYPE_ID(N'datetime2') AND scale = 7))) <> 4
        THROW 51011, 'Post-create column verification failed.', 1;

    IF (SELECT COUNT(*) FROM sys.key_constraints WHERE parent_object_id = @assignmentObjectId) <> 1
       OR NOT EXISTS (SELECT 1 FROM sys.key_constraints k JOIN sys.indexes i
            ON i.object_id = k.parent_object_id AND i.index_id = k.unique_index_id
            WHERE k.parent_object_id = @assignmentObjectId AND k.name = N'PK_tblUserBranch' AND k.type = N'PK'
            AND i.is_unique = 1 AND i.is_disabled = 0
            AND (SELECT COUNT(*) FROM sys.index_columns c WHERE c.object_id = i.object_id AND c.index_id = i.index_id AND c.key_ordinal > 0) = 2
            AND EXISTS (SELECT 1 FROM sys.index_columns c WHERE c.object_id = i.object_id AND c.index_id = i.index_id AND c.key_ordinal = 1 AND COL_NAME(c.object_id, c.column_id) = N'IdUser')
            AND EXISTS (SELECT 1 FROM sys.index_columns c WHERE c.object_id = i.object_id AND c.index_id = i.index_id AND c.key_ordinal = 2 AND COL_NAME(c.object_id, c.column_id) = N'IdBranch'))
        THROW 51012, 'Post-create primary key verification failed.', 1;

    IF (SELECT COUNT(*) FROM sys.default_constraints WHERE parent_object_id = @assignmentObjectId) <> 2
       OR NOT EXISTS (SELECT 1 FROM sys.default_constraints d WHERE d.parent_object_id = @assignmentObjectId
            AND d.name = N'DF_tblUserBranch_IsActive' AND COL_NAME(d.parent_object_id, d.parent_column_id) = N'IsActive'
            AND REPLACE(REPLACE(REPLACE(LOWER(d.definition), N'(', N''), N')', N''), N' ', N'') = N'1')
       OR NOT EXISTS (SELECT 1 FROM sys.default_constraints d WHERE d.parent_object_id = @assignmentObjectId
            AND d.name = N'DF_tblUserBranch_AssignedAtUtc' AND COL_NAME(d.parent_object_id, d.parent_column_id) = N'AssignedAtUtc'
            AND REPLACE(REPLACE(REPLACE(LOWER(d.definition), N'(', N''), N')', N''), N' ', N'') = N'sysutcdatetime')
        THROW 51013, 'Post-create default verification failed.', 1;

    IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = @assignmentObjectId) <> 2
       OR (SELECT COUNT(*) FROM sys.foreign_keys f WHERE f.parent_object_id = @assignmentObjectId
            AND f.is_disabled = 0 AND f.is_not_trusted = 0 AND f.delete_referential_action = 0 AND f.update_referential_action = 0
            AND ((f.name = N'FK_tblUserBranch_tblUser' AND f.referenced_object_id = OBJECT_ID(N'dbo.tblUser'))
              OR (f.name = N'FK_tblUserBranch_tblBranch' AND f.referenced_object_id = OBJECT_ID(N'dbo.tblBranch')))
            AND (SELECT COUNT(*) FROM sys.foreign_key_columns c WHERE c.constraint_object_id = f.object_id) = 1
            AND EXISTS (SELECT 1 FROM sys.foreign_key_columns c WHERE c.constraint_object_id = f.object_id
                AND ((f.name = N'FK_tblUserBranch_tblUser' AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'IdUser' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'IdUser')
                  OR (f.name = N'FK_tblUserBranch_tblBranch' AND COL_NAME(c.parent_object_id, c.parent_column_id) = N'IdBranch' AND COL_NAME(c.referenced_object_id, c.referenced_column_id) = N'IdBranch')))) <> 2
        THROW 51014, 'Post-create foreign key verification failed.', 1;

    IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id = @assignmentObjectId AND index_id > 0) <> 2
       OR NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = @assignmentObjectId
            AND i.name = N'IX_tblUserBranch_IdBranch_IsActive' AND i.type = 2 AND i.is_unique = 0
            AND i.is_disabled = 0 AND i.has_filter = 0
            AND (SELECT COUNT(*) FROM sys.index_columns c WHERE c.object_id = i.object_id AND c.index_id = i.index_id AND c.key_ordinal > 0) = 3
            AND NOT EXISTS (SELECT 1 FROM sys.index_columns c WHERE c.object_id = i.object_id AND c.index_id = i.index_id AND c.is_included_column = 1)
            AND EXISTS (SELECT 1 FROM sys.index_columns c WHERE c.object_id = i.object_id AND c.index_id = i.index_id AND c.key_ordinal = 1 AND COL_NAME(c.object_id, c.column_id) = N'IdBranch')
            AND EXISTS (SELECT 1 FROM sys.index_columns c WHERE c.object_id = i.object_id AND c.index_id = i.index_id AND c.key_ordinal = 2 AND COL_NAME(c.object_id, c.column_id) = N'IsActive')
            AND EXISTS (SELECT 1 FROM sys.index_columns c WHERE c.object_id = i.object_id AND c.index_id = i.index_id AND c.key_ordinal = 3 AND COL_NAME(c.object_id, c.column_id) = N'IdUser'))
        THROW 51015, 'Post-create index verification failed.', 1;
    IF EXISTS (SELECT 1 FROM dbo.tblUserBranch)
        THROW 51016, 'Expected the new assignment table to be empty.', 1;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
