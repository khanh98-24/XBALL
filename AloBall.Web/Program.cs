using Microsoft.AspNetCore.DataProtection;
using AloBall.Web.Data;
using AloBall.Web.Data.Entities;
using AloBall.Web.Security;
using AloBall.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

// Kích hoạt tương thích timestamp cho Npgsql với các trường DateTime không gắn Kind UTC
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var builder = WebApplication.CreateBuilder(args);

// Hỗ trợ cổng động $PORT do Vercel / Render / Cloud container cấp phát (fallback 8080 trong Dockerfile)
var dynamicPort = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(dynamicPort) &&
    int.TryParse(dynamicPort, out var parsedPort) &&
    parsedPort is >= 1024 and <= 65535)
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{parsedPort}");
}

// Hardening Kestrel: ẩn header Server và giới hạn kích thước request chống DoS
builder.WebHost.ConfigureKestrel(serverOptions =>
{
    serverOptions.AddServerHeader = false;
    serverOptions.Limits.MaxRequestBodySize = 15 * 1024 * 1024; // 15 MB
    serverOptions.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
    serverOptions.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
});

// Cấu hình Database Provider:
var isProduction = builder.Environment.IsProduction();
var rawPg = builder.Configuration.GetConnectionString("PostgreSqlConnection")
    ?? Environment.GetEnvironmentVariable("POSTGRES_CONNECTION")
    ?? Environment.GetEnvironmentVariable("POSTGRES_URL")
    ?? Environment.GetEnvironmentVariable("DATABASE_URL");
var pgConnection = ConvertPostgresUriToConnectionString(rawPg);
string sqliteConnection;
if (!string.IsNullOrEmpty(builder.Configuration.GetConnectionString("DefaultConnection")))
{
    sqliteConnection = builder.Configuration.GetConnectionString("DefaultConnection")!;
}
else if (builder.Environment.IsDevelopment())
{
    sqliteConnection = "Data Source=AloBall.db";
}
else
{
    // Trên Vercel/Container: chỉ có thư mục /tmp có quyền ghi (Read-Write)
    var tempDbPath = Path.Combine(Path.GetTempPath(), "Xball.db");
    sqliteConnection = $"Data Source={tempDbPath}";
}

if (isProduction && string.IsNullOrWhiteSpace(pgConnection))
{
    throw new InvalidOperationException(
        "CRITICAL: Production environment requires a valid PostgreSQL connection string via 'ConnectionStrings:PostgreSqlConnection', 'POSTGRES_CONNECTION', 'POSTGRES_URL', or 'DATABASE_URL'. Ephemeral SQLite fallback is strictly prohibited in Production to protect data persistence.");
}

builder.Services.AddDbContext<ApplicationDbContext>(options =>
{
    if (!string.IsNullOrEmpty(pgConnection))
    {
        options.UseNpgsql(pgConnection);
    }
    else
    {
        options.UseSqlite(sqliteConnection);
    }
});

// Cấu hình ASP.NET Core Identity (chính sách mật khẩu, lockout & bảo mật được củng cố trong AddAloBallSecurity)
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.SignIn.RequireConfirmedAccount = false;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders();

// Tự động kích hoạt Đăng nhập 1 chạm bằng Google (OAuth 2.0) khi có biến môi trường GOOGLE_CLIENT_ID & GOOGLE_CLIENT_SECRET
var googleClientId = builder.Configuration["Authentication:Google:ClientId"]
    ?? Environment.GetEnvironmentVariable("GOOGLE_CLIENT_ID");
var googleClientSecret = builder.Configuration["Authentication:Google:ClientSecret"]
    ?? Environment.GetEnvironmentVariable("GOOGLE_CLIENT_SECRET");
if (!string.IsNullOrWhiteSpace(googleClientId) && !string.IsNullOrWhiteSpace(googleClientSecret))
{
    builder.Services.AddAuthentication().AddGoogle(options =>
    {
        options.ClientId = googleClientId.Trim();
        options.ClientSecret = googleClientSecret.Trim();
        options.CallbackPath = "/signin-google";
    });
}

