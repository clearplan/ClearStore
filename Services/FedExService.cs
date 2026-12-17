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
        public string PackageLocation { get; set; } = "FRONT";        // where the driver collects packages (Ground pickups)
        public string PickupReadyTime { get; set; } = "14:00:00";
        public string PickupCloseTime { get; set; } = "17:00:00";
        public string FromName { get; set; } = "";
        public string FromCompany { get; set; } = "";
        public string FromPhone { get; set; } = "";
        public string FromStreet { get; set; } = "";
        public string FromStreet2 { get; set; } = "";
        public string FromCity { get; set; } = "";
        public string FromState { get; set; } = "";
        public string FromZip { get; set; } = "";

        public bool IsComplete =>
            !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret) && !string.IsNullOrWhiteSpace(AccountNumber) &&
            !string.IsNullOrWhiteSpace(FromName) && !string.IsNullOrWhiteSpace(FromPhone) && !string.IsNullOrWhiteSpace(FromStreet) &&
            !string.IsNullOrWhiteSpace(FromCity) && !string.IsNullOrWhiteSpace(FromState) && !string.IsNullOrWhiteSpace(FromZip);

        public string[] FromStreetLines => new[] { FromStreet, FromStreet2 }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToArray();

        public string BaseUrl => Environment == "production" ? "https://apis.fedex.com" : "https://apis-sandbox.fedex.com";
    }

    public class FedExException : Exception { public FedExException(string m) : base(m) { } }

    /// <summary>FedEx Ship API (REST): OAuth client-credentials token, create shipment (PDF label), cancel shipment.</summary>
    public class FedExService
    {
        public const string HttpClientName = "fedex";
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
                PackageLocation = Or(await _settings.GetAsync(P + "PackageLocation"), "FRONT"),
                PickupReadyTime = Or(await _settings.GetAsync(P + "PickupReadyTime"), "14:00:00"),
                PickupCloseTime = Or(await _settings.GetAsync(P + "PickupCloseTime"), "17:00:00"),
                FromName = await _settings.GetAsync(P + "FromName"),
                FromCompany = await _settings.GetAsync(P + "FromCompany"),
                FromPhone = await _settings.GetAsync(P + "FromPhone"),
                FromStreet = await _settings.GetAsync(P + "FromStreet"),
                FromStreet2 = await _settings.GetAsync(P + "FromStreet2"),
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

        /// <summary>"2:30 PM", "14:30" or "14:30:00" -> "14:30:00" (falls back to the default).</summary>
        public static string NormalizeTime(string? v, string fallback) =>
            TimeOnly.TryParse(v, out var t) ? t.ToString("HH:mm:ss") : fallback;

        private static string Or(string v, string d) => string.IsNullOrWhiteSpace(v) ? d : v;

        /// <summary>Saves the config (caller saves the context). A blank secret keeps the existing one.</summary>
        public async Task SaveConfigAsync(FedExConfig c, string? newSecret, string user)
        {
            await _settings.SetAsync(P + "Environment", c.Environment == "production" ? "production" : "sandbox", user);
            await _settings.SetAsync(P + "ClientId", c.ClientId?.Trim(), user);
            await _settings.SetAsync(P + "AccountNumber", Digits(c.AccountNumber), user);   // digits only: spaces/dashes make FedEx reject it
            await _settings.SetAsync(P + "ServiceType", ServiceTypes.Contains(c.ServiceType) ? c.ServiceType : ServiceTypes[0], user);
            await _settings.SetAsync(P + "Residential", c.Residential ? "true" : "false", user);
            await _settings.SetAsync(P + "PickupType", PickupTypes.Contains(c.PickupType) ? c.PickupType : PickupTypes[0], user);
            await _settings.SetAsync(P + "PackageLocation", string.IsNullOrWhiteSpace(c.PackageLocation) ? "FRONT" : c.PackageLocation.Trim().ToUpperInvariant(), user);
            await _settings.SetAsync(P + "PickupReadyTime", NormalizeTime(c.PickupReadyTime, "14:00:00"), user);
            await _settings.SetAsync(P + "PickupCloseTime", NormalizeTime(c.PickupCloseTime, "17:00:00"), user);
            await _settings.SetAsync(P + "FromName", c.FromName?.Trim(), user);
            await _settings.SetAsync(P + "FromCompany", c.FromCompany?.Trim(), user);
            await _settings.SetAsync(P + "FromPhone", c.FromPhone?.Trim(), user);
            await _settings.SetAsync(P + "FromStreet", c.FromStreet?.Trim(), user);
            await _settings.SetAsync(P + "FromStreet2", c.FromStreet2?.Trim(), user);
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

            var client = _http.CreateClient(HttpClientName);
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
            var res = await _http.CreateClient(HttpClientName).SendAsync(req);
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
                        e.ValueKind != JsonValueKind.Object ? e.ToString() :
                        (e.TryGetProperty("code", out var code) ? code.ToString() + ": " : "") +
                        (e.TryGetProperty("message", out var m) ? m.ToString() : "") +
                        (e.TryGetProperty("parameterList", out var pl) && pl.ValueKind == JsonValueKind.Array
                            ? " [" + string.Join(", ", pl.EnumerateArray().Select(x => (x.TryGetProperty("key", out var k) ? k.ToString() + "=" : "") + (x.TryGetProperty("value", out var v) ? v.ToString() : ""))) + "]" : "")
                        ).Where(x => x.Length > 0);
                    var text = string.Join("; ", msgs);
                    if (text.Length > 0) return text;
                }
            }
            catch { /* not json */ }
            // Unknown shape: show what FedEx actually said (it contains no credentials) so the cause can be fixed.
            var snippet = Regex.Replace(body ?? "", @"\s+", " ").Trim();
            if (snippet.Length > 600) snippet = snippet[..600] + "…";
            return snippet.Length == 0 ? $"HTTP {status} (empty response)" : $"HTTP {status}: {snippet}";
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
        public async Task<(string Tracking, byte[] Pdf)> CreateLabelAsync(FedExConfig c, ProductOrder o, decimal weightLbs, bool? residential = null)
        {
            if (!c.IsComplete) throw new FedExException("FedEx isn't fully set up yet (Admin > FedEx).");

            var recipPhone = Digits(o.PhoneNumber);
            if (recipPhone.Length < 10) recipPhone = Digits(c.FromPhone);

            var payload = new
            {
                labelResponseOptions = "LABEL",
                accountNumber = new { value = Digits(c.AccountNumber) },
                requestedShipment = new
                {
                    shipDatestamp = DateTime.Now.ToString("yyyy-MM-dd"),
                    pickupType = c.PickupType,
                    serviceType = c.ServiceType,
                    packagingType = "YOUR_PACKAGING",
                    shipper = new
                    {
                        contact = new { personName = c.FromName, companyName = c.FromCompany, phoneNumber = Digits(c.FromPhone) },
                        address = new { streetLines = StreetLines(string.Join("\n", c.FromStreetLines)), city = c.FromCity, stateOrProvinceCode = c.FromState, postalCode = c.FromZip, countryCode = "US" }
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
                                residential = residential ?? c.Residential
                            }
                        }
                    },
                    totalWeight = Math.Round(weightLbs, 1),
                    shippingChargesPayment = new { paymentType = "SENDER", payor = new { responsibleParty = new { accountNumber = new { value = Digits(c.AccountNumber) } } } },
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
                accountNumber = new { value = Digits(c.AccountNumber) },
                senderCountryCode = "US",
                trackingNumber,
                deletionControl = "DELETE_ALL_PACKAGES"
            });
        }

        // ---------- Address Validation ----------

        public record AddressCheck(bool Valid, bool Changed, string Street, string City, string State, string Zip, string? Classification, List<string> Problems);

        private static string Squash(string? s) => Regex.Replace((s ?? "").ToUpperInvariant(), "[^A-Z0-9]", "");

        /// <summary>Validate/standardize a US recipient address (POST /address/v1/addresses/resolve).</summary>
        public async Task<AddressCheck> ValidateAddressAsync(FedExConfig c, string? street, string? city, string? state, string? zip)
        {
            var payload = new
            {
                addressesToValidate = new[]
                {
                    new
                    {
                        address = new { streetLines = StreetLines(street), city = (city ?? "").Trim(), stateOrProvinceCode = (state ?? "").Trim().ToUpperInvariant(), postalCode = (zip ?? "").Trim(), countryCode = "US" },
                        clientReferenceId = "order"
                    }
                }
            };
            using var doc = await PostAsync(c, HttpMethod.Post, "/address/v1/addresses/resolve", payload);
            var arr = doc.RootElement.TryGetProperty("output", out var o) && o.TryGetProperty("resolvedAddresses", out var ra) ? ra : default;
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0)
                return new AddressCheck(false, false, street ?? "", city ?? "", state ?? "", zip ?? "", null, new() { "FedEx could not match this address." });

            var a = arr[0];
            string Attr(string name)
            {
                if (a.TryGetProperty("attributes", out var at) && at.ValueKind == JsonValueKind.Object)
                    foreach (var p in at.EnumerateObject())
                        if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value.ToString().ToLowerInvariant();
                return "";
            }

            var lines = a.TryGetProperty("streetLinesToken", out var sl) && sl.ValueKind == JsonValueKind.Array
                ? sl.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : new List<string>();
            var rCity = a.TryGetProperty("city", out var ci) ? ci.GetString() ?? "" : "";
            var rState = a.TryGetProperty("stateOrProvinceCode", out var st) ? st.GetString() ?? "" : "";
            var rZip = a.TryGetProperty("parsedPostalCode", out var pz) && pz.TryGetProperty("base", out var bz) ? bz.GetString() ?? "" : "";
            var cls = a.TryGetProperty("classification", out var cl) ? cl.GetString() : null;

            var problems = new List<string>();
            if (Attr("Resolved") == "false") problems.Add("FedEx couldn't resolve this to a real address.");
            if (Attr("DPV") == "false") problems.Add("The street address couldn't be confirmed as a deliverable address.");
            if (Attr("InterpolatedStreetAddress") == "true") problems.Add("The house number couldn't be confirmed on that street.");
            if (Attr("SuiteRequiredButMissing") == "true") problems.Add("An apartment / suite number appears to be missing.");
            if (a.TryGetProperty("postOfficeBox", out var pob) && pob.ValueKind == JsonValueKind.True) problems.Add("This is a P.O. box (FedEx Ground can't deliver to P.O. boxes).");
            if (lines.Count == 0 || string.IsNullOrEmpty(rZip)) problems.Add("FedEx returned an incomplete address.");

            // FedEx can't add or keep apartment/suite details: re-attach ours if it dropped them
            var newStreet = string.Join(", ", lines);
            var sec = Regex.Match(street ?? "", @"(?i)\b(apt|apartment|unit|suite|ste|bldg|building|floor|fl|room|rm)\b\.?\s*#?\s*\S+|#\s*\S+");
            if (sec.Success && !Squash(newStreet).Contains(Squash(sec.Value))) newStreet = (newStreet + " " + sec.Value).Trim();

            var changed = Squash(newStreet) != Squash(street) || Squash(rCity) != Squash(city) || Squash(rState) != Squash(state) || (rZip.Length > 0 && Squash(rZip) != Squash((zip ?? "").Split('-')[0]));
            return new AddressCheck(problems.Count == 0, changed, newStreet, rCity, rState, rZip, cls, problems);
        }

        // ---------- Pickup Request (FedEx Ground) ----------

        public record PickupOption(string Date, bool Available, string? CutOff, string? DefaultReady, List<string> ReadyTimes, List<string> LatestTimes);

        /// <summary>Which times FedEx can pick up on a given day (POST /pickup/v1/pickups/availabilities).</summary>
        public async Task<List<PickupOption>> GetPickupOptionsAsync(FedExConfig c, DateOnly date)
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            var payload = new
            {
                pickupAddress = new { postalCode = c.FromZip, countryCode = "US", stateOrProvinceCode = c.FromState, city = c.FromCity, streetLines = StreetLines(string.Join("\n", c.FromStreetLines)) },
                dispatchDate = date.ToString("yyyy-MM-dd"),
                pickupRequestType = new[] { date <= today ? "SAME_DAY" : "FUTURE_DAY" },
                carriers = new[] { "FDXG" },
                countryRelationship = "DOMESTIC"
            };
            using var doc = await PostAsync(c, HttpMethod.Post, "/pickup/v1/pickups/availabilities", payload);
            var list = new List<PickupOption>();
            if (doc.RootElement.TryGetProperty("output", out var o) && o.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array)
                foreach (var x in opts.EnumerateArray())
                {
                    string? S(string n) => x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    List<string> L(string n) => x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(e => e.GetString() ?? "").Where(e => e.Length > 0).ToList() : new();
                    list.Add(new PickupOption(S("pickupDate") ?? date.ToString("yyyy-MM-dd"), !x.TryGetProperty("available", out var av) || av.ValueKind != JsonValueKind.False,
                        S("cutOffTime"), S("defaultReadyTime"), L("readyTimeOptions"), L("latestTimeOptions")));
                }
            return list;
        }

        /// <summary>Request a Ground pickup. Returns (confirmation code, location).</summary>
        public async Task<(string Code, string? Location)> CreatePickupAsync(FedExConfig c, DateOnly date, string readyTime, string closeTime)
        {
            if (!c.IsComplete) throw new FedExException("FedEx isn't fully set up yet (Admin > FedEx).");
            var payload = new
            {
                associatedAccountNumber = new { value = c.AccountNumber },
                originDetail = new
                {
                    pickupLocation = new
                    {
                        contact = new { personName = c.FromName, phoneNumber = Digits(c.FromPhone) },
                        address = new { streetLines = StreetLines(string.Join("\n", c.FromStreetLines)), city = c.FromCity, stateOrProvinceCode = c.FromState, postalCode = c.FromZip, countryCode = "US" }
                    },
                    packageLocation = c.PackageLocation,
                    readyDateTimestamp = $"{date:yyyy-MM-dd}T{NormalizeTime(readyTime, c.PickupReadyTime)}Z",
                    customerCloseTime = NormalizeTime(closeTime, c.PickupCloseTime)
                },
                carrierCode = "FDXG"
            };
            using var doc = await PostAsync(c, HttpMethod.Post, "/pickup/v1/pickups", payload);
            var o = doc.RootElement.GetProperty("output");
            var code = o.TryGetProperty("pickupConfirmationCode", out var pc) ? pc.GetString() : null;
            if (string.IsNullOrEmpty(code)) throw new FedExException("FedEx accepted the pickup request but returned no confirmation code.");
            return (code, o.TryGetProperty("location", out var l) ? l.GetString() : null);
        }

        public async Task CancelPickupAsync(FedExConfig c, string confirmationCode, DateOnly date)
        {
            using var _ = await PostAsync(c, HttpMethod.Put, "/pickup/v1/pickups/cancel", new
            {
                associatedAccountNumber = new { value = c.AccountNumber },
                pickupConfirmationCode = confirmationCode,
                carrierCode = "FDXG",
                scheduledDate = date.ToString("yyyy-MM-dd")
            });
        }
    }
}
