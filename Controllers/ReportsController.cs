using ClearStore.Data;
using ClearStore.Models;
using ClearStore.Security;
using ClearStore.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text;

namespace ClearStore.Controllers
{
    public record ReportCell(string Text, string? Href = null, double? Number = null, string? Css = null);

    public class ReportTable
    {
        public string? Title { get; set; }
        public string? Note { get; set; }
        public List<string> Columns { get; set; } = new();
        public List<List<ReportCell>> Rows { get; set; } = new();
        /// <summary>Index of a numeric column to draw as a bar.</summary>
        public int? BarColumn { get; set; }
        /// <summary>How many rows to show on screen (the CSV always has all of them).</summary>
        public int ScreenLimit { get; set; } = 500;
    }

    public record ReportInfo(string Key, string Title, string Description);

    public class ReportPreview
    {
        public required ReportInfo Info { get; set; }
        public string Headline { get; set; } = "";
        public string? Sub { get; set; }
        public string Kind { get; set; } = "stat";               // bars | spark | stat
        public List<(string Label, double Value, string Text)> Bars { get; set; } = new();
        public List<(string Label, double Value)> Series { get; set; } = new();
    }

    public record ReportFilter(string Name, string Label, List<(string Value, string Text)> Options, string Selected);

    public class ReportModel
    {
        public string Key { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public List<ReportFilter> Filters { get; set; } = new();
        public List<ReportTable> Tables { get; set; } = new();
        public List<string> Summary { get; set; } = new();
        public string? Footnote { get; set; }
    }

    [Authorize(Policy = Policies.Reports)]
    [Route("reports")]
    public class ReportsController : Controller
    {
        private readonly StoreContext _context;
        private readonly SettingsService _settings;

        public ReportsController(StoreContext context, SettingsService settings)
        {
            _context = context;
            _settings = settings;
        }

        public static readonly ReportInfo[] Catalog =
        {
            new("people", "Orders per person", "Who orders the most – all time or for a year (by the person who placed the order)."),
            new("years", "Orders per year", "This year against the previous four, with a month-by-month grid."),
            new("products", "Product popularity", "Most ordered, least ordered, and products nobody has ever ordered."),
            new("lowstock", "Low inventory", "Everything low, out of stock or negative, and products that are shown but can't be ordered."),
            new("jni", "JNI invoicing", "Items JNI hasn't invoiced yet (with age) and invoice counts by month."),
            new("approvals", "Approvals", "How fast orders are approved and completed, and rejections with reasons."),
            new("states", "Orders by state", "Where orders ship, plus repeat vs one-time requesters."),
            new("sizes", "Sizes and colors", "Units ordered by size and color – useful when buying stock."),
            new("deadstock", "Dead stock", "Products in stock that haven't been ordered in the last 12 months."),
        };

        private static string Money(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
        private static string D(DateTime? d) => d?.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) ?? "";
        private static ReportCell T(string s, string? href = null) => new(s, href);
        private static ReportCell N(int n) => new(Money(n), null, n, "num");
        private static ReportCell Pct(double p) => new(p.ToString("0.#", CultureInfo.InvariantCulture) + "%", null, p, "num");

        // ---------- shared data ----------

        private record OrderRow(int Id, DateTime? Created, string Person, string? Recipient, string? State, int Status, DateTime? ApprovedDate, DateTime? CompletedDate, DateTime? RejectedDate, string? RejectionNote, bool Legacy);
        private record LineRow(int OrderId, DateTime? Created, string Person, string? State, int ProductId, string Product, string? Size, string? Color, int Qty);

        /// <summary>Orders that count as "ordered": not rejected or cancelled, and a cart submitted twice counts once.</summary>
        private List<OrderRow>? _orders;
        private List<LineRow>? _lines;

        private async Task<List<OrderRow>> LoadOrdersAsync() => _orders ??= await QueryOrdersAsync();
        private async Task<List<LineRow>> LoadLinesAsync() => _lines ??= await QueryLinesAsync();

        private async Task<List<OrderRow>> QueryOrdersAsync()
        {
            var counted = new[] { OrderStatus.Submitted, OrderStatus.Approved, OrderStatus.Complete };
            var raw = await _context.ProductOrders.AsNoTracking()
                .Where(o => o.StatusId != null && counted.Contains(o.StatusId.Value)
                            && !_context.ProductOrders.Any(o2 => o2.ProductCartId == o.ProductCartId && o2.ProductOrderId < o.ProductOrderId))
                .Select(o => new { o.ProductOrderId, o.CreatedDate, o.Email, o.Recipient, o.State, Status = o.StatusId!.Value, o.ApprovedDate, o.CompletedDate, o.RejectedDate, o.RejectionNote, o.IsLegacy })
                .ToListAsync();
            return raw.Select(o => new OrderRow(o.ProductOrderId, o.CreatedDate, (string.IsNullOrWhiteSpace(o.Email) ? (o.Recipient ?? "(unknown)") : o.Email).Trim().ToLowerInvariant(),
                o.Recipient?.Trim(), o.State?.Trim().ToUpperInvariant(), o.Status, o.ApprovedDate, o.CompletedDate, o.RejectedDate, o.RejectionNote, o.IsLegacy)).ToList();
        }