// Đăng ký Data Protection với PostgreSQL persistent key ring khi có PostgreSQL
if (!string.IsNullOrEmpty(pgConnection))
{
    var dp = builder.Services.AddDataProtection()
        .PersistKeysToDbContext<ApplicationDbContext>()
        .SetApplicationName("Xball");

    var certBase64 = Environment.GetEnvironmentVariable("DATA_PROTECTION_CERT_BASE64");
    var certPass = Environment.GetEnvironmentVariable("DATA_PROTECTION_CERT_PASSWORD");
    if (!string.IsNullOrWhiteSpace(certBase64))
    {
        try
        {
            var certBytes = Convert.FromBase64String(certBase64);
            var cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(
                certBytes,
                certPass,
                System.Security.Cryptography.X509Certificates.X509KeyStorageFlags.MachineKeySet |
                System.Security.Cryptography.X509Certificates.X509KeyStorageFlags.EphemeralKeySet);
            dp.ProtectKeysWithCertificate(cert);
        }
        catch
        {
            // Nếu chứng chỉ không hợp lệ, giữ nguyên lưu trữ bảng PostgreSQL an toàn qua network ACL
        }
    }
}
else
{
    // Trên Vercel/Container: ContentRootPath là read-only.
    // Dùng Path.GetTempPath() (/tmp) để lưu DataProtection keys an toàn không bị lỗi EROFS
    try
    {
        var baseKeysPath = builder.Environment.IsDevelopment()
            ? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "DataProtection-Keys")
            : Path.Combine(Path.GetTempPath(), "Xball-DataProtection-Keys");

        var keysDirectory = new DirectoryInfo(baseKeysPath);
        if (!keysDirectory.Exists)
        {
            keysDirectory.Create();
        }
        builder.Services.AddDataProtection()
            .PersistKeysToFileSystem(keysDirectory)
            .SetApplicationName("Xball");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"WARNING: Không thể tạo thư mục DataProtection keys: {ex.Message}. Sử dụng bộ nhớ tạm thời.");
        builder.Services.AddDataProtection()
            .SetApplicationName("Xball");
    }
}

// Kích hoạt Module Bảo Mật Cốt Lõi Xball (Headers, CSP, Rate Limiting, Lockout, Cookies, SSRF Proxy, ForwardedHeaders)
builder.Services.AddAloBallSecurity(builder.Configuration, builder.Environment);

// Đăng ký các Business Services
builder.Services.AddScoped<ITeamAuthorizationService, TeamAuthorizationService>();
builder.Services.AddScoped<IAttendanceCalculationEngine, AttendanceCalculationEngine>();
builder.Services.AddScoped<IMatchmakingService, MatchmakingService>();
builder.Services.AddScoped<ISheetsIntegrationService, SheetsIntegrationService>();
builder.Services.AddScoped<IFireKeepingService, FireKeepingService>();
builder.Services.AddScoped<ITeamMessagingService, TeamMessagingService>();
builder.Services.AddScoped<IRefereeCoordinationService, RefereeCoordinationService>();
builder.Services.AddScoped<IPitchBookingService, PitchBookingService>();
builder.Services.AddScoped<IFinanceService, FinanceService>();
builder.Services.AddScoped<IMatchSplitBillService, MatchSplitBillService>();
builder.Services.AddScoped<ILoanMarketService, LoanMarketService>();
builder.Services.AddScoped<IAloballStarsService, AloballStarsService>();
builder.Services.AddScoped<IMatchConciergeService, MatchConciergeService>();
builder.Services.AddScoped<ITournamentService, TournamentService>();
builder.Services.AddScoped<IPartnerPortalService, PartnerPortalService>();
builder.Services.AddScoped<IAiMiniFaceService, AiMiniFaceService>();
builder.Services.AddScoped<AloBall.Web.Services.TeamDivision.ITeamDivisionEngine, AloBall.Web.Services.TeamDivision.TeamDivisionEngine>();
builder.Services.AddHttpClient();

builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add<AloBall.Web.Services.AntiforgeryValidationFailedFilter>();
});
builder.Services.AddSignalR();
builder.Services.AddScoped<DomainMutationFilter>();

// Hỗ trợ biến môi trường PORT (Vercel Container quy định)
// Lắng nghe cổng do Vercel cấp qua $PORT hoặc mặc định cổng 8080 (tương thích container non-root)
var port = Environment.GetEnvironmentVariable("PORT") ?? (builder.Environment.IsDevelopment() ? null : "8080");
if (!string.IsNullOrEmpty(port))
{
    builder.WebHost.UseUrls("http://0.0.0.0:" + port);
}
// Khi Development: dùng URL từ launchSettings.json (https://localhost:7035 / http://localhost:5193)

if (string.IsNullOrEmpty(builder.Environment.WebRootPath))
{
    builder.Environment.WebRootPath = Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
}

var app = builder.Build();

app.UseForwardedHeaders();
app.UseAloBallSecurityHeaders();

// Khởi tạo Schema và Dữ liệu CSDL tự động & an toàn
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var logger = scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("DatabaseInit");

    try
    {
        if (db.Database.IsNpgsql())
        {
            logger?.LogInformation("PostgreSQL phát hiện. Đang kiểm tra và áp dụng migrations...");
            var pending = await db.Database.GetPendingMigrationsAsync();
            if (pending.Any())
            {
                await db.Database.MigrateAsync();
                logger?.LogInformation("Đã áp dụng thành công {Count} migration(s).", pending.Count());
            }
            await DbInitializer.EnsureDatabaseSchemaAsync(db);
        }
        else if (db.Database.IsSqlite())
        {
            logger?.LogInformation("SQLite phát hiện. Đang kiểm tra schema...");
            await db.Database.EnsureCreatedAsync();
            await DbInitializer.EnsureDatabaseSchemaAsync(db);
        }

        // SECURITY: Tuyệt đối KHÔNG tự động seed tài khoản demo mật khẩu mặc định (Admin@123456...) trên Production
        // Chỉ chạy SeedDemoDataAsync ở Development hoặc khi Staging bật rõ cờ ALLOW_DEMO_SEED_IN_PRODUCTION=true
        bool allowDemoSeed = app.Environment.IsDevelopment() ||
            string.Equals(Environment.GetEnvironmentVariable("ALLOW_DEMO_SEED_IN_PRODUCTION"), "true", StringComparison.OrdinalIgnoreCase);

        if (allowDemoSeed && !app.Environment.IsEnvironment("Testing") &&
            (!await db.Teams.AnyAsync() ||
             (await db.Teams.AnyAsync(t => t.Slug == "klb-fc") &&
              (!await db.PlayerLoanListings.AnyAsync() ||
               !await db.PitchFlashDeals.AnyAsync() ||
               !await db.Users.AnyAsync(u => u.Email == "treasurer@klbfc.vn") ||
               !await db.Users.AnyAsync(u => u.Email == "statistician@klbfc.vn") ||
               !await db.Users.AnyAsync(u => u.Email == "player.free@xball.vn") ||
               !await db.Users.AnyAsync(u => u.Email == "admin@xball.vn")))))
        {
            logger?.LogInformation("Đang đồng bộ dữ liệu & tài khoản mẫu chuẩn Xball...");
            await DbInitializer.SeedDemoDataAsync(app.Services, db);
        }
        // Đảm bảo đúng 3 vai trò tài khoản (Admin, TeamLeader, Player) tồn tại và đồng bộ dữ liệu cũ
        await AdminBootstrap.EnsureAccountRolesAndMigrateAsync(app.Services);

        if (app.Environment.IsProduction())
        {
            // Production: Khởi tạo an toàn (one-time bootstrap) hoặc promote Super Admin nếu được cấu hình
            await AdminBootstrap.ProvisionSuperAdminAsync(app.Services);
        }

        // Giữ các kèo/lịch mẫu đang mở luôn ở ngày sắp tới để bộ lọc nhanh (Tối nay/SOS/Cuối tuần) luôn sống động
        // Tuyệt đối không đụng vào dữ liệu của người dùng thật
        if (!app.Environment.IsEnvironment("Testing"))
        {
            await DbInitializer.RefreshExpiredDemoListingsAsync(db);
        }
    }
    catch (Exception ex)
    {
        logger?.LogError(ex, "Lỗi xảy ra trong quá trình khởi tạo cơ sở dữ liệu khi khởi động ứng dụng.");
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        var path = ctx.Context.Request.Path.Value ?? string.Empty;
        var hasVersion = ctx.Context.Request.Query.ContainsKey("v");
        if (hasVersion
            || path.StartsWith("/media/", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/video.mp4", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/lib/", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers["Cache-Control"] = "public, max-age=31536000, immutable";
            ctx.Context.Response.Headers["CDN-Cache-Control"] = "public, s-maxage=31536000";
        }
        else
        {
            ctx.Context.Response.Headers["Cache-Control"] = "public, max-age=86400";
            ctx.Context.Response.Headers["CDN-Cache-Control"] = "public, s-maxage=604800, stale-while-revalidate=86400";
        }
    }
});

