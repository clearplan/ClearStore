-- 006: order approval workflow. ADDITIVE; the previous build only reads Status names.
-- Status ids: 1 Complete (was "Processed"), 2 Submitted (was "Pending"), 3 Approved, 4 Rejected, 5 Cancelled.
SET XACT_ABORT ON;

IF COL_LENGTH('dbo.ProductOrder','ApprovedBy') IS NULL
BEGIN
    ALTER TABLE dbo.ProductOrder ADD
        ApprovedBy     nvarchar(256) NULL,
        ApprovedDate   datetime2 NULL,
        RejectedBy     nvarchar(256) NULL,
        RejectedDate   datetime2 NULL,
        RejectionNote  nvarchar(max) NULL,
        CancelledBy    nvarchar(256) NULL,
        CancelledDate  datetime2 NULL,
        CompletedBy    nvarchar(256) NULL,
        CompletedDate  datetime2 NULL,
        IsLegacy       bit NOT NULL CONSTRAINT DF_ProductOrder_IsLegacy DEFAULT 0;
END

EXEC('
UPDATE dbo.ProductOrderStatusCategory SET Name = ''Complete'' WHERE Id = 1;
UPDATE dbo.ProductOrderStatusCategory SET Name = ''Submitted'' WHERE Id = 2;
SET IDENTITY_INSERT dbo.ProductOrderStatusCategory ON;
IF NOT EXISTS (SELECT 1 FROM dbo.ProductOrderStatusCategory WHERE Id = 3) INSERT dbo.ProductOrderStatusCategory (Id, Name) VALUES (3, ''Approved'');
IF NOT EXISTS (SELECT 1 FROM dbo.ProductOrderStatusCategory WHERE Id = 4) INSERT dbo.ProductOrderStatusCategory (Id, Name) VALUES (4, ''Rejected'');
IF NOT EXISTS (SELECT 1 FROM dbo.ProductOrderStatusCategory WHERE Id = 5) INSERT dbo.ProductOrderStatusCategory (Id, Name) VALUES (5, ''Cancelled'');
SET IDENTITY_INSERT dbo.ProductOrderStatusCategory OFF;
');