        private async Task<List<LineRow>> QueryLinesAsync()
        {
            var counted = new[] { OrderStatus.Submitted, OrderStatus.Approved, OrderStatus.Complete };
            var raw = await (from o in _context.ProductOrders.AsNoTracking()
                             where o.StatusId != null && counted.Contains(o.StatusId.Value)
                                   && !_context.ProductOrders.Any(o2 => o2.ProductCartId == o.ProductCartId && o2.ProductOrderId < o.ProductOrderId)
                             join pi in _context.ProductItems.AsNoTracking() on o.ProductCartId equals pi.ProductCartId
                             select new
                             {
                                 o.ProductOrderId, o.CreatedDate, o.Email, o.Recipient, o.State, pi.ProductId,
                                 Product = pi.Product != null ? pi.Product.Name : null,
                                 Size = pi.ProductSize != null ? pi.ProductSize.Name : null,
                                 Color = pi.ProductColor != null ? pi.ProductColor.Name : null,
                                 pi.Quantity
                             }).ToListAsync();
            return raw.Select(r => new LineRow(r.ProductOrderId, r.CreatedDate, (string.IsNullOrWhiteSpace(r.Email) ? (r.Recipient ?? "(unknown)") : r.Email).Trim().ToLowerInvariant(),
                r.State?.Trim().ToUpperInvariant(), r.ProductId ?? 0, r.Product ?? "(removed product)", r.Size?.Trim(), r.Color?.Trim(), r.Quantity ?? 0)).ToList();
        }

        private static List<(string Value, string Text)> PeriodOptions(IEnumerable<int> years)
        {
            var list = new List<(string, string)> { ("all", "All time"), ("12m", "Last 12 months") };
            list.AddRange(years.Distinct().OrderByDescending(y => y).Select(y => (y.ToString(), y.ToString())));
            return list;
        }

        private static bool InPeriod(DateTime? d, string period)
        {
            if (period == "all" || string.IsNullOrEmpty(period)) return true;
            if (d == null) return false;
            if (period == "12m") return d >= DateTime.UtcNow.AddMonths(-12);
            return int.TryParse(period, out var y) && d.Value.Year == y;
        }

        // ---------- pages ----------

        [HttpGet("")]
        public async Task<IActionResult> Index()
        {
            var previews = new List<ReportPreview>();
            foreach (var info in Catalog)
            {
                var p = new ReportPreview { Info = info };
                try { await FillPreviewAsync(p); }
                catch { p.Kind = "stat"; p.Headline = "Open the report"; }
                previews.Add(p);
            }
            return View(previews);
        }

        private static string Short(string s) => s.Contains('@') ? s[..s.IndexOf('@')] : s;

        private static List<(string, double, string)> TopBars(ReportTable t, int labelCol, int valueCol, int n, Func<string, string>? label = null) =>
            t.Rows.Take(n).Select(r => (label == null ? r[labelCol].Text : label(r[labelCol].Text), r[valueCol].Number ?? 0, r[valueCol].Text)).ToList();

