# ClearStore v2 — Design Proposal (DRAFT for review, nothing implemented)

Baseline: repo `master` @ `5e63ee6`. Live app = `2e91944` (4 commits behind). Plan: publish master first so we start from a known state.

## 0. What I found in the current code (drives the design)

| Area | Today |
|---|---|
| Stock | `ProductInventory` = one row per product × size × color × **office**; has `Quantity`, `IsVisible`, and an **unused `Threshold` column**. |
| Stock decrement | Happens at **add-to-cart** (`HomeController.Details` POST: `Quantity -= n`) with **no stock check** -> negative qty. There is no cart-removal/expiry that I could find, so abandoned or rejected carts never give stock back. |
| Visibility | `Product.IsVisible` **and** `ProductInventory.IsVisible` (per variant). Storefront requires both + `Quantity > 0`. |
| Offices | `ProductOffice(Location, CanShip)`. JNI is just a row; nothing marks it as a vendor. |
| Orders | `ProductOrder` has a status FK but the flow is only "placed". Email is sent **inside the DB transaction** as the *signed-in user* (`Me.SendMail`) with all images embedded. Recipients are partly hardcoded in the controller. |
| Order address | `ZipCode` is `int` and `PhoneNumber` is `long` -> **leading zeros are lost** (e.g. 01581 Westborough -> 1581). Must be fixed before FedEx. |
| Images | Stored as blobs in SQL (`ImageData`). The Inventory page is ~1.4 MB of HTML; Orders page ~330 KB for 617 rows. |
| Auth | Entra groups hard-coded in `PermissionGroup`; two policies (`administrators`, `storeadmins`). |
| Build/deploy | Visual Studio Web Deploy. No version stamping, which is how the live/repo drift went unnoticed. |
| Schema | No EF migrations in the repo; DB schema is managed outside source control. |
| Secrets | SQL password + client secret committed in `appsettings.json` (rotate; move to App Service settings / Key Vault / managed identity). |

## 1. Target data model (additions)

- `ProductOffice`: + `IsVendor`, `VendorEmail`, `ContactName`, `Address/City/State/Zip/Phone`. JNI = vendor office. Vendor stock is treated as **unlimited** (no qty check, no decrement).
- `ProductOrder`: statuses `Submitted -> Approved | Rejected -> Processing -> Shipped -> Complete` (+ `Cancelled`); `ApprovedBy/Date`, `RejectedBy/Date/Note`, `ShipWeightLbs` (nullable override), `FedExTracking`, `LabelBlobPath`, `VendorEmailSentDate`; `ZipCode`/`PhoneNumber` -> string.
- Vendor order lines: `VendorInvoice(Id, VendorOfficeId, InvoiceNumber, InvoiceDate, EnteredBy)` and `ProductItem.VendorInvoiceId` (nullable). A "JNI line" = an order line whose inventory row belongs to a vendor office. Un-invoiced = JNI line, order Approved+, `VendorInvoiceId IS NULL`. History import goes into the same shape (needs your spreadsheet columns).
- `StoreAdmin(UserObjectId, UPN, DisplayName, capability flags, AddedBy/Date)`.
- `NotificationRoute(EventType, RecipientType[User|Group|Address], Recipient, IsActive)` – replaces hardcoded emails and the single group.
- `StoreSetting(Key, Value)` – global low-stock threshold, default weight (5 lb), ship-from address, etc.
- `Product.LowStockThreshold` (nullable override). Variant-level `ProductInventory.Threshold` already exists. Precedence: variant > product > global.
- `AuditLog(Who, When, Entity, Action, Before/After)` – at minimum inventory quantity changes and order status changes.

## 2. Order workflow

