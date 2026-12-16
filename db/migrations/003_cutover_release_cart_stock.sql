-- 003: DEPLOY-TIME script. Run immediately AFTER the new build is live (not before).
-- The previous build subtracted stock at add-to-cart; the new build subtracts at order submit.
-- 1) give back stock held by currently open carts (Westborough rows only; vendors have no counts)
-- 2) sync vendor availability from the old "quantity 0 = unavailable" convention.
SET XACT_ABORT ON;
BEGIN TRAN;

UPDATE i
SET i.Quantity = ISNULL(i.Quantity, 0) + h.Units
FROM dbo.ProductInventory i
JOIN dbo.ProductOffice o ON o.ProductOfficeId = i.ProductOfficeId AND o.IsVendor = 0
JOIN (SELECT pi.ProductInventoryId, SUM(pi.Quantity) Units
      FROM dbo.ProductItem pi
      JOIN dbo.ProductCart c ON c.ProductCartId = pi.ProductCartId AND c.Status = 1
      WHERE pi.ProductInventoryId IS NOT NULL
      GROUP BY pi.ProductInventoryId) h ON h.ProductInventoryId = i.ProductInventoryId;

UPDATE i
SET i.IsAvailable = CASE WHEN ISNULL(i.Quantity, 0) > 0 THEN 1 ELSE 0 END
FROM dbo.ProductInventory i
JOIN dbo.ProductOffice o ON o.ProductOfficeId = i.ProductOfficeId AND o.IsVendor = 1;

COMMIT;
-- Negative Westborough rows are reviewed separately: see db/migrations/004_zero_negative_stock.sql
