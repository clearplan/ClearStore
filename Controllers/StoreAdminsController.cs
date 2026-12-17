using ClearStore.Data;
using ClearStore.Models;
using ClearStore.Security;
using ClearStore.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Graph;
using Microsoft.Identity.Abstractions;
using Microsoft.Identity.Web;

namespace ClearStore.Controllers
{
    /// <summary>Admin &gt; Users &amp; access: who may use the store admin area and what they can do.</summary>
    [Authorize(Policy = Policies.Admins)]
    [Route("admin/users")]
    public class StoreAdminsController : Controller
    {
        private readonly StoreContext _context;
        private readonly AuditService _audit;
        private readonly IMemoryCache _cache;
        private readonly GraphServiceClient _graph;

        public StoreAdminsController(StoreContext context, AuditService audit, IMemoryCache cache, GraphServiceClient graph)
        {
            _context = context;
            _audit = audit;
            _cache = cache;
            _graph = graph;
        }

        public static readonly StoreCapability[] Capabilities = Enum.GetValues<StoreCapability>();

        public static string Describe(StoreCapability c) => c switch
        {
            StoreCapability.ManageCatalog => "Products & inventory",
            StoreCapability.ApproveOrders => "Approve / reject orders",
            StoreCapability.ProcessOrders => "Process orders (vendor email, shipping)",
            StoreCapability.ReconcileInvoices => "Reconcile vendor invoices",
            StoreCapability.ViewReports => "View reports",
            StoreCapability.ManageAdmins => "Manage users & access",
            StoreCapability.ManageSettings => "Settings & notification routing",
            _ => c.ToString()
        };

        public class PersonRow
        {
            public string Upn { get; set; } = "";
            public string Name { get; set; } = "";
            public string? ObjectId { get; set; }
            public StoreAdmin? Row { get; set; }
            public List<string> Groups { get; set; } = new();
            public bool Has(StoreCapability c) => Row != null ? Row.Has(c) : Groups.Count > 0;
        }

        public class UsersPage
        {
            public List<PersonRow> People { get; set; } = new();
            public string? GroupError { get; set; }
        }

        private async Task<List<(string Upn, string Name, string Id, string Group)>> LoadGroupMembersAsync(string groupId, string groupName)
        {
            return await _cache.GetOrCreateAsync("groupmembers:" + groupId, async e =>
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
                var list = new List<(string, string, string, string)>();
                var page = await _graph.Groups[groupId].TransitiveMembers.GraphUser.GetAsync(r =>
                {
                    r.QueryParameters.Select = new[] { "id", "displayName", "mail", "userPrincipalName" };
                    r.QueryParameters.Top = 200;
                    r.Options.WithScopes("GroupMember.Read.All");
                });
                while (page?.Value != null)
                {
                    list.AddRange(page.Value.Select(u => ((u.Mail ?? u.UserPrincipalName ?? "").ToLowerInvariant(), u.DisplayName ?? "", u.Id ?? "", groupName)));
                    if (string.IsNullOrEmpty(page.OdataNextLink)) break;
                    page = await _graph.Groups[groupId].TransitiveMembers.GraphUser.WithUrl(page.OdataNextLink).GetAsync();
                }
                return list;
            }) ?? new();
        }

        [HttpGet("")]
        public async Task<IActionResult> Index(bool refresh = false)
        {
            ViewBag.Notice = TempData["Notice"];
            ViewBag.Error = TempData["Error"];
            if (refresh)
            {
                _cache.Remove("groupmembers:" + PermissionGroup.AppAdministrators);
                _cache.Remove("groupmembers:" + PermissionGroup.AppStoreAdmins);
            }

            var rows = await _context.StoreAdmins.AsNoTracking().ToListAsync();
            var people = new Dictionary<string, PersonRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows)
                people[r.UserPrincipalName] = new PersonRow { Upn = r.UserPrincipalName, Name = r.DisplayName ?? r.UserPrincipalName, ObjectId = r.ObjectId, Row = r };

            var page = new UsersPage();
            try
            {
                var members = (await LoadGroupMembersAsync(PermissionGroup.AppAdministrators, "AppAdministrators"))
                    .Concat(await LoadGroupMembersAsync(PermissionGroup.AppStoreAdmins, "AppStoreAdmins"));
                foreach (var m in members)
                {
                    if (string.IsNullOrEmpty(m.Upn)) continue;
                    if (!people.TryGetValue(m.Upn, out var p))
                        people[m.Upn] = p = new PersonRow { Upn = m.Upn, Name = string.IsNullOrWhiteSpace(m.Name) ? m.Upn : m.Name, ObjectId = m.Id };
                    if (!p.Groups.Contains(m.Group)) p.Groups.Add(m.Group);
                    if (p.Row != null && string.IsNullOrEmpty(p.ObjectId)) p.ObjectId = m.Id;
                }
            }
            catch (Exception)
            {
                page.GroupError = "Couldn't read the Entra group members just now, so only people with their own settings are listed. Reload to try again.";
            }

