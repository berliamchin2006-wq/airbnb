using System.Security.Claims;
using AirbnbBooking;
using AirbnbBooking.Data;
using AirbnbBooking.Hubs;
using AirbnbBooking.Middleware;
using AirbnbBooking.Models;
using AirbnbBooking.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using System.IO.Compression;

var builder = WebApplication.CreateBuilder(args);

// File-based SQL Server Express .mdf inside App_Data (portable across directories/machines)
string appDataPath = Path.Combine(builder.Environment.ContentRootPath, "App_Data");
if (!Directory.Exists(appDataPath))
{
    Directory.CreateDirectory(appDataPath);
}
AppDomain.CurrentDomain.SetData("DataDirectory", appDataPath);

string rawConn = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Server=(LocalDB)\\MSSQLLocalDB;AttachDbFilename=|DataDirectory|\\AirbnbBookingDb.mdf;Trusted_Connection=True;MultipleActiveResultSets=True;TrustServerCertificate=True";
string resolvedConn = rawConn.Replace("|DataDirectory|", appDataPath);

// Brotli + Gzip HTTP Response Compression
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["image/svg+xml"]);
});
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

// MVC & SignalR
builder.Services.AddControllersWithViews();
builder.Services.AddSignalR();

// Module 8: EF Core Optimized Connection Pooling + SplitQuery (prevents Cartesian explosion warnings)
builder.Services.AddDbContextPool<DB>(options =>
    options.UseSqlServer(
        resolvedConn,
        sql =>
        {
            sql.EnableRetryOnFailure(maxRetryCount: 3);
            sql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
        }));

// Core Utilities & Services
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<RateLimitTelemetry>();
builder.Services.AddScoped<Helper>();
builder.Services.AddScoped<EmailService>();
builder.Services.AddScoped<PricingService>();

// Module 1: Manual Cookie-Based Authentication (Strictly NO ASP.NET Core Identity Framework)
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "StayNest.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromDays(14);
        options.SlidingExpiration = true;
        options.Events = new CookieAuthenticationEvents
        {
            OnValidatePrincipal = async context =>
            {
                var userIdStr = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!int.TryParse(userIdStr, out int userId))
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    return;
                }

                var db = context.HttpContext.RequestServices.GetRequiredService<DB>();
                var helper = context.HttpContext.RequestServices.GetRequiredService<Helper>();

                var user = await db.Users.AsNoTracking()
                    .Select(u => new { u.Id, u.IsActive, u.Role })
                    .FirstOrDefaultAsync(u => u.Id == userId);

                var cookieRole = context.Principal?.FindFirstValue(ClaimTypes.Role);
                if (user == null || !user.IsActive ||
                    !string.Equals(user.Role, cookieRole, StringComparison.OrdinalIgnoreCase))
                {
                    context.RejectPrincipal();
                    context.HttpContext.Response.Cookies.Delete("StayNest_RefreshToken");
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    return;
                }

                // Immediately invalidate cookie if bound session token was revoked, expired, or missing
                var sessionIdStr = context.Principal?.FindFirstValue("SessionId");
                if (int.TryParse(sessionIdStr, out int sessionId))
                {
                    bool sessionActive = await db.UserSessionTokens.AsNoTracking()
                        .AnyAsync(t => t.Id == sessionId && t.UserId == userId && !t.IsRevoked && t.ExpiresAt > DateTime.Now);
                    if (!sessionActive)
                    {
                        context.RejectPrincipal();
                        context.HttpContext.Response.Cookies.Delete("StayNest_RefreshToken");
                        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                        return;
                    }
                }
                else if (context.HttpContext.Request.Cookies.TryGetValue("StayNest_RefreshToken", out var rawToken) &&
                         !string.IsNullOrWhiteSpace(rawToken))
                {
                    string tokenHash = helper.ComputeSha256(rawToken);
                    var token = await db.UserSessionTokens.AsNoTracking()
                        .FirstOrDefaultAsync(t => t.TokenHash == tokenHash && t.UserId == userId);
                    if (token == null || token.IsRevoked || token.ExpiresAt <= DateTime.Now)
                    {
                        context.RejectPrincipal();
                        context.HttpContext.Response.Cookies.Delete("StayNest_RefreshToken");
                        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                        return;
                    }
                }
                else
                {
                    // Reject unbound cookies that carry neither SessionId nor a valid refresh token
                    context.RejectPrincipal();
                    context.HttpContext.Response.Cookies.Delete("StayNest_RefreshToken");
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    return;
                }
            }
        };
    });

builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromHours(2);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});

var app = builder.Build();

// Apply EF Core Code-First Migrations & Seed Sample Data (fail fast on migration errors — no EnsureCreated fallback)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<DB>();
    var helper = scope.ServiceProvider.GetRequiredService<Helper>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

    try
    {
        db.Database.Migrate();
        DbSeeder.Seed(db, helper);
        DbSeeder.EnsureSeededShowroomPhotos(db);
        DbSeeder.EnsureSeededPublishedReviews(db);
        helper.MigrateLegacyEncryptedBankAccountsAsync(db).GetAwaiter().GetResult();
        helper.SyncReviewVisibilityAndAggregateAsync(db, forceAll: true).GetAwaiter().GetResult();
    }
    catch (Exception ex)
    {
        logger.LogCritical(ex, "Database migration or seeding failed. Ensure SQL Server LocalDB is available and EF Core migrations are valid.");
        throw;
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseResponseCompression();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        bool versioned = ctx.Context.Request.Query.ContainsKey("v");
        ctx.Context.Response.Headers.CacheControl = versioned
            ? "public,max-age=31536000,immutable"
            : "public,max-age=86400";
    }
});
app.UseRouting();

app.UseSession();
app.UseAuthentication();

// Automatic Rotating Persistent Session Token Renewal when cookie expired
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated != true &&
        context.Request.Cookies.ContainsKey("StayNest_RefreshToken"))
    {
        var db = context.RequestServices.GetRequiredService<DB>();
        var helper = context.RequestServices.GetRequiredService<Helper>();
        await helper.RotateSessionTokenIfNeededAsync(db);
    }
    await next();
});

// Module 8: Sliding-Window Rate Limiting & Brute-Force Protection Middleware (after Auth so audit logs capture real actor)
app.UseMiddleware<RateLimitMiddleware>();

app.UseAuthorization();

app.MapHub<StayHub>("/hubs/stay");

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Property}/{action=Catalog}/{id?}");

app.Run();
