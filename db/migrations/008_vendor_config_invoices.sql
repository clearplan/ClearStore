-- 008: vendor (JNI) contact/address, vendor-email tracking, and invoice tagging on order lines. ADDITIVE.
SET XACT_ABORT ON;

IF COL_LENGTH('dbo.ProductOffice','VendorEmail') IS NULL
    ALTER TABLE dbo.ProductOffice ADD
        VendorEmail  nvarchar(512) NULL,   -- one or more addresses, separated by ; or ,
        Address      nvarchar(200) NULL,
        City         nvarchar(100) NULL,
        [State]      nvarchar(50)  NULL,
        ZipCode      nvarchar(20)  NULL,
        Phone        nvarchar(40)  NULL;

IF COL_LENGTH('dbo.ProductOrder','VendorSentDate') IS NULL
    ALTER TABLE dbo.ProductOrder ADD
        VendorSentDate datetime2 NULL,
        VendorSentBy   nvarchar(256) NULL;

IF COL_LENGTH('dbo.ProductItem','VendorInvoice') IS NULL
    ALTER TABLE dbo.ProductItem ADD
        VendorInvoice      nvarchar(60) NULL,   -- JNI invoice number, or 'LEGACY' = deliberately not reconciled
        VendorInvoicedBy   nvarchar(256) NULL,
        VendorInvoicedDate datetime2 NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ProductItem_VendorInvoice' AND object_id = OBJECT_ID('dbo.ProductItem'))
    CREATE INDEX IX_ProductItem_VendorInvoice ON dbo.ProductItem (VendorInvoice) INCLUDE (ProductCartId, ProductInventoryId);