        private async Task FillPreviewAsync(ReportPreview p)
        {
            switch (p.Info.Key)
            {
                case "people":
                {
                    var m = await PeopleAsync("12m");
                    p.Kind = "bars"; p.Headline = m.Summary[0].Split(" from ")[1].Replace(" people", "") + " people"; p.Sub = "ordering in the last 12 months";
                    p.Bars = TopBars(m.Tables[0], 0, 2, 5, Short);
                    break;
                }
                case "years":
                {
                    var m = await YearsAsync(); var t = m.Tables[0];
                    p.Kind = "spark"; p.Headline = t.Rows[0][1].Text + " orders"; p.Sub = $"{t.Rows[0][0].Text}" + (string.IsNullOrEmpty(t.Rows[0][2].Text) ? "" : $" · {t.Rows[0][2].Text} vs last year");
                    p.Series = t.Rows.AsEnumerable().Reverse().Select(r => (r[0].Text.Substring(0, 4), r[1].Number ?? 0)).ToList();
                    break;
                }
                case "products":
                {
                    var m = await ProductsAsync("12m", "most");
                    p.Kind = "bars"; p.Headline = m.Summary[1].Replace(" ordered", ""); p.Sub = "in the last 12 months";
                    p.Bars = TopBars(m.Tables[0], 0, 2, 5);
                    break;
                }
                case "lowstock":
                {
                    var m = await LowStockAsync("attention"); var t = m.Tables[0];
                    int Cnt(string label) => t.Rows.Count(r => r[6].Text == label);
                    p.Kind = "bars"; p.Headline = $"{t.Rows.Count} need attention"; p.Sub = $"{m.Tables[1].Rows.Count} products shown but not orderable";
                    p.Bars = new() { ("Negative", Cnt("Negative stock"), Cnt("Negative stock").ToString()), ("Out of stock", Cnt("Out of stock"), Cnt("Out of stock").ToString()), ("Low stock", Cnt("Low stock"), Cnt("Low stock").ToString()) };
                    break;
                }
                case "jni":
                {
                    var m = await JniAsync();
                    p.Kind = "bars"; p.Headline = m.Summary[0].Split(" items")[0] + " not invoiced"; p.Sub = "approved JNI items without an invoice number";
                    p.Bars = TopBars(m.Tables[0], 0, 1, 4);
                    break;
                }
                case "approvals":
                {
                    var m = await ApprovalsAsync();
                    if (m.Tables[0].Rows.Count == 0 || m.Tables.Count < 2) { p.Kind = "stat"; p.Headline = "Not started"; p.Sub = "No orders have gone through approval yet"; }
                    else { p.Kind = "bars"; p.Headline = m.Summary[1].Replace(" waiting for approval now", " waiting"); p.Sub = "since the approval workflow began"; p.Bars = TopBars(m.Tables[1], 0, 1, 5); }
                    break;
                }
                case "states":
                {
                    var m = await StatesAsync("12m");
                    p.Kind = "bars"; p.Headline = m.Summary[0].Split(" to ")[1]; p.Sub = "last 12 months"; p.Bars = TopBars(m.Tables[0], 0, 1, 5);
                    break;
                }
                case "sizes":
                {
                    var m = await SizesAsync("12m"); var t = m.Tables[0];
                    p.Kind = "bars"; p.Headline = t.Rows.Count > 0 ? $"Most ordered: {t.Rows[0][0].Text}" : "No data"; p.Sub = "units by size, last 12 months"; p.Bars = TopBars(t, 0, 1, 5);
                    break;
                }
                case "deadstock":
                {
                    var m = await DeadStockAsync(); var t = m.Tables[0];
                    p.Kind = "bars"; p.Headline = m.Summary[0].Split(',')[0]; p.Sub = "in stock, not ordered in 12 months"; p.Bars = TopBars(t, 0, 1, 5);
                    break;
                }
            }
        }

        [HttpGet("{key}")]
        public async Task<IActionResult> Show(string key, string? period, string? view, bool csv = false)
        {
            ReportModel? model = key switch
            {
                "people" => await PeopleAsync(period ?? "all"),
                "years" => await YearsAsync(),
                "products" => await ProductsAsync(period ?? "all", view ?? "most"),
                "lowstock" => await LowStockAsync(view ?? "attention"),
                "jni" => await JniAsync(),
                "approvals" => await ApprovalsAsync(),
                "states" => await StatesAsync(period ?? "all"),
                "sizes" => await SizesAsync(period ?? "all"),
                "deadstock" => await DeadStockAsync(),
                _ => null
            };
            if (model == null) return NotFound();
            var meta = Catalog.First(c => c.Key == key);
            model.Key = key; model.Title = meta.Title; model.Description = meta.Description;

            if (csv)
            {
                var sb = new StringBuilder();
                foreach (var t in model.Tables)
                {
                    if (!string.IsNullOrEmpty(t.Title)) sb.Append(Csv(t.Title)).Append("\r\n");
                    sb.Append(string.Join(',', t.Columns.Select(Csv))).Append("\r\n");
                    foreach (var r in t.Rows) sb.Append(string.Join(',', r.Select(c => Csv(c.Text)))).Append("\r\n");
                    sb.Append("\r\n");
                }
                return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"clearstore-{key}-{DateTime.Now:yyyyMMdd}.csv");
            }
            return View("Report", model);
        }

