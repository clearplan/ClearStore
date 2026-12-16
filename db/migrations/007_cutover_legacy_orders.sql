-- 007: DEPLOY-TIME script (run together with 003, right after the new build is live).
-- Every order that exists at cut-over is history: mark it Complete + legacy so none lands in the approval queue
-- or (later) the vendor-invoice queue. Confirmed with the store owner: no existing order is still pending.
UPDATE dbo.ProductOrder
SET Status = 1,
    IsLegacy = 1,
    CompletedBy = ISNULL(CompletedBy, 'legacy'),
    CompletedDate = ISNULL(CompletedDate, ISNULL(ModifiedDate, CreatedDate))
WHERE IsLegacy = 0;
