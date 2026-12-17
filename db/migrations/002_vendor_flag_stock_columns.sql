-- 002: vendor flag + availability + stock-deducted marker.
-- ADDITIVE and safe to run while the previous app version is live (it ignores the new columns).
SET XACT_ABORT ON;
BEGIN TRAN;

IF COL_LENGTH('dbo.ProductOffice','IsVendor') IS NULL
    ALTER TABLE dbo.ProductOffice ADD IsVendor bit NOT NULL CONSTRAINT DF_ProductOffice_IsVendor DEFAULT 0;
IF COL_LENGTH('dbo.ProductInventory','IsAvailable') IS NULL
    ALTER TABLE dbo.ProductInventory ADD IsAvailable bit NOT NULL CONSTRAINT DF_ProductInventory_IsAvailable DEFAULT 1;
IF COL_LENGTH('dbo.ProductItem','StockDeducted') IS NULL
    ALTER TABLE dbo.ProductItem ADD StockDeducted bit NOT NULL CONSTRAINT DF_ProductItem_StockDeducted DEFAULT 0;
COMMIT;

-- (separate batch so the new columns exist)
EXEC('UPDATE dbo.ProductOffice SET IsVendor = 1 WHERE RTRIM(Location) = ''JNI''');

-- Inventory rows pointing at a deleted office (4) are legacy Westborough stock: retag only, quantities untouched.
EXEC('UPDATE dbo.ProductInventory SET ProductOfficeId = 1
      WHERE ProductOfficeId IS NOT NULL
        AND NOT EXISTS (SELECT 1 FROM dbo.ProductOffice o WHERE o.ProductOfficeId = dbo.ProductInventory.ProductOfficeId)');