            page.People = people.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return View(page);
        }

        [HttpPost("add")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Add(string userPrincipalName, string? displayName, string? objectId, string[]? caps)
        {
            var upn = (userPrincipalName ?? "").Trim().ToLowerInvariant();
            if (!upn.Contains('@') || upn.Length > 256)
            {
                TempData["Error"] = "Enter the person's work email address.";
                return RedirectToAction(nameof(Index));
            }
            if (await _context.StoreAdmins.AnyAsync(a => a.UserPrincipalName == upn))
            {
                TempData["Error"] = $"{upn} is already listed.";
                return RedirectToAction(nameof(Index));
            }

            var admin = new StoreAdmin
            {
                UserPrincipalName = upn,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
                ObjectId = string.IsNullOrWhiteSpace(objectId) ? null : objectId.Trim(),
                AddedBy = _audit.CurrentUser
            };
            Apply(admin, caps);
            _context.StoreAdmins.Add(admin);
            _audit.Add("StoreAdmin", upn, "Added", $"capabilities: {Summary(admin)}");
            await _context.SaveChangesAsync();
            StoreAccess.Invalidate(_cache, upn);

            TempData["Notice"] = $"{upn} can now use the store admin area.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost("save/{id:int}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(int id, string[]? caps, bool isActive = true)
        {
            var admin = await _context.StoreAdmins.FindAsync(id);
            if (admin == null) return NotFound();

            var before = Summary(admin) + (admin.IsActive ? "" : " (inactive)");
            Apply(admin, caps);
            admin.IsActive = isActive;
            admin.ModifiedBy = _audit.CurrentUser;
            admin.ModifiedDate = DateTime.UtcNow;

            _audit.Add("StoreAdmin", admin.UserPrincipalName, "Changed", $"{before} -> {Summary(admin)}{(isActive ? "" : " (inactive)")}");
            await _context.SaveChangesAsync();
            StoreAccess.Invalidate(_cache, admin.UserPrincipalName);

            TempData["Notice"] = $"Saved {admin.DisplayName ?? admin.UserPrincipalName}.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost("remove/{id:int}")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Remove(int id)
        {
            var admin = await _context.StoreAdmins.FindAsync(id);
            if (admin == null) return NotFound();

            _context.StoreAdmins.Remove(admin);
            _audit.Add("StoreAdmin", admin.UserPrincipalName, "Removed", Summary(admin));
            await _context.SaveChangesAsync();
            StoreAccess.Invalidate(_cache, admin.UserPrincipalName);

            TempData["Notice"] = $"Removed {admin.UserPrincipalName}'s own settings. (Members of the Entra groups go back to the group's default access.)";
            return RedirectToAction(nameof(Index));
        }

        /// <summary>People picker. Uses User.ReadBasic.All, requested on demand; falls back to typing an email.</summary>
        [HttpGet("search")]
        public async Task<IActionResult> Search(string q)
        {
            if (string.IsNullOrWhiteSpace(q) || q.Length < 2) return Ok(Array.Empty<object>());
            var term = q.Replace("'", "''");

            try
            {
                var users = await _graph.Users.GetAsync(r =>
                {
                    r.QueryParameters.Filter = $"startswith(displayName,'{term}') or startswith(mail,'{term}') or startswith(userPrincipalName,'{term}')";
                    r.QueryParameters.Select = new[] { "id", "displayName", "mail", "userPrincipalName" };
                    r.QueryParameters.Top = 8;
                    r.Options.WithScopes("User.ReadBasic.All");
                });

                return Ok((users?.Value ?? new()).Select(u => new
                {
                    id = u.Id,
                    name = u.DisplayName,
                    email = u.Mail ?? u.UserPrincipalName,
                    upn = u.UserPrincipalName
                }));
            }
            catch (Exception)
            {
                return StatusCode(503, new { message = "Name search needs one-time permission. Use \"Allow name search\", or type the email address." });
            }
        }

        /// <summary>Triggers the one-time consent for name search, then returns to the page.</summary>
        [HttpGet("allow-search")]
        [AuthorizeForScopes(Scopes = new[] { "User.ReadBasic.All" })]
        public async Task<IActionResult> AllowSearch()
        {
            await _graph.Users.GetAsync(r =>
            {
                r.QueryParameters.Top = 1;
                r.QueryParameters.Select = new[] { "id" };
                r.Options.WithScopes("User.ReadBasic.All");
            });
            return RedirectToAction(nameof(Index));
        }

        private static void Apply(StoreAdmin admin, string[]? caps)
        {
            var chosen = new HashSet<string>(caps ?? Array.Empty<string>());
            foreach (var c in Capabilities) admin.Set(c, chosen.Contains(c.ToString()));
        }

        private static string Summary(StoreAdmin a) =>
            string.Join(", ", Capabilities.Where(a.Has)) is { Length: > 0 } s ? s : "none";
    }
}
