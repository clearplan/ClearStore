using ClearStore.Data;
using ClearStore.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClearStore.Services
{
    public class FedExConfig
    {
        public string Environment { get; set; } = "sandbox";      // sandbox | production
        public string ClientId { get; set; } = "";
        public string ClientSecret { get; set; } = "";            // never sent back to the browser
        public bool SecretStored { get; set; }
        public string AccountNumber { get; set; } = "";
        public string ServiceType { get; set; } = "GROUND_HOME_DELIVERY";
        public bool Residential { get; set; } = true;
        public string PickupType { get; set; } = "USE_SCHEDULED_PICKUP";
        public string FromName { get; set; } = "";
        public string FromCompany { get; set; } = "";
        public string FromPhone { get; set; } = "";
        public string FromStreet { get; set; } = "";
        public string FromCity { get; set; } = "";
        public string FromState { get; set; } = "";
        public string FromZip { get; set; } = "";

        public bool IsComplete =>
            !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret) && !string.IsNullOrWhiteSpace(AccountNumber) &&
            !string.IsNullOrWhiteSpace(FromName) && !string.IsNullOrWhiteSpace(FromPhone) && !string.IsNullOrWhiteSpace(FromStreet) &&
            !string.IsNullOrWhiteSpace(FromCity) && !string.IsNullOrWhiteSpace(FromState) && !string.IsNullOrWhiteSpace(FromZip);

        public string BaseUrl => Environment == "production" ? "https://apis.fedex.com" : "https://apis-sandbox.fedex.com";
    }

    public class FedExException : Exception { public FedExException(string m) : base(m) { } }

    /// <summary>FedEx Ship API (REST): OAuth client-credentials token, create shipment (PDF label), cancel shipment.</summary>
    public class FedExService
    {
        public static readonly string[] ServiceTypes = { "GROUND_HOME_DELIVERY", "FEDEX_GROUND", "FEDEX_2_DAY", "STANDARD_OVERNIGHT" };
        public static readonly string[] PickupTypes = { "USE_SCHEDULED_PICKUP", "DROPOFF_AT_FEDEX_LOCATION", "CONTACT_FEDEX_TO_SCHEDULE" };
        private const string P = "FedEx.";
        private const string SecretPrefix = "enc1:";

        private readonly SettingsService _settings;
        private readonly StoreContext _context;
        private readonly IDataProtector _protector;
        private readonly IHttpClientFactory _http;
        private readonly IMemoryCache _cache;

        public FedExService(SettingsService settings, StoreContext context, IDataProtectionProvider dp, IHttpClientFactory http, IMemoryCache cache)
        {
            _settings = settings; _context = context; _http = http; _cache = cache;
            _protector = dp.CreateProtector("ClearStore.FedEx.Secret.v1");
        }

        // ---------- configuration (StoreSetting rows; secret encrypted) ----------

        public async Task<FedExConfig> GetConfigAsync()
        {
            var cfg = new FedExConfig
            {
                Environment = Or(await _settings.GetAsync(P + "Environment"), "sandbox"),
                ClientId = await _settings.GetAsync(P + "ClientId"),
                AccountNumber = await _settings.GetAsync(P + "AccountNumber"),
                ServiceType = Or(await _settings.GetAsync(P + "ServiceType"), "GROUND_HOME_DELIVERY"),
                Residential = (await _settings.GetAsync(P + "Residential")) != "false",
                PickupType = Or(await _settings.GetAsync(P + "PickupType"), "USE_SCHEDULED_PICKUP"),
                FromName = await _settings.GetAsync(P + "FromName"),
                FromCompany = await _settings.GetAsync(P + "FromCompany"),
                FromPhone = await _settings.GetAsync(P + "FromPhone"),
                FromStreet = await _settings.GetAsync(P + "FromStreet"),
                FromCity = await _settings.GetAsync(P + "FromCity"),
                FromState = await _settings.GetAsync(P + "FromState"),
                FromZip = await _settings.GetAsync(P + "FromZip"),
            };
            var stored = await _settings.GetAsync(P + "ClientSecret");
            cfg.SecretStored = !string.IsNullOrEmpty(stored);
            if (stored.StartsWith(SecretPrefix))
            {
                try { cfg.ClientSecret = _protector.Unprotect(stored[SecretPrefix.Length..]); }
                catch { cfg.ClientSecret = ""; }   // encrypted under a different key ring (e.g. another machine): must be re-entered
            }
            return cfg;
        }

        private static string Or(string v, string d) => string.IsNullOrWhiteSpace(v) ? d : v;

        /// <summary>Saves the config (caller saves the context). A blank secret keeps the existing one.</summary>
        public async Task SaveConfigAsync(FedExConfig c, string? newSecret, string user)
        {
            await _settings.SetAsync(P + "Environment", c.Environment == "production" ? "production" : "sandbox", user);
            await _settings.SetAsync(P + "ClientId", c.ClientId?.Trim(), user);
            await _settings.SetAsync(P + "AccountNumber", c.AccountNumber?.Trim(), user);
            await _settings.SetAsync(P + "ServiceType", ServiceTypes.Contains(c.ServiceType) ? c.ServiceType : ServiceTypes[0], user);
            await _settings.SetAsync(P + "Residential", c.Residential ? "true" : "false", user);
            await _settings.SetAsync(P + "PickupType", PickupTypes.Contains(c.PickupType) ? c.PickupType : PickupTypes[0], user);
            await _settings.SetAsync(P + "FromName", c.FromName?.Trim(), user);
            await _settings.SetAsync(P + "FromCompany", c.FromCompany?.Trim(), user);
            await _settings.SetAsync(P + "FromPhone", c.FromPhone?.Trim(), user);
            await _settings.SetAsync(P + "FromStreet", c.FromStreet?.Trim(), user);
            await _settings.SetAsync(P + "FromCity", c.FromCity?.Trim(), user);
            await _settings.SetAsync(P + "FromState", c.FromState?.Trim().ToUpperInvariant(), user);
            await _settings.SetAsync(P + "FromZip", c.FromZip?.Trim(), user);
            if (!string.IsNullOrWhiteSpace(newSecret))
                await _settings.SetAsync(P + "ClientSecret", SecretPrefix + _protector.Protect(newSecret.Trim()), user);
        }

        // ---------- FedEx calls ----------

        private async Task<string> TokenAsync(FedExConfig c)
        {
            var key = $"fedex-token:{c.Environment}:{c.ClientId}";
            if (_cache.TryGetValue(key, out string? cached) && cached != null) return cached;

            var client = _http.CreateClient();
            var res = await client.PostAsync(c.BaseUrl + "/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = c.ClientId,
                ["client_secret"] = c.ClientSecret
            }));
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode) throw new FedExException("FedEx sign-in failed: " + Describe(body, (int)res.StatusCode));

            using var doc = JsonDocument.Parse(body);
            var token = doc.RootElement.GetProperty("access_token").GetString()!;
            var secs = doc.RootElement.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600;
            _cache.Set(key, token, TimeSpan.FromSeconds(Math.Max(60, secs - 120)));
            return token;
        }

        /// <summary>Verifies the key/secret by requesting a token (does not create anything).</summary>
        public async Task TestAsync(FedExConfig c)
        {
            if (string.IsNullOrWhiteSpace(c.ClientId) || string.IsNullOrWhiteSpace(c.ClientSecret))
                throw new FedExException("Enter the API key and secret first.");
            _cache.Remove($"fedex-token:{c.Environment}:{c.ClientId}");
            await TokenAsync(c);
        }

        private async Task<JsonDocument> PostAsync(FedExConfig c, HttpMethod method, string path, object payload)
        {
            var token = await TokenAsync(c);
            var req = new HttpRequestMessage(method, c.BaseUrl + path)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Add("X-locale", "en_US");
            var res = await _http.CreateClient().SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            if (res.StatusCode == System.Net.HttpStatusCode.Unauthorized) _cache.Remove($"fedex-token:{c.Environment}:{c.ClientId}");
            if (!res.IsSuccessStatusCode) throw new FedExException(Describe(body, (int)res.StatusCode));
            return JsonDocument.Parse(body);
        }

        private static string Describe(string body, int status)
        {
            try
            {
                using var d = JsonDocument.Parse(body);
                if (d.RootElement.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array)
                {
                    var msgs = errs.EnumerateArray().Select(e =>
                        (e.TryGetProperty("code", out var code) ? code.GetString() + ": " : "") +
                        (e.TryGetProperty("message", out var m) ? m.GetString() : "")).Where(x => x.Length > 0);
                    var text = string.Join("; ", msgs);
                    if (text.Length > 0) return text;
                }
            }
            catch { /* not json */ }
            return $"HTTP {status}";
        }

        private static string Digits(string? s) => Regex.Replace(s ?? "", @"\D", "");

        /// <summary>Wrap a street address into FedEx street lines (max 3 lines of 35 chars).</summary>
        private static string[] StreetLines(string? address)
        {
            var lines = new List<string>();
            foreach (var part in (address ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var cur = "";
                foreach (var w in part.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if ((cur + " " + w).Trim().Length > 35 && cur.Length > 0) { lines.Add(cur); cur = w; }
                    else cur = (cur + " " + w).Trim();
                }
                if (cur.Length > 0) lines.Add(cur);
            }
            if (lines.Count == 0) lines.Add("");
            return lines.Take(3).Select(l => l.Length > 35 ? l[..35] : l).ToArray();
        }

        /// <summary>Creates a shipment and returns (tracking number, PDF label bytes).</summary>
        public async Task<(string Tracking, byte[] Pdf)> CreateLabelAsync(FedExConfig c, ProductOrder o, decimal weightLbs)
        {
            if (!c.IsComplete) throw new FedExException("FedEx isn't fully set up yet (Admin > FedEx).");

            var recipPhone = Digits(o.PhoneNumber);
            if (recipPhone.Length < 10) recipPhone = Digits(c.FromPhone);

            var payload = new
            {
                labelResponseOptions = "LABEL",
                accountNumber = new { value = c.AccountNumber },
                requestedShipment = new
                {
                    shipDatestamp = DateTime.Now.ToString("yyyy-MM-dd"),
                    pickupType = c.PickupType,
                    serviceType = c.ServiceType,
                    packagingType = "YOUR_PACKAGING",
                    shipper = new
                    {
                        contact = new { personName = c.FromName, companyName = c.FromCompany, phoneNumber = Digits(c.FromPhone) },
                        address = new { streetLines = StreetLines(c.FromStreet), city = c.FromCity, stateOrProvinceCode = c.FromState, postalCode = c.FromZip, countryCode = "US" }
                    },
                    recipients = new[]
                    {
                        new
                        {
                            contact = new { personName = (o.Recipient ?? "").Trim(), phoneNumber = recipPhone },
                            address = new
                            {
                                streetLines = StreetLines(o.Address),
                                city = (o.City ?? "").Trim(),
                                stateOrProvinceCode = (o.State ?? "").Trim().ToUpperInvariant(),
                                postalCode = (o.ZipCode ?? "").Trim(),
                                countryCode = "US",
                                residential = c.Residential
                            }
                        }
                    },
                    shippingChargesPayment = new { paymentType = "SENDER" },
                    labelSpecification = new { imageType = "PDF", labelStockType = "PAPER_85X11_TOP_HALF_LABEL" },
                    customerReferences = new[] { new { customerReferenceType = "CUSTOMER_REFERENCE", value = "ClearStore #" + o.ProductOrderId } },
                    requestedPackageLineItems = new[] { new { weight = new { units = "LB", value = Math.Round(weightLbs, 1) } } }
                }
            };

            using var doc = await PostAsync(c, HttpMethod.Post, "/ship/v1/shipments", payload);
            try
            {
                var ts = doc.RootElement.GetProperty("output").GetProperty("transactionShipments")[0];
                var piece = ts.GetProperty("pieceResponses")[0];
                var tracking = piece.TryGetProperty("trackingNumber", out var t) ? t.GetString()
                             : ts.GetProperty("masterTrackingNumber").GetString();
                var label = piece.GetProperty("packageDocuments")[0].GetProperty("encodedLabel").GetString()!;
                return (tracking!, Convert.FromBase64String(label));
            }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException)
            {
                throw new FedExException("FedEx accepted the request but the response had no label. Check the FedEx dashboard before retrying.");
            }
        }

        public async Task CancelAsync(FedExConfig c, string trackingNumber)
        {
            using var _ = await PostAsync(c, HttpMethod.Put, "/ship/v1/shipments/cancel", new
            {
                accountNumber = new { value = c.AccountNumber },
                senderCountryCode = "US",
                trackingNumber,
                deletionControl = "DELETE_ALL_PACKAGES"
            });
        }
    }
}