1. User checks out -> order `Submitted`. Stock check + decrement happen here, atomically (see Q3). Short email to approvers: itemized list (no images), who, ship-to, **link**.
2. Approver (capability *Approve orders*) opens the link: **Approve** or **Reject (note required)**.
   - Reject: stock returned, requester emailed with the note, order closed.
   - Approve: order -> `Processing`. If it has vendor lines, one email to the vendor (JNI) listing **only** vendor lines + ship-to; stamp `VendorEmailSentDate` (button to re-send). Warehouse (Westborough) lines proceed to the label step.
3. Processor (capability *Process orders*): enter/override weight (default 5 lb) -> **Create FedEx label** -> PDF stored in Blob, tracking saved, order -> `Shipped`; tracking emailed to requester.
4. Mixed orders show two groups on the order page: "Ships from Westborough" and "Ships from JNI".

Concurrency: order/approval actions are idempotent and check current status (two admins can't double-approve).

## 3. JNI invoice reconciliation (`/vendor-items`)

- Default view: un-invoiced JNI lines (order #, date, requester, product/size/color, qty, order age).
- Fast tagging: tick rows (or "select all on page") -> type invoice number once -> **Apply**; inline edit for a single row; un-tag/undo.
- Filter chips: *Un-invoiced* (default) | *Invoiced* | *All*, date range, invoice #. Search box. CSV export. Aging highlight (> N days un-invoiced).
- One-time import of the spreadsheet history (script + preview/dry-run screen).

## 4. FedEx labels

Yes, there is an API: the **FedEx Ship API (REST)** at developer.fedex.com. OAuth2 client-credentials (API key + secret) -> `POST /ship/v1/shipments` with ship-from, ship-to, service type, package weight, and **your corporate account number as payor**; the response contains the label as a base64 PDF plus tracking number. Needs: a FedEx developer project with the Ship API enabled, the corporate account linked to it, sandbox first, then production keys (FedEx may require label review for production). I'll store keys in Key Vault/App Settings, never in the repo. Scope: single-package, weight only (default 5 lb, per-order override), residential flag defaulting to true, service/signature as admin settings. Also available later: address validation, rate quote, tracking status, pickup scheduling. (I'll confirm current endpoint/field details against FedEx docs during build.)

## 5. Layout, profile menu, version

- Remove the vertical `cp-toolbar` strip. The sidebar toggle moves into the header, left of the logo (hamburger). Header right: cart.
- Avatar (initials fallback) opens a menu: user name/email, **My orders**, **Sign out**, build version + short commit (selectable text). Photo from Graph via a cached `/api/photo/me` proxy, same pattern as org-app (`/api/photo/{id}`, 12 h cache incl. negative cache). Needs `User.Read` only (already granted).
- Version stamping like org-app: deploy workflow passes `-p:VersionPrefix=1.x.<run_number>` and `SourceRevisionId=<sha>`; shown as `1.4.87 (a1b2c3d)`. This needs the build to run in **GitHub Actions** (see Q8) – it also gives an auditable record of what's live.
- `/my-orders`: the user's own orders with status, items, tracking number, note on rejection, cancel while `Submitted`.

## 6. Font flash — diagnosis

Fonts (IBM Plex Sans/Mono, DM Sans) load from **Google Fonts** on every navigation with `display=swap`; `--type-sans: 'IBM Plex Sans'` has **no fallback stack** (the `var(--type-sans, system-ui…)` fallback never applies because the variable *is* defined), so until the web font arrives Edge paints the browser default serif. Fix: self-host the woff2 files (only used weights, drop DM Sans/Inter if unused), `<link rel=preload>`, `font-display: swap` with a metric-matched fallback (`size-adjust`) and a real fallback stack in both variables. I'll reproduce in Edge first and verify after.

## 7. Products vs Product Inventory — why both, and a better layout

Two different things: **Product** = catalog (name, description, images, gender, apparel, color category, storefront on/off). **Inventory** = stock per variant (size × color × office). The *data* split is right (a product has many variants). The *routes/screens* don't need to be split.

Proposal: one admin area **Catalog**, one row per product:
- **Product list** (dense table, thumbnail, name, total stock, #variants, low-stock badge, status). Search + filters (apparel/non-apparel, office, low stock, hidden, out of stock).
- **Row expand / product page, "Stock" tab**: a **matrix** (rows = sizes, columns = colors, cell = qty) per office, with number inputs and +/- steppers, **autosave on blur** (existing API), Tab-key moves across cells, changed cells highlighted, last-saved indicator. Non-apparel = single qty line. Vendor office shows "Vendor-fulfilled" instead of a number.
- **Quick count mode** (`/catalog/stock`): flat spreadsheet-style grid, one line per variant, grouped by product, for fast cycle counts; keyboard-only; filter by office.
- "Details" tab holds the text/images fields currently in Product Edit.

**Visibility confusion — proposal:** one master switch on the product ("Shown in store"). Drop the variant-level switch from the UI; a variant is purchasable if `qty > 0` (or vendor). If you need to retire a single size/color, set a "Discontinued" flag on the variant. The UI always shows an *effective status* badge ("Hidden — product is hidden" / "Out of stock" / "Visible"). Existing variant `IsVisible=false` rows get migrated to Discontinued.

## 8. Permissions and routing

Capabilities (flags per user): **Manage catalog & inventory**, **Approve orders**, **Process orders** (vendor email, FedEx), **Reconcile vendor invoices**, **View reports**, **Manage store admins**, **Manage settings & notification routing**.
- Entra security group `AppStoreAdmins` stays as the *coarse gate*; `AppAdministrators` = super-admin (all capabilities).
- Capabilities live in the DB (`StoreAdmin`). Any user with *Manage store admins* can add people (Graph people-picker search), toggle capabilities, remove. Everything audited.
- Implementation: policy per capability + a handler reading `StoreAdmin`; sidebar and buttons render by capability. (Needs `User.ReadBasic.All` for the picker.)
- **Notification routing** page: per event (*Order submitted, Order approved, Order rejected, Order shipped, Low stock, Vendor order sent*) choose recipients: users, Entra groups, or plain addresses; enable/disable. Replaces the hardcoded addresses and the group lookup (also removes the "Insufficient privileges" dependency on `GroupMember.Read.All` if you route to individual users).

## 9. Stock integrity (negative quantity bug)

- Add to cart: server validates `requested + already-in-cart <= available`; UI shows "Only N left" and caps the quantity input. Vendor rows skip the check.
- Decrement uses an atomic conditional update (`WHERE Quantity >= @n`) so two users can't oversell concurrently; re-validated at order submit.
- Per Q3, I recommend moving the decrement from add-to-cart to submit (with cart shown as "not reserved"), and restoring stock on rejection/cancel. Add cart item remove/edit-qty.
- One-time data fix: list existing negative-qty rows for you to correct.

## 10. Reports (`/reports`, capability *View reports*, all CSV-exportable)

Requested: orders per person (all-time top + current year), orders per year (this year vs previous 4), products by popularity (most/least ordered, **including never-ordered**).
My suggestions: orders & units by month (seasonality, with YoY line); **low inventory** (threshold rules above, with "set threshold" inline); JNI **un-invoiced aging** and invoiced totals by month; approval turnaround & rejection rate (with reasons); order-to-ship time; orders by ship-to state/office; dead stock (stock > 0, no orders in 12 mo); stock-outs/near-stock-outs; repeat vs one-time orderers; average items per order; units by size/color (helps buying). Cost/spend reports would need a unit-cost field – optional.

## 11. Search

- **Storefront** (Home/Apparel/Non-apparel): client-side fuzzy (Fuse.js, ~6 KB gz) over name/description/gender/category already on the page; instant, typo-tolerant, highlights matches, "no results" state, keeps the apparel filter.
- **Admin lists**: same component. For long lists (Orders 617+ rows and growing, Inventory) I'd add **server-side paging + search** (name, order #, requester, city, product) so pages stay small; fuzzy tolerance applied to the loaded page and to name fields via client index. Products (≈130) can be fully client-side.

## 12. Other suggestions

User-facing: order status page + email on approve/reject/ship; cancel while pending; "out of stock"/"only N left" messaging; saved shipping address; product sort (newest/name); size/color availability shown before add; mobile-friendly layout/accessibility pass; fix "appparel" typo; order confirmation page with summary.
Admin/ops: **move product images out of SQL** to Blob + generated thumbnails + lazy loading (big page-weight win); audit log + stock-adjustment history; bulk CSV import/export of inventory; duplicate-product action; "save & next" editing; reorder/low-stock emails; health check endpoint; App Insights dashboards (already enabled); EF migrations or SQL scripts under source control; automated tests for stock/order rules; secrets rotation and Key Vault/managed identity for SQL; GitHub Actions deploy with version stamp.

## 13. Suggested phases (each independently shippable)

0. **Foundations**: publish master; rotate/move secrets; GH Actions deploy + version stamp; zip/phone to string; font fix; layout + avatar menu + My orders.
1. **Stock integrity** (negative qty, cart edit/remove, atomic decrement, data cleanup).
2. **Permissions + notification routing + settings** (prerequisite for approval).
3. **Approval workflow** + simplified emails + rejection notes.
4. **JNI**: vendor office config, vendor email, `/vendor-items` reconciliation, history import.
5. **FedEx** labels.
6. **Catalog/inventory redesign** + visibility cleanup + search everywhere.
7. **Reports** incl. low-stock.

## 14. Open questions

### Decided (all answers incorporated)
- JNI ships **direct to the customer**; FedEx labels cover Westborough items only. Orders can be mixed (257 of 617 historical orders already are).
- JNI quantities are tokens -> `ProductOffice.IsVendor = true` for JNI; vendor rows are **excluded from all quantity counts, checks, decrements, low-stock and "out of stock" logic**. Their qty column is ignored (set to NULL in migration). Item availability for vendor rows is a simple on/off (**Available** flag), replacing today's trick of setting qty 0.
- Emails are sent **as the acting user** (delegated `Mail.Send`, as today). Email is moved out of the DB transaction; a failed send shows a banner and a **Resend** button, and is logged on the order.
- Stock decremented **at order submit**; restored on reject/cancel. Open carts no longer hold stock (28 open carts currently hold 61 units - released by the migration).
- Entra group = gate; per-user capabilities in DB; `AppAdministrators` = all capabilities.
- Any admin with *Approve orders* may approve **any** order, including their own. No auto-approve.
- Rejected orders are final; requester must submit a new order (rejection note emailed; shown in My orders).
- Invoice reconciliation requirement: associate each ordered JNI item with a JNI invoice number so we can spot billing for items we didn't order. Core UI = filterable list + quick bulk invoice tagging (section 3). Optional "invoice view" (all lines on one invoice, count/qty) to compare to the JNI invoice.
- Avatar menu: **far right, next to the cart** (as org-app). Hamburger moves into the header at the far left beside the logo.
- Deploy moves to **GitHub Actions** (OIDC to Azure) with version + commit stamp.
- Low stock: **per variant** (per product for non-variant items); in-app report only, no email digest. Precedence variant > product > global.
- Secrets: **not rotating now** (your call). I will still stop reading them from the repo file in new code where practical (config binding is unchanged), and will not add any new secrets to the repo. Reminder logged as a risk in section 0.
- DB: SQL migration scripts in `/db/migrations` (numbered, idempotent, re-runnable), applied to the live DB directly; no staging. Every migration is preceded by a full export/backup point (Azure SQL automated PITR is available; I'll note the restore time before each run) and is additive-first so the live app keeps working during rollout.
- FedEx: no developer account yet. Build against a **settings table** you manage in the admin UI, with a sandbox/production toggle. Label button is disabled until configured. See section 4 addendum.

### New statuses
Existing: `1 Processed`, `2 Pending`. Proposed (renumbered by name, keeping ids 1 and 2 for compatibility): **1 Complete** (was Processed), **2 Submitted** (was Pending), **3 Approved**, **4 Processing**, **5 Shipped**, **6 Rejected**, **7 Cancelled**. Simplification if you prefer fewer: Submitted -> Approved -> Complete, plus Rejected/Cancelled; "Processing/Shipped" derived from vendor-email-sent and tracking number. (Recommended: the simple set; the extra states can be derived.)

### Findings from the live database (read-only)
- **Legacy backfill is essential.** 510 of 617 orders are `Pending` (every order since Oct 2022, only 107 ever marked Processed). Only ~50 were placed in the last 90 days. If left alone they would flood the approval queue, and 1,084 historical JNI lines would flood the un-invoiced list. Migration: orders **before a go-live cut-off date you choose** -> `Complete`, flagged `IsLegacy` (excluded from approval queue and from "un-invoiced" unless imported from the spreadsheet as un-invoiced). Orders in the last ~90 days that may still be open: I'll list them for you to confirm individually.
- **Inventory data issues**: 7 Westborough rows are negative (min -27); 99 inventory rows have **no office** (qty ~10,000, all hidden - legacy); 537 historical order lines point at those office-less rows (so they cannot be classified as JNI vs Westborough without a rule - proposal: treat as legacy/Westborough); JNI has 640 rows with token quantities up to 10,002, 76 set to 0 (=effectively "unavailable"); 74 JNI rows have `Threshold = 0`; 4 products have no inventory rows.
- **Visibility conflicts today**: 686 variants visible under visible products (fine); **77 variants hidden under visible products** (deliberate "retire this size/color"?); **31 variants visible under hidden products** (the confusing case - the product flag wins, so these look "on" in the inventory screen but never show in the store). Migration plan: variant hidden under visible product -> `Discontinued`; the 31 are reported to you, no change needed since the product master switch wins.
- **Data quality**: 89 orders have a zip that lost its leading zero (will be repaired to 5 digits where state is known, e.g. MA/CT/NH/NJ - list shown for review); 354 orders have no phone; 5 have no email; 239 distinct requesters by email (orders-per-person report keys on email; names via Graph, falling back to the order recipient).
- **Integrity**: only 3 foreign keys exist in the whole database. Migration adds FKs (after cleaning orphans) and indexes on the columns used by the reports and search.
- **Images**: 225 images = 43 MB in SQL. Phase 6 moves them to Blob with thumbnails.

### Remaining small questions (can be decided at approval)
a. **Go-live cut-off date** for legacy orders (default: everything before the day we deploy Phase 3, except orders in the last 90 days which I list for you).
b. **FedEx secrets storage**: settings table in the admin UI holds non-secret values (account #, ship-from, service, label format, default weight, sandbox flag). For the API key/secret I recommend storing them **encrypted in that table** (ASP.NET Data Protection, key ring persisted in Blob) with the UI only ever showing "configured". Alternative: App Service settings. Default = encrypted in table, as you asked for table-managed.
c. **Office-less legacy order lines (537)**: treat as Westborough/legacy (default) - OK?
d. **Status set**: simple (default) or the full 7-state set?
e. Spreadsheet import: send me the file (path) when ready; I'll build a preview/dry-run importer matching on order # + product + size/color + qty, and report any rows that don't match an order.

### Final answers (round 3)
- **Legacy orders:** all existing orders -> `Processed`/Complete (none are actually pending). No approval-queue backfill needed; legacy flag still set so they stay out of the un-invoiced list until the spreadsheet import.
- **Office-less order lines:** retag as Westborough; **no quantity changes**.
- **Status set:** simple set (Submitted, Approved, Complete + Rejected, Cancelled).
- **FedEx:** encrypted in settings table. Phase 5 is optional and last; skip if setup is not worth it.
- **Spreadsheet history:** provided later; applied by a direct DB update script.
- **Approved to build per phases 0-7** once the user says go.