        private static string Csv(string? v)
        {
            var s = v ?? "";
            return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        // ---------- reports ----------

        private async Task<ReportModel> PeopleAsync(string period)
        {
            var orders = await LoadOrdersAsync();
            var lines = await LoadLinesAsync();
            var units = lines.GroupBy(l => l.OrderId).ToDictionary(g => g.Key, g => g.Sum(x => x.Qty));
            var sel = orders.Where(o => InPeriod(o.Created, period)).ToList();

            var rows = sel.GroupBy(o => o.Person).Select(g => new
            {
                Person = g.Key, Name = g.OrderByDescending(o => o.Created).Select(o => o.Recipient).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                Orders = g.Count(), Units = g.Sum(o => units.GetValueOrDefault(o.Id)), First = g.Min(o => o.Created), Last = g.Max(o => o.Created)
            }).OrderByDescending(x => x.Orders).ThenByDescending(x => x.Units).ThenBy(x => x.Person).ToList();

            var table = new ReportTable { BarColumn = 2, ScreenLimit = 100, Note = rows.Count > 100 ? $"Showing the top 100 of {rows.Count} people; the CSV has everyone." : null,
                Columns = { "Person", "Last ship-to name", "Orders", "Units", "First order", "Last order" } };
            foreach (var r in rows) table.Rows.Add(new() { T(r.Person), T(r.Name ?? ""), N(r.Orders), N(r.Units), T(D(r.First)), T(D(r.Last)) });

            return new ReportModel
            {
                Filters = { new("period", "Period", PeriodOptions(orders.Where(o => o.Created != null).Select(o => o.Created!.Value.Year)), period) },
                Summary = { $"{Money(sel.Count)} orders from {Money(rows.Count)} people", $"{Money(sel.Sum(o => units.GetValueOrDefault(o.Id)))} units" },
                Tables = { table },
                Footnote = "People are the account that placed the order. Rejected and cancelled orders are not counted, and an order submitted twice from one cart counts once."
            };
        }

        private async Task<ReportModel> YearsAsync()
        {
            var orders = await LoadOrdersAsync();
            var lines = await LoadLinesAsync();
            var units = lines.GroupBy(l => l.OrderId).ToDictionary(g => g.Key, g => g.Sum(x => x.Qty));
            var thisYear = DateTime.Now.Year;
            var years = Enumerable.Range(thisYear - 5, 6).Reverse().ToList();   // this year first, plus one earlier year for the comparison
            var shownYears = years.Take(5).ToList();

            var perYear = years.ToDictionary(y => y, y => orders.Where(o => o.Created?.Year == y).ToList());

            var summary = new ReportTable { Title = "By year", Columns = { "Year", "Orders", "vs previous year", "Units", "Units per order", "People" }, BarColumn = 1 };
            foreach (var y in shownYears)
            {
                var os = perYear[y]; var u = os.Sum(o => units.GetValueOrDefault(o.Id));
                var prior = perYear[y - 1].Count;
                double? change = prior > 0 ? (os.Count - prior) * 100.0 / prior : null;
                summary.Rows.Add(new() { T(y == thisYear ? $"{y} (so far)" : y.ToString()), N(os.Count),
                    change == null ? T("") : new ReportCell((change >= 0 ? "+" : "") + change.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%", null, change, "num"),
                    N(u), T(os.Count == 0 ? "" : (u / (double)os.Count).ToString("0.0", CultureInfo.InvariantCulture)), N(os.Select(o => o.Person).Distinct().Count()) });
            }

            var months = new ReportTable { Title = "Orders by month", Columns = { "Month" } };
            months.Columns.AddRange(shownYears.Select(y => y.ToString()));
            for (int m = 1; m <= 12; m++)
            {
                var row = new List<ReportCell> { T(CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m)) };
                foreach (var y in shownYears) row.Add(N(perYear[y].Count(o => o.Created?.Month == m)));
                months.Rows.Add(row);
            }
            months.Rows.Add(new List<ReportCell> { T("Total") }.Concat(shownYears.Select(y => N(perYear[y].Count))).ToList());

            return new ReportModel { Tables = { summary, months }, Footnote = "Orders placed in the year, excluding rejected/cancelled; a cart submitted twice counts once." };
        }

        private async Task<ReportModel> ProductsAsync(string period, string view)
        {
            var lines = (await LoadLinesAsync()).Where(l => InPeriod(l.Created, period)).ToList();
            var products = await _context.Products.AsNoTracking().Select(p => new { p.Id, p.Name, p.IsVisible, p.IsApparel }).ToListAsync();
            var stock = (await _context.ProductInventory.AsNoTracking().Where(r => !r.IsDiscontinued && r.ProductOffice != null && !r.ProductOffice.IsVendor)
                .Select(r => new { r.ProductId, r.Quantity }).ToListAsync()).GroupBy(r => r.ProductId).ToDictionary(g => g.Key ?? 0, g => g.Sum(x => Math.Max(0, x.Quantity ?? 0)));
            var by = lines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => (Units: g.Sum(x => x.Qty), Orders: g.Select(x => x.OrderId).Distinct().Count(), Last: g.Max(x => x.Created)));

            var all = products.Select(p =>
            {
                var has = by.TryGetValue(p.Id, out var a);
                return new { p.Id, p.Name, p.IsVisible, p.IsApparel, Units = has ? a.Units : 0, Orders = has ? a.Orders : 0, Last = has ? a.Last : null, Stock = stock.GetValueOrDefault(p.Id) };
            }).ToList();

            var shown = view switch
            {
                "never" => all.Where(p => p.Units == 0).OrderByDescending(p => p.IsVisible).ThenBy(p => p.Name),
                "least" => all.Where(p => p.IsVisible).OrderBy(p => p.Units).ThenBy(p => p.Name),
                _ => all.OrderByDescending(p => p.Units).ThenBy(p => p.Name)
            };

            var table = new ReportTable { BarColumn = view == "most" ? 2 : null, ScreenLimit = 100, Columns = { "Product", "Type", "Units ordered", "Orders", "Last ordered", "In store", "In stock" } };
            foreach (var p in shown) table.Rows.Add(new() { T(p.Name ?? "", $"/products/edit/{p.Id}"), T(p.IsApparel ? "Apparel" : "Non-apparel"), N(p.Units), N(p.Orders), T(D(p.Last)), T(p.IsVisible ? "Yes" : "No"), N(p.Stock) });

            return new ReportModel
            {
                Filters =
                {
                    new("view", "Show", new() { ("most", "Most ordered"), ("least", "Least ordered (in store)"), ("never", "Never ordered") }, view),
                    new("period", "Period", PeriodOptions(lines.Where(l => l.Created != null).Select(l => l.Created!.Value.Year).Concat(new[] { DateTime.Now.Year })), period)
                },
                Summary = { $"{all.Count(p => p.Units == 0)} of {all.Count} products had no orders in this period", $"{Money(lines.Sum(l => l.Qty))} units ordered" },
                Tables = { table }
            };
        }

