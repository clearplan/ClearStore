using ClearStore.Data;
using ClearStore.Security;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Identity.Web;
using Microsoft.Identity.Web.Resource;
using Microsoft.Identity.Web.UI;
using System.Text.Json.Serialization;

var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(args);

builder.Services.AddMemoryCache();
builder.Services.AddScoped<ClearStore.Services.StockService>();

var initialScopes = builder.Configuration["MicrosoftGraph:Scopes"]?.Split(' ');

builder.Services.AddDistributedSqlServerCache(options =>
{
    options.ConnectionString =
        builder.Configuration.GetConnectionString("StoreContext");
    options.SchemaName = "dbo";
    options.TableName = "TokenCache";

    // you don't actually need this, but i'm doing it anyway
    options.DefaultSlidingExpiration = TimeSpan.FromHours(1);
    options.ExpiredItemsDeletionInterval = TimeSpan.FromHours(1);    
});

builder.Services
    .AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
    .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("AzureAd"))
    .EnableTokenAcquisitionToCallDownstreamApi(initialScopes)
    .AddMicrosoftGraph(builder.Configuration.GetSection("MicrosoftGraph"))
    .AddDistributedTokenCaches();

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ClearStore.Security.StoreAccess>();
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, ClearStore.Security.CapabilityHandler>();
builder.Services.AddScoped<ClearStore.Services.AuditService>();
builder.Services.AddScoped<ClearStore.Services.SettingsService>();
builder.Services.AddScoped<ClearStore.Services.NotificationService>();
builder.Services.AddScoped<ClearStore.Services.OrderWorkflowService>();
builder.Services.AddScoped<ClearStore.Services.OrderEmailService>();
builder.Services.AddHttpClient();
// FedEx replies gzip-compressed: decompress automatically so JSON and error messages are readable.
builder.Services.AddHttpClient(ClearStore.Services.FedExService.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All });
builder.Services.AddScoped<ClearStore.Services.FedExService>();

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("administrators", b => b.RequireAssertion(c =>
        c.User.HasClaim("groups", PermissionGroup.AppAdministrators)
    ));

    // "storeadmins" (may enter the admin area) + one policy per capability: see Security/StoreAccess.cs
    ClearStore.Security.Policies.Register(options);
});

builder.Services.AddDbContext<StoreContext>(options =>
{
    options.UseSqlServer(builder.Configuration.GetConnectionString("StoreContext"));
});

builder.Services.Configure<RouteOptions>(options =>
{
    options.LowercaseQueryStrings = true;
    options.LowercaseUrls = true;
});

builder.Services.Configure<FormOptions>(options =>
{
    options.ValueCountLimit = int.MaxValue;
    options.ValueLengthLimit = int.MaxValue;
    options.MultipartBodyLengthLimit = int.MaxValue;
});

builder.Services.AddRazorPages().AddMvcOptions(options =>
{
    var policy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    options.Filters.Add(new AuthorizeFilter(policy));
}).AddMicrosoftIdentityUI()
.AddJsonOptions(options =>
{
    options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
})
.AddViewOptions(options =>
{
    options.HtmlHelperOptions.FormInputRenderMode = Microsoft.AspNetCore.Mvc.Rendering.FormInputRenderMode.AlwaysUseCurrentCulture;
    options.HtmlHelperOptions.Html5DateRenderingMode = Microsoft.AspNetCore.Mvc.Rendering.Html5DateRenderingMode.CurrentCulture;
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

app.MapRazorPages();

app.Run();