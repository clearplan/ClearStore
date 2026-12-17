-- 013: orders placed before the approval workflow were already sent to the vendor (JNI) by the old process.
-- Mark them as sent so the order page stops saying "The JNI items have not been emailed". VendorSentDate = the order date,
-- VendorSentBy = 'legacy'. Only legacy orders that contain vendor items and have no sent date; new orders (e.g. #739) are untouched.
UPDATE o
SET o.VendorSentDate = ISNULL(o.CreatedDate, GETUTCDATE()),
    o.VendorSentBy = 'legacy'
FROM dbo.ProductOrder o
WHERE o.IsLegacy = 1
  AND o.VendorSentDate IS NULL
  AND EXISTS (SELECT 1
              FROM dbo.ProductItem pi
              JOIN dbo.ProductInventory i ON i.ProductInventoryId = pi.ProductInventoryId
              JOIN dbo.ProductOffice f ON f.ProductOfficeId = i.ProductOfficeId AND f.IsVendor = 1
              WHERE pi.ProductCartId = o.ProductCartId);
