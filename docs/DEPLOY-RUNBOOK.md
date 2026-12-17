# ClearStore v2 – deploy runbook

Branch: `phase-0-foundations` (all phases 0–7). Nothing has been pushed or deployed yet.

## Already applied to the live database (additive; the current live build ignores them)
001 zip/phone as text · 002 vendor flag + stock columns · 005 admins/routing/settings/audit · 006 order workflow columns + statuses ·
008 vendor config + invoice columns · 009 JNI invoice history import (729 tagged, 258 LEGACY) · 010 FedEx shipments ·
011 pickups · 012 variant Discontinued + per-product low-stock threshold.

## Before deploying
1. Push the branch / open the PR and review it.
2. Entra: tenant-wide admin consent already exists for `GroupMember.Read.All`, `User.ReadBasic.All` and `Mail.Send`
   (verified 2026-12-17); nothing to do.
3. GitHub: secrets `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID` and an Entra federated credential for
   the repo (`.github/workflows/deploy.yml` is manual / workflow_dispatch only).
4. Decide about the committed secrets (connection string, client secret in `appsettings.json`) – still not rotated.

## Deploy, then immediately run (in this order)
0. Re-run the zip/phone backfill from `001` (the two `UPDATE ... WHERE ZipCodeText IS NULL` statements). The old app keeps
   writing only the legacy zip/phone columns, so any order placed before the deploy leaves the new text columns empty
   and the Orders page fails ("Data is Null") until they are filled. (Done once for order #739 on 2026-12-17.)
1. `003_cutover_release_cart_stock.sql` – releases stock held by open carts (stock is now taken at order submit) and
   syncs vendor availability.
2. `007_cutover_legacy_orders.sql` – marks every existing order Complete + legacy. Until this runs, the old orders
   show as "Submitted" and the sidebar shows 510 waiting for approval; the JNI queue stays empty.
3. Optional, after reviewing the rows: `004_zero_negative_stock.sql` (7 negative Westborough rows).

## After deploy
- Admin > Office locations: set JNI's order email(s) and address (approvals email JNI only its items).
- Admin > Users & access: add the people who approve / process / reconcile / see reports.
- Admin > Notifications: confirm who gets "Order submitted" etc.
- Admin > FedEx: re-enter the secret on the deployed site (it is encrypted per machine), Test connection, then make
  a sandbox label with address validation + pickup. Switch to Production only after FedEx validation.
- Check `/vendor-items` shows the 97 un-invoiced JNI lines and `/reports`.

## Known gaps
- Images are still stored in SQL (browser caching added); moving to Blob storage is not done.
- 19 duplicate stock lines (same product/size/color/office) are flagged on the stock grid but not merged.
- Order search is exact-text (typo tolerance only in the store, Products and Stock count).
- FedEx pickup request formats are unverified against the live sandbox.
