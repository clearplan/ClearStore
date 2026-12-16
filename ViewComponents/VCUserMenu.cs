using ClearStore.Services;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace ClearStore.ViewComponents
{
    public record UserMenuModel(string Name, string Email, string Initials, string Version);

    public class VCUserMenu : ViewComponent
    {
        public IViewComponentResult Invoke()
        {
            var user = (ClaimsPrincipal)User;
            var name = user.FindFirst("name")?.Value ?? user.Identity?.Name ?? "User";
            var email = user.FindFirst("preferred_username")?.Value ?? string.Empty;

            var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var initials = parts.Length switch
            {
                0 => "?",
                1 => parts[0][..1].ToUpperInvariant(),
                _ => (parts[0][..1] + parts[^1][..1]).ToUpperInvariant()
            };

            return View(new UserMenuModel(name, email, initials, AppVersion.Display));
        }
    }
}
