using ClearStore.Data;
using ClearStore.Models;
using ClearStore.Security;
using System.Security.Claims;

namespace ClearStore.Services
{
    public class AuditService
    {
        private readonly StoreContext _context;
        private readonly IHttpContextAccessor _http;

        public AuditService(StoreContext context, IHttpContextAccessor http)
        {
            _context = context;
            _http = http;
        }

        public string CurrentUser => StoreAccess.Upn(_http.HttpContext?.User ?? new ClaimsPrincipal()) ?? "system";

        /// <summary>Adds an audit row to the current context (saved with the caller's next SaveChanges).</summary>
        public void Add(string entity, string? entityId, string action, string? detail = null) =>
            _context.AuditLogs.Add(new AuditLog { User = CurrentUser, Entity = entity, EntityId = entityId, Action = action, Detail = detail });
    }
}