        private async Task<ReportModel> LowStockAsync(string view)
        {
            var defaultThreshold = await _settings.GetIntAsync(SettingsService.Keys.LowStockThreshold);
            var raw = await _context.ProductInventory.AsNoTracking()
                .Select(r => new
                {
                    r.Id, r.ProductId, Product = r.Product!.Name, Shown = r.Product.IsVisible, PT = r.Product.LowStockThreshold,
                    Size = r.ProductSize != null ? r.ProductSize.Name : null, Color = r.ProductColor != null ? r.ProductColor.Name : null,
                    Office = r.ProductOffice != null ? r.ProductOffice.Location : null, Vendor = r.ProductOffice != null && r.ProductOffice.IsVendor,
                    r.Quantity, r.Threshold, r.IsDiscontinued, r.IsAvailable
                }).ToListAsync();

            var rows = raw.Select(r =>
            {
                var (code, label) = StockService.StatusOf(new ProductInventory { Quantity = r.Quantity, Threshold = r.Threshold, IsDiscontinued = r.IsDiscontinued, IsAvailable = r.IsAvailable }, r.Vendor, r.PT, defaultThreshold);
                return new { r, code, label, Used = r.Threshold ?? r.PT ?? defaultThreshold };
            }).Where(x => !x.r.Vendor && !x.r.IsDiscontinued && x.r.Shown && (view == "attention" ? x.code is "low" or "out" or "negative" : x.code == view))
              .OrderBy(x => x.code == "negative" ? 0 : x.code == "out" ? 1 : 2).ThenBy(x => x.r.Quantity).ThenBy(x => x.r.Product).ToList();

            var table = new ReportTable { Title = "Variants needing attention (products shown in the store)", Columns = { "Product", "Size", "Color", "Office", "Count", "Low at", "Status" } };
            foreach (var x in rows)
                table.Rows.Add(new() { T(x.r.Product ?? "", $"/productinventory/edit?productId={x.r.ProductId}"), T(x.r.Size?.Trim() ?? "–"), T(x.r.Color?.Trim() ?? "–"), T(x.r.Office?.Trim() ?? ""),
                    new ReportCell((x.r.Quantity ?? 0).ToString(), null, x.r.Quantity, "num"), N(x.Used), T(x.label) });

            // shown in store but nothing can be ordered
            var orderable = raw.Where(r => !r.IsDiscontinued).GroupBy(r => r.ProductId).ToDictionary(g => g.Key ?? 0, g => g.Any(r => r.Vendor ? r.IsAvailable : (r.Quantity ?? 0) > 0));
            var products = await _context.Products.AsNoTracking().Where(p => p.IsVisible).Select(p => new { p.Id, p.Name }).ToListAsync();
            var dead = new ReportTable { Title = "Shown in the store but nothing can be ordered", Note = "Customers don't see these at all until some size/color has stock (or is available from JNI).", Columns = { "Product" } };
            foreach (var p in products.Where(p => !orderable.GetValueOrDefault(p.Id)).OrderBy(p => p.Name)) dead.Rows.Add(new() { T(p.Name ?? "", $"/productinventory/edit?productId={p.Id}") });

            return new ReportModel
            {
                Filters = { new("view", "Status", new() { ("attention", "Low, out or negative"), ("low", "Low only"), ("out", "Out of stock only"), ("negative", "Negative only") }, view) },
                Summary = { $"{rows.Count(x => x.code == "negative")} negative, {rows.Count(x => x.code == "out")} out, {rows.Count(x => x.code == "low")} low", $"Store default low-stock level: {defaultThreshold} (change in Settings; override per product or per size/color)" },
                Tables = { table, dead },
                Footnote = "JNI (vendor) items aren't counted, and discontinued sizes/colors and hidden products are left out."
            };
        }

