using ClearStore.Data;
using ClearStore.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ClearStore.Services
{
    public record SettingDefinition(string Key, string Title, string Help, string Default, string Type = "number");

    public class SettingsService
    {
        public static class Keys
        {
            public const string LowStockThreshold = "LowStockThreshold";
            public const string DefaultShipWeightLbs = "DefaultShipWeightLbs";
            public const string VendorUnInvoicedAgingDays = "VendorUnInvoicedAgingDays";
        }

        public static readonly SettingDefinition[] Definitions =
        {
            new(Keys.LowStockThreshold, "Low stock threshold", "An item is 'low' when its quantity is at or below this number. Overridable per product/variant.", "3"),
            new(Keys.DefaultShipWeightLbs, "Default package weight (lbs)", "Used for shipping labels unless an order overrides it.", "5"),
            new(Keys.VendorUnInvoicedAgingDays, "Vendor un-invoiced warning (days)", "Highlight JNI items still not invoiced after this many days.", "30"),
        };

        private readonly StoreContext _context;
        private readonly IMemoryCache _cache;

        public SettingsService(StoreContext context, IMemoryCache cache)
        {
            _context = context;
            _cache = cache;
        }

        private const string CacheKey = "storesettings";

        private async Task<Dictionary<string, string?>> LoadAsync() =>
            (await _cache.GetOrCreateAsync(CacheKey, async e =>
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
                return await _context.StoreSettings.AsNoTracking()
                    .ToDictionaryAsync(s => s.SettingKey, s => s.SettingValue);
            }))!;

        public async Task<string> GetAsync(string key)
        {
            var all = await LoadAsync();
            if (all.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v)) return v!;
            return Definitions.FirstOrDefault(d => d.Key == key)?.Default ?? "";
        }

        public async Task<int> GetIntAsync(string key) =>
            int.TryParse(await GetAsync(key), out var n) ? n : int.Parse(Definitions.First(d => d.Key == key).Default);

        public async Task<decimal> GetDecimalAsync(string key) =>
            decimal.TryParse(await GetAsync(key), out var n) ? n : decimal.Parse(Definitions.First(d => d.Key == key).Default);

        /// <summary>Upserts a value on the current context (caller saves) and clears the cache.</summary>
        public async Task SetAsync(string key, string? value, string user)
        {
            var row = await _context.StoreSettings.FindAsync(key);
            if (row == null)
            {
                row = new StoreSetting { SettingKey = key };
                _context.StoreSettings.Add(row);
            }
            row.SettingValue = value;
            row.ModifiedBy = user;
            row.ModifiedDate = DateTime.UtcNow;
            _cache.Remove(CacheKey);
        }
    }
}
