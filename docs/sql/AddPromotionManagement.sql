BEGIN TRANSACTION;
CREATE TABLE [tblPromotion] (
    [IdPromotion] int NOT NULL IDENTITY,
    [Code] nvarchar(50) COLLATE Latin1_General_100_CI_AS NOT NULL,
    [Name] nvarchar(200) NOT NULL,
    [Description] nvarchar(1000) NULL,
    [DiscountType] tinyint NOT NULL,
    [PercentValue] decimal(5,2) NULL,
    [FixedAmount] int NULL,
    [MinOrderAmount] int NOT NULL DEFAULT 0,
    [MaxDiscountAmount] int NULL,
    [ApplyToAllBranches] bit NOT NULL,
    [StartAtUtc] datetime2 NOT NULL,
    [EndAtUtc] datetime2 NOT NULL,
    [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
    [CreatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
    [UpdatedAtUtc] datetime2 NULL,
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_tblPromotion] PRIMARY KEY ([IdPromotion]),
    CONSTRAINT [CK_tblPromotion_Code] CHECK (LEN(LTRIM(RTRIM([Code]))) > 0),
    CONSTRAINT [CK_tblPromotion_Discount] CHECK (([DiscountType] = 1 AND [PercentValue] IS NOT NULL AND [PercentValue] > 0 AND [PercentValue] <= 100 AND [FixedAmount] IS NULL) OR ([DiscountType] = 2 AND [FixedAmount] IS NOT NULL AND [FixedAmount] > 0 AND [PercentValue] IS NULL AND [MaxDiscountAmount] IS NULL)),
    CONSTRAINT [CK_tblPromotion_MaxDiscountAmount] CHECK ([MaxDiscountAmount] IS NULL OR [MaxDiscountAmount] > 0),
    CONSTRAINT [CK_tblPromotion_MinOrderAmount] CHECK ([MinOrderAmount] >= 0),
    CONSTRAINT [CK_tblPromotion_Name] CHECK (LEN(LTRIM(RTRIM([Name]))) > 0),
    CONSTRAINT [CK_tblPromotion_Period] CHECK ([StartAtUtc] < [EndAtUtc])
);

CREATE TABLE [tblOrderPromotion] (
    [IdOrder] int NOT NULL,
    [IdPromotion] int NOT NULL,
    [IdBranchSnapshot] int NOT NULL,
    [PromotionCodeSnapshot] nvarchar(50) NOT NULL,
    [PromotionNameSnapshot] nvarchar(200) NOT NULL,
    [DiscountTypeSnapshot] tinyint NOT NULL,
    [PercentValueSnapshot] decimal(5,2) NULL,
    [FixedAmountSnapshot] int NULL,
    [MinOrderAmountSnapshot] int NOT NULL,
    [MaxDiscountAmountSnapshot] int NULL,
    [EligibleAmount] int NOT NULL,
    [DiscountAmount] int NOT NULL,
    [AppliedAtUtc] datetime2 NOT NULL,
    [QuoteExpiresAtUtc] datetime2 NOT NULL,
    [ConfirmedAtUtc] datetime2 NULL,
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_tblOrderPromotion] PRIMARY KEY ([IdOrder]),
    CONSTRAINT [CK_tblOrderPromotion_Code] CHECK (LEN(LTRIM(RTRIM([PromotionCodeSnapshot]))) > 0),
    CONSTRAINT [CK_tblOrderPromotion_ConfirmedAt] CHECK ([ConfirmedAtUtc] IS NULL OR [ConfirmedAtUtc] >= [AppliedAtUtc]),
    CONSTRAINT [CK_tblOrderPromotion_Discount] CHECK (([DiscountTypeSnapshot] = 1 AND [PercentValueSnapshot] IS NOT NULL AND [PercentValueSnapshot] > 0 AND [PercentValueSnapshot] <= 100 AND [FixedAmountSnapshot] IS NULL) OR ([DiscountTypeSnapshot] = 2 AND [FixedAmountSnapshot] IS NOT NULL AND [FixedAmountSnapshot] > 0 AND [PercentValueSnapshot] IS NULL AND [MaxDiscountAmountSnapshot] IS NULL)),
    CONSTRAINT [CK_tblOrderPromotion_DiscountAmount] CHECK ([DiscountAmount] > 0 AND [DiscountAmount] <= [EligibleAmount]),
    CONSTRAINT [CK_tblOrderPromotion_EligibleAmount] CHECK ([EligibleAmount] > 0 AND [MinOrderAmountSnapshot] >= 0 AND [EligibleAmount] >= [MinOrderAmountSnapshot]),
    CONSTRAINT [CK_tblOrderPromotion_MaxDiscountAmount] CHECK ([MaxDiscountAmountSnapshot] IS NULL OR ([MaxDiscountAmountSnapshot] > 0 AND [DiscountAmount] <= [MaxDiscountAmountSnapshot])),
    CONSTRAINT [CK_tblOrderPromotion_Name] CHECK (LEN(LTRIM(RTRIM([PromotionNameSnapshot]))) > 0),
    CONSTRAINT [CK_tblOrderPromotion_QuotePeriod] CHECK ([QuoteExpiresAtUtc] > [AppliedAtUtc]),
    CONSTRAINT [FK_tblOrderPromotion_tblBranch_IdBranchSnapshot] FOREIGN KEY ([IdBranchSnapshot]) REFERENCES [tblBranch] ([IdBranch]) ON DELETE NO ACTION,
    CONSTRAINT [FK_tblOrderPromotion_tblOrder_IdOrder] FOREIGN KEY ([IdOrder]) REFERENCES [tblOrder] ([IdOrder]) ON DELETE NO ACTION,
    CONSTRAINT [FK_tblOrderPromotion_tblPromotion_IdPromotion] FOREIGN KEY ([IdPromotion]) REFERENCES [tblPromotion] ([IdPromotion]) ON DELETE NO ACTION
);

CREATE TABLE [tblPromotionBranch] (
    [IdPromotion] int NOT NULL,
    [IdBranch] int NOT NULL,
    CONSTRAINT [PK_tblPromotionBranch] PRIMARY KEY ([IdPromotion], [IdBranch]),
    CONSTRAINT [FK_tblPromotionBranch_tblBranch_IdBranch] FOREIGN KEY ([IdBranch]) REFERENCES [tblBranch] ([IdBranch]) ON DELETE NO ACTION,
    CONSTRAINT [FK_tblPromotionBranch_tblPromotion_IdPromotion] FOREIGN KEY ([IdPromotion]) REFERENCES [tblPromotion] ([IdPromotion]) ON DELETE NO ACTION
);

CREATE INDEX [IX_tblOrderPromotion_IdBranchSnapshot] ON [tblOrderPromotion] ([IdBranchSnapshot]);

CREATE INDEX [IX_tblOrderPromotion_IdPromotion] ON [tblOrderPromotion] ([IdPromotion]);

CREATE UNIQUE INDEX [IX_tblPromotion_Code] ON [tblPromotion] ([Code]);

CREATE INDEX [IX_tblPromotionBranch_IdBranch_IdPromotion] ON [tblPromotionBranch] ([IdBranch], [IdPromotion]);

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261123035539_AddPromotionManagement', N'9.0.5');

COMMIT;
GO