        private async Task<ReportModel> JniAsync()
        {
            var aging = await _settings.GetIntAsync(SettingsService.Keys.VendorUnInvoicedAgingDays);
            var counted = new[] { OrderStatus.Approved, OrderStatus.Complete };
            var raw = await (from pi in _context.ProductItems.AsNoTracking()
                             where pi.ProductInventory != null && pi.ProductInventory.ProductOffice != null && pi.ProductInventory.ProductOffice.IsVendor
                             join o in _context.ProductOrders.AsNoTracking() on pi.ProductCartId equals o.ProductCartId
                             where o.StatusId != null && counted.Contains(o.StatusId.Value)
                             select new { pi.ProductItemId, o.ProductOrderId, o.CreatedDate, o.Recipient, Product = pi.Product != null ? pi.Product.Name : null, Qty = pi.Quantity ?? 0, pi.VendorInvoice, o.VendorSentDate })
                .ToListAsync();
            var open = raw.Where(r => r.VendorInvoice == null).ToList();
            var now = DateTime.UtcNow;
            int Age(DateTime? d) => d == null ? 0 : (int)(now - d.Value).TotalDays;

            var buckets = new ReportTable { Title = "Not yet invoiced, by age", Columns = { "Age", "Items", "Units", "Orders" } };
            foreach (var (label, lo, hi) in new[] { ("0–30 days", 0, 30), ("31–60 days", 31, 60), ("61–90 days", 61, 90), ("Over 90 days", 91, int.MaxValue) })
            {
                var g = open.Where(r => Age(r.CreatedDate) >= lo && Age(r.CreatedDate) <= hi).ToList();
                buckets.Rows.Add(new() { T(label), N(g.Count), N(g.Sum(x => x.Qty)), N(g.Select(x => x.ProductOrderId).Distinct().Count()) });
            }

            var oldest = new ReportTable { Title = "Oldest not-yet-invoiced items", ScreenLimit = 100, Columns = { "Order", "Ordered", "Age (days)", "Recipient", "Item", "Qty", "Sent to JNI" } };
            foreach (var r in open.OrderBy(r => r.CreatedDate).ThenBy(r => r.ProductItemId))
                oldest.Rows.Add(new() { T("#" + r.ProductOrderId, $"/product-orders/details/{r.ProductOrderId}"), T(D(r.CreatedDate)), new ReportCell(Age(r.CreatedDate).ToString(), null, Age(r.CreatedDate), Age(r.CreatedDate) > aging ? "num warn" : "num"),
                    T(r.Recipient?.Trim() ?? ""), T(r.Product ?? ""), N(r.Qty), T(r.VendorSentDate != null ? D(r.VendorSentDate) : "Not sent") });

            var invoiced = raw.Where(r => r.VendorInvoice != null && r.VendorInvoice != VendorInvoices.Legacy && r.CreatedDate != null).ToList();
            var monthly = new ReportTable { Title = "Invoiced items by order month (last 24 months)", Columns = { "Order month", "Items invoiced", "Distinct invoices" } };
            foreach (var g in invoiced.GroupBy(r => new DateTime(r.CreatedDate!.Value.Year, r.CreatedDate.Value.Month, 1)).OrderByDescending(g => g.Key).Take(24))
                monthly.Rows.Add(new() { T(g.Key.ToString("MMM yyyy", CultureInfo.InvariantCulture)), N(g.Count()), N(g.Select(x => x.VendorInvoice).Distinct().Count()) });

            return new ReportModel
            {
                Summary = { $"{open.Count} items not yet invoiced ({open.Count(r => Age(r.CreatedDate) > aging)} older than {aging} days)", $"{invoiced.Select(r => r.VendorInvoice).Distinct().Count()} distinct invoices recorded" },
                Tables = { buckets, oldest, monthly },
                Footnote = "Only approved/complete orders. Items coded LEGACY (old history) are excluded. To tag items with an invoice number use JNI invoices."
            };
        }

