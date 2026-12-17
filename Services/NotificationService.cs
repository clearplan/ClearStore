using ClearStore.Data;
using ClearStore.Models;
using ClearStore.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Graph;
using Microsoft.Graph.Models;

namespace ClearStore.Services
{
    /// <summary>Resolves who should receive an event's email from the NotificationRoute table (individual addresses and/or Entra groups).</summary>
    public class NotificationService
    {
        private readonly StoreContext _context;
        private readonly GraphServiceClient _graph;
        private readonly ILogger<NotificationService> _log;

        public NotificationService(StoreContext context, GraphServiceClient graph, ILogger<NotificationService> log)
        {
            _context = context;
            _graph = graph;
            _log = log;
        }

        /// <param name="strictGroups">true: a group that can't be read throws (the order email reports it). false: skipped and logged.</param>
        public async Task<List<Recipient>> ResolveAsync(string eventType, bool strictGroups = false)
        {
            var routes = await _context.NotificationRoutes.AsNoTracking()
                .Where(r => r.EventType == eventType && r.IsActive)
                .ToListAsync();

            var addresses = new Dictionary<string, Recipient>(StringComparer.OrdinalIgnoreCase);

            void Add(string? address)
            {
                if (string.IsNullOrWhiteSpace(address)) return;
                addresses.TryAdd(address.Trim(), new Recipient { EmailAddress = new EmailAddress { Address = address.Trim() } });
            }

            foreach (var route in routes.Where(r => r.RecipientType == "Address"))
                Add(route.Recipient);

            foreach (var route in routes.Where(r => r.RecipientType == "Group"))
            {
                try
                {
                    foreach (var r in await GetGroupMembersAsync(route.Recipient))
                        Add(r.EmailAddress?.Address);
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Could not read members of group {Group} for {Event}", route.Recipient, eventType);
                    if (strictGroups && addresses.Count == 0) throw;
                }
            }

            return addresses.Values.ToList();
        }

        private async Task<List<Recipient>> GetGroupMembersAsync(string groupId)
        {
            var list = new List<Recipient>();
            var members = await _graph.Groups[groupId].Members.GetAsync(c =>
                c.QueryParameters.Select = ["id", "displayName", "mail", "userPrincipalName"]);

            while (members?.Value != null)
            {
                foreach (var m in members.Value.OfType<User>())
                {
                    var address = !string.IsNullOrWhiteSpace(m.Mail) ? m.Mail : m.UserPrincipalName;
                    if (!string.IsNullOrWhiteSpace(address))
                        list.Add(new Recipient { EmailAddress = new EmailAddress { Address = address } });
                }
                if (string.IsNullOrWhiteSpace(members.OdataNextLink)) break;
                members = await _graph.Groups[groupId].Members.WithUrl(members.OdataNextLink).GetAsync();
            }
            return list;
        }
    }
}
