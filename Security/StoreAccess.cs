using ClearStore.Data;
using ClearStore.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Security.Claims;

namespace ClearStore.Security
{
    /// <summary>
    /// Who may do what in the store admin area.
    ///  - A row in StoreAdmin (active): exactly the capabilities ticked on that row, even for Entra group members
    ///    (AppAdministrators always keep "Manage users & access" so access can't be locked out).
    ///  - No row: AppAdministrators and AppStoreAdmins group members have everything (the default).
    /// </summary>
    public class StoreAccess
    {
        private readonly StoreContext _context;
        private readonly IMemoryCache _cache;

        public StoreAccess(StoreContext context, IMemoryCache cache)
        {
            _context = context;
            _cache = cache;
        }

        public const string CacheKeyPrefix = "storeadmin:";

        public static string? Upn(ClaimsPrincipal user) =>
            (user.FindFirst("preferred_username")?.Value ?? user.FindFirst(ClaimTypes.Upn)?.Value)?.Trim().ToLowerInvariant();

        public static bool InGroup(ClaimsPrincipal user, string groupId) => user.HasClaim("groups", groupId);

        public static void Invalidate(IMemoryCache cache, string? upn)
        {
            if (!string.IsNullOrEmpty(upn)) cache.Remove(CacheKeyPrefix + upn.ToLowerInvariant());
        }

        public async Task<StoreAdmin?> FindRowAsync(ClaimsPrincipal user)
        {
            var upn = Upn(user);
            if (string.IsNullOrEmpty(upn)) return null;

            return await _cache.GetOrCreateAsync(CacheKeyPrefix + upn, async e =>
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
                return await _context.StoreAdmins.AsNoTracking()
                    .FirstOrDefaultAsync(a => a.UserPrincipalName == upn && a.IsActive);
            });
        }

        public async Task<bool> CanEnterAsync(ClaimsPrincipal user) =>
            InGroup(user, PermissionGroup.AppAdministrators)
            || InGroup(user, PermissionGroup.AppStoreAdmins)
            || await FindRowAsync(user) != null;

        public async Task<bool> HasAsync(ClaimsPrincipal user, StoreCapability capability)
        {
            var isAdminGroup = InGroup(user, PermissionGroup.AppAdministrators);

            // A person's own row (when active) decides, even for group members, so access can be tailored or restricted.
            // AppAdministrators members always keep "Manage users & access" so nobody can lock everyone out.
            var row = await FindRowAsync(user);
            if (row != null) return row.Has(capability) || (isAdminGroup && capability == StoreCapability.ManageAdmins);

            return isAdminGroup || InGroup(user, PermissionGroup.AppStoreAdmins);
        }

        public async Task<bool> HasAnyAsync(ClaimsPrincipal user, params StoreCapability[] capabilities)
        {
            foreach (var c in capabilities)
                if (await HasAsync(user, c)) return true;
            return false;
        }
    }

    public class CapabilityRequirement : IAuthorizationRequirement
    {
        public StoreCapability[] AnyOf { get; }
        public CapabilityRequirement(params StoreCapability[] anyOf) => AnyOf = anyOf;
    }

    /// <summary>Requirement with no capabilities = may enter the admin area at all.</summary>
    public class CapabilityHandler : AuthorizationHandler<CapabilityRequirement>
    {
        private readonly StoreAccess _access;
        public CapabilityHandler(StoreAccess access) => _access = access;

        protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, CapabilityRequirement requirement)
        {
            var user = context.User;
            var ok = requirement.AnyOf.Length == 0
                ? await _access.CanEnterAsync(user)
                : await _access.HasAnyAsync(user, requirement.AnyOf);

            if (ok) context.Succeed(requirement);
        }
    }

    public static class Policies
    {
        public const string Entry = "storeadmins";           // may open the admin area (kept name for existing controllers)
        public const string Catalog = "cap:ManageCatalog";
        public const string Orders = "orders";               // approve OR process
        public const string Approve = "cap:ApproveOrders";
        public const string Process = "cap:ProcessOrders";
        public const string Invoices = "cap:ReconcileInvoices";
        public const string Reports = "cap:ViewReports";
        public const string Admins = "cap:ManageAdmins";
        public const string Settings = "cap:ManageSettings";

        public static void Register(AuthorizationOptions o)
        {
            o.AddPolicy(Entry, b => b.AddRequirements(new CapabilityRequirement()));
            o.AddPolicy(Catalog, b => b.AddRequirements(new CapabilityRequirement(StoreCapability.ManageCatalog)));
            o.AddPolicy(Orders, b => b.AddRequirements(new CapabilityRequirement(StoreCapability.ApproveOrders, StoreCapability.ProcessOrders)));
            o.AddPolicy(Approve, b => b.AddRequirements(new CapabilityRequirement(StoreCapability.ApproveOrders)));
            o.AddPolicy(Process, b => b.AddRequirements(new CapabilityRequirement(StoreCapability.ProcessOrders)));
            o.AddPolicy(Invoices, b => b.AddRequirements(new CapabilityRequirement(StoreCapability.ReconcileInvoices)));
            o.AddPolicy(Reports, b => b.AddRequirements(new CapabilityRequirement(StoreCapability.ViewReports)));
            o.AddPolicy(Admins, b => b.AddRequirements(new CapabilityRequirement(StoreCapability.ManageAdmins)));
            o.AddPolicy(Settings, b => b.AddRequirements(new CapabilityRequirement(StoreCapability.ManageSettings)));
        }
    }
}