        private async Task<ReportModel> ApprovalsAsync()
        {
            var all = await _context.ProductOrders.AsNoTracking().Where(o => !o.IsLegacy)
                .Select(o => new { o.ProductOrderId, Status = o.StatusId, o.CreatedDate, o.ApprovedDate, o.CompletedDate, o.RejectedDate, o.RejectionNote, o.RejectedBy, o.Recipient }).ToListAsync();

            if (all.Count == 0)
                return new ReportModel { Summary = { "No orders have gone through the approval workflow yet." }, Tables = { new ReportTable { Columns = { "Status", "Orders" } } } };

            static double? Median(List<double> v) { if (v.Count == 0) return null; v.Sort(); var m = v.Count / 2; return v.Count % 2 == 1 ? v[m] : (v[m - 1] + v[m]) / 2; }
            string Dur(double? h) => h == null ? "–" : h < 48 ? h.Value.ToString("0.#", CultureInfo.InvariantCulture) + " hours" : (h.Value / 24).ToString("0.#", CultureInfo.InvariantCulture) + " days";

            var approve = all.Where(o => o.ApprovedDate != null && o.CreatedDate != null).Select(o => (o.ApprovedDate!.Value - o.CreatedDate!.Value).TotalHours).ToList();
            var complete = all.Where(o => o.CompletedDate != null && o.ApprovedDate != null).Select(o => (o.CompletedDate!.Value - o.ApprovedDate!.Value).TotalHours).ToList();
            var decided = all.Count(o => o.Status == OrderStatus.Approved || o.Status == OrderStatus.Complete || o.Status == OrderStatus.Rejected);
            var rejected = all.Count(o => o.Status == OrderStatus.Rejected);

            var stats = new ReportTable { Title = "Turnaround", Columns = { "Measure", "Median", "Average", "Orders" } };
            stats.Rows.Add(new() { T("Submitted → approved"), T(Dur(Median(approve.ToList()))), T(Dur(approve.Count == 0 ? null : approve.Average())), N(approve.Count) });
            stats.Rows.Add(new() { T("Approved → complete"), T(Dur(Median(complete.ToList()))), T(Dur(complete.Count == 0 ? null : complete.Average())), N(complete.Count) });

            var byStatus = new ReportTable { Title = "Orders by status", Columns = { "Status", "Orders" } };
            foreach (var s in OrderStatus.All) byStatus.Rows.Add(new() { T(s.Name), N(all.Count(o => o.Status == s.Id)) });

            var rej = new ReportTable { Title = "Recent rejections", Columns = { "Order", "Rejected", "By", "Ship-to", "Reason" } };
            foreach (var o in all.Where(o => o.Status == OrderStatus.Rejected).OrderByDescending(o => o.RejectedDate).Take(50))
                rej.Rows.Add(new() { T("#" + o.ProductOrderId, $"/product-orders/details/{o.ProductOrderId}"), T(D(o.RejectedDate)), T(o.RejectedBy ?? ""), T(o.Recipient?.Trim() ?? ""), T(o.RejectionNote ?? "") });

            return new ReportModel
            {
                Summary = { $"{decided} orders decided; {rejected} rejected ({(decided == 0 ? 0 : rejected * 100.0 / decided):0.#}%)", $"{all.Count(o => o.Status == OrderStatus.Submitted)} waiting for approval now" },
                Tables = { stats, byStatus, rej },
                Footnote = "Orders placed before the approval workflow are not included."
            };
        }

