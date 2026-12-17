-- 004: OPTIONAL data fix, run after review. Sets negative Westborough quantities to 0.
-- Rows at time of writing: 147,149,412,588,597,601,1154 (see docs). Edit the IN list if counts were corrected by hand.
UPDATE i SET i.Quantity = 0
FROM dbo.ProductInventory i
JOIN dbo.ProductOffice o ON o.ProductOfficeId = i.ProductOfficeId AND o.IsVendor = 0
WHERE i.Quantity < 0;
