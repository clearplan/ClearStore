-- 012: one visibility model. A product is "Shown in store" (Product.IsVisible, the master switch); a single size/colour
-- can be retired with ProductInventory.IsDiscontinued. The old per-variant IsVisible column is kept (not read by the new
-- build) so the previous build keeps working until the deploy. Also adds a per-product low-stock threshold. ADDITIVE.
SET XACT_ABORT ON;

IF COL_LENGTH('dbo.ProductInventory','IsDiscontinued') IS NULL
    ALTER TABLE dbo.ProductInventory ADD IsDiscontinued bit NOT NULL CONSTRAINT DF_ProductInventory_IsDiscontinued DEFAULT 0;

IF COL_LENGTH('dbo.Product','LowStockThreshold') IS NULL
    ALTER TABLE dbo.Product ADD LowStockThreshold int NULL;

-- variants that were hidden (or never set visible) are carried over as discontinued
EXEC('UPDATE dbo.ProductInventory SET IsDiscontinued = 1 WHERE IsDiscontinued = 0 AND (IsVisible = 0 OR IsVisible IS NULL)');
