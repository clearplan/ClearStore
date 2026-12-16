using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Graph;
using Microsoft.Graph.Models.ODataErrors;
using System.Security.Claims;

namespace ClearStore.Controllers
{
    /// <summary>Proxies the signed-in user's Microsoft 365 profile photo (cached, including "no photo").</summary>
    [Authorize]
    [Route("api/photo")]
    public class PhotoController : Controller
    {
        private readonly GraphServiceClient _graph;
        private readonly IMemoryCache _cache;

        public PhotoController(GraphServiceClient graph, IMemoryCache cache)
        {
            _graph = graph;
            _cache = cache;
        }

        [HttpGet("me")]
        public async Task<IActionResult> Me()
        {
            var key = $"photo:{((ClaimsPrincipal)User).FindFirst("uid")?.Value ?? User.Identity?.Name}";

            if (!_cache.TryGetValue(key, out byte[]? bytes))
            {
                try
                {
                    using var stream = await _graph.Me.Photos["96x96"].Content.GetAsync();
                    if (stream != null)
                    {
                        using var ms = new MemoryStream();
                        await stream.CopyToAsync(ms);
                        bytes = ms.ToArray();
                    }
                }
                catch (ODataError ex) when (ex.ResponseStatusCode is 404)
                {
                    // no photo set
                }
                catch (Exception)
                {
                    // transient/permission problem: don't cache, fall back to initials
                    return NotFound();
                }

                _cache.Set(key, bytes, TimeSpan.FromHours(12));
            }

            if (bytes is null || bytes.Length == 0) return NotFound();

            Response.Headers.CacheControl = "private, max-age=3600";
            return File(bytes, "image/jpeg");
        }
    }
}