app.UseRouting();

app.UseAuthentication();
app.UseAloBallMaintenanceMode();
app.UseAloBallRateLimiting();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.MapControllerRoute(
    name: "team_public",
    pattern: "doi/{slug}",
    defaults: new { controller = "Teams", action = "PublicProfile" });

app.MapControllerRoute(
    name: "player_public",
    pattern: "cau-thu/{id}",
    defaults: new { controller = "Teams", action = "PlayerPublicProfile" });

app.MapHub<AloBall.Web.Hubs.MatchScoreHub>("/hubs/match-score");

app.MapGet("/api/health", async (IServiceProvider sp) =>
{
    using var healthScope = sp.CreateScope();
    var db = healthScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var env = healthScope.ServiceProvider.GetRequiredService<IWebHostEnvironment>();

    bool canConnect = false;
    string? devErrorType = null;
    try
    {
        canConnect = await db.Database.CanConnectAsync();
    }
    catch (Exception ex)
    {
        devErrorType = ex.GetType().Name;
    }

    // SECURITY: Trên Production chỉ trả về trạng thái tối giản, tuyệt đối không rò rỉ thông tin DB/stack/cấu hình nội bộ
    if (!env.IsDevelopment())
    {
        return canConnect
            ? Results.Ok(new { status = "OK" })
            : Results.Json(new { status = "Degraded" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Ok(new
    {
        status = canConnect ? "OK" : "Degraded",
        environment = env.EnvironmentName,
        canConnect,
        isNpgsql = db.Database.IsNpgsql(),
        isSqlite = db.Database.IsSqlite(),
        errorType = devErrorType
    });
});

app.Run();

static string? ConvertPostgresUriToConnectionString(string? uriOrConnStr)
{
    if (string.IsNullOrWhiteSpace(uriOrConnStr)) return uriOrConnStr;
    if (!uriOrConnStr.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
        !uriOrConnStr.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
    {
        return uriOrConnStr;
    }

    try
    {
        var uri = new Uri(uriOrConnStr);
        var userInfo = uri.UserInfo.Split(':');
        var username = userInfo.Length > 0 ? Uri.UnescapeDataString(userInfo[0]) : "";
        var password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "";
        var database = uri.AbsolutePath.TrimStart('/');
        var port = uri.Port > 0 ? uri.Port : 5432;

        var connBuilder = new Npgsql.NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = port,
            Database = database,
            Username = username,
            Password = password,
            SslMode = Npgsql.SslMode.Require,
            Timeout = 5,
            CommandTimeout = 10
        };
        return connBuilder.ConnectionString;
    }
    catch
    {
        return uriOrConnStr;
    }
}

public partial class Program { }