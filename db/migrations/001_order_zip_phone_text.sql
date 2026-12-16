-- 001: store order zip code and phone number as text so leading zeros survive.
-- ADDITIVE + re-runnable. The legacy int/bigint columns stay (made nullable) so the
-- currently deployed app keeps working until the new build is live; drop them in a later migration.
SET XACT_ABORT ON;
BEGIN TRAN;

IF COL_LENGTH('dbo.ProductOrder','ZipCodeText') IS NULL
    ALTER TABLE dbo.ProductOrder ADD ZipCodeText nvarchar(10) NULL;
IF COL_LENGTH('dbo.ProductOrder','PhoneNumberText') IS NULL
    ALTER TABLE dbo.ProductOrder ADD PhoneNumberText nvarchar(20) NULL;
EXEC('ALTER TABLE dbo.ProductOrder ALTER COLUMN ZipCode int NULL');
EXEC('
UPDATE dbo.ProductOrder
SET ZipCodeText = CASE WHEN ZipCode BETWEEN 0 AND 99999
                       THEN RIGHT(''00000'' + CAST(ZipCode AS varchar(10)), 5)
                       ELSE CAST(ZipCode AS varchar(10)) END
WHERE ZipCodeText IS NULL AND ZipCode IS NOT NULL;

UPDATE dbo.ProductOrder
SET PhoneNumberText = CAST(PhoneNumber AS varchar(20))
WHERE PhoneNumberText IS NULL AND PhoneNumber IS NOT NULL;
');
COMMIT;

-- verify: SELECT COUNT(*) total, SUM(CASE WHEN ZipCodeText IS NULL THEN 1 ELSE 0 END) nozip FROM dbo.ProductOrder;