        private async Task<ReportModel> StatesAsync(string period)
        {
            var orders = (await LoadOrdersAsync()).Where(o => InPeriod(o.Created, period)).ToList();
            var lines = (await LoadLinesAsync()).Where(l => InPeriod(l.Created, period)).ToList();
            var units = lines.GroupBy(l => l.OrderId).ToDictionary(g => g.Key, g => g.Sum(x => x.Qty));
            var total = Math.Max(1, orders.Count);

            var states = new ReportTable { Title = "By ship-to state", BarColumn = 1, Columns = { "State", "Orders", "Units", "Share of orders" } };
            foreach (var g in orders.GroupBy(o => string.IsNullOrWhiteSpace(o.State) ? "(none)" : o.State!).OrderByDescending(g => g.Count()).ThenBy(g => g.Key))
                states.Rows.Add(new() { T(g.Key), N(g.Count()), N(g.Sum(o => units.GetValueOrDefault(o.Id))), Pct(g.Count() * 100.0 / total) });

            var counts = orders.GroupBy(o => o.Person).Select(g => g.Count()).ToList();
            var repeat = new ReportTable { Title = "Repeat vs one-time requesters", Columns = { "Group", "People", "Orders" } };
            repeat.Rows.Add(new() { T("Ordered once"), N(counts.Count(c => c == 1)), N(counts.Where(c => c == 1).Sum()) });
            repeat.Rows.Add(new() { T("Ordered 2–3 times"), N(counts.Count(c => c is 2 or 3)), N(counts.Where(c => c is 2 or 3).Sum()) });
            repeat.Rows.Add(new() { T("Ordered 4 or more times"), N(counts.Count(c => c >= 4)), N(counts.Where(c => c >= 4).Sum()) });

            var ids = orders.Select(o => o.Id).ToHashSet();
            return new ReportModel
            {
                Filters = { new("period", "Period", PeriodOptions(orders.Where(o => o.Created != null).Select(o => o.Created!.Value.Year).Concat(new[] { DateTime.Now.Year })), period) },
                Summary = { $"{Money(orders.Count)} orders to {Money(states.Rows.Count)} states", $"{(orders.Count == 0 ? 0 : units.Where(u => ids.Contains(u.Key)).Sum(u => u.Value) / (double)orders.Count):0.0} items per order on average" },
                Tables = { states, repeat }
            };
        }

        private async Task<ReportModel> SizesAsync(string period)
        {
            var lines = (await LoadLinesAsync()).Where(l => InPeriod(l.Created, period)).ToList();

            ReportTable Build(string title, string head, Func<LineRow, string?> key)
            {
                var t = new ReportTable { Title = title, BarColumn = 1, Columns = { head, "Units", "Share" } };
                var g = lines.Where(l => !string.IsNullOrWhiteSpace(key(l))).GroupBy(l => key(l)!).OrderByDescending(x => x.Sum(l => l.Qty)).ToList();
                var total = Math.Max(1, g.Sum(x => x.Sum(l => l.Qty)));
                foreach (var x in g) t.Rows.Add(new() { T(x.Key), N(x.Sum(l => l.Qty)), Pct(x.Sum(l => l.Qty) * 100.0 / total) });
                return t;
            }

            return new ReportModel
            {
                Filters = { new("period", "Period", PeriodOptions(lines.Where(l => l.Created != null).Select(l => l.Created!.Value.Year).Concat(new[] { DateTime.Now.Year })), period) },
                Tables = { Build("Units by size", "Size", l => l.Size), Build("Units by color", "Color", l => l.Color) },
                Footnote = "Only items that have a size or color (apparel and similar)."
            };
        }

        private async Task<ReportModel> DeadStockAsync()
        {
            var since = DateTime.UtcNow.AddMonths(-12);
            var lines = await LoadLinesAsync();
            var lastOrdered = lines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Max(x => x.Created));
            var stock = (await _context.ProductInventory.AsNoTracking().Where(r => !r.IsDiscontinued && r.ProductOffice != null && !r.ProductOffice.IsVendor && r.Quantity > 0)
                .Select(r => new { r.ProductId, r.Quantity }).ToListAsync()).GroupBy(r => r.ProductId).ToDictionary(g => g.Key ?? 0, g => g.Sum(x => x.Quantity ?? 0));
            var products = await _context.Products.AsNoTracking().Select(p => new { p.Id, p.Name, p.IsVisible }).ToListAsync();

            var rows = products.Where(p => stock.GetValueOrDefault(p.Id) > 0 && !(lastOrdered.GetValueOrDefault(p.Id) >= since))
                .Select(p => new { p, Units = stock[p.Id], Last = lastOrdered.GetValueOrDefault(p.Id) }).OrderByDescending(x => x.Units).ToList();
            var table = new ReportTable { BarColumn = 1, ScreenLimit = 200, Columns = { "Product", "Units in stock", "Last ordered", "In store" } };
            foreach (var x in rows) table.Rows.Add(new() { T(x.p.Name ?? "", $"/productinventory/edit?productId={x.p.Id}"), N(x.Units), T(x.Last == null ? "Never" : D(x.Last)), T(x.p.IsVisible ? "Yes" : "No") });

            return new ReportModel { Summary = { $"{rows.Count} products, {Money(rows.Sum(x => x.Units))} units sitting without an order in 12 months" }, Tables = { table } };
        }
    }
}
