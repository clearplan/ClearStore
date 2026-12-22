-- 014: which color a product photo shows, so the vendor email can use the matching picture. ADDITIVE; NULL = not tagged.
SET XACT_ABORT ON;

IF COL_LENGTH('dbo.ProductImage','ProductColorId') IS NULL
    ALTER TABLE dbo.ProductImage ADD ProductColorId int NULL;
