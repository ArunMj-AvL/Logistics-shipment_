using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text;
using Logistics.Core.Data;
using Logistics.Core.Domain;
using Logistics.Web.Access;
using Logistics.Web.Auth;
using Logistics.Web.Seeding;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Logistics.Web.Api;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Logistics.Web.Intake;

var builder = WebApplication.CreateBuilder(args);

// Typed settings. The host refuses to start if a required value is missing.
// Values come from the environment, never from source code.
builder.Services
    .AddOptions<DatabaseSettings>()
    .Bind(builder.Configuration.GetSection("ConnectionStrings"))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<AuthSettings>()
    .Configure(o => o.SigningKey = builder.Configuration["JWT_SIGNING_KEY"] ?? "")
    .ValidateDataAnnotations()
    .ValidateOnStart();

var connectionString = builder.Configuration.GetConnectionString("Default");
builder.Services.AddDbContext<LogisticsDbContext>(options => options.UseNpgsql(connectionString));

// Established library for sign-in: standard JWT bearer validation. No custom cryptography.
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();
builder.Services
    .AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<AuthSettings>>((jwt, auth) =>
    {
        jwt.MapInboundClaims = false;   // keep the claim named "sub"
        jwt.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = AuthSettings.Issuer,
            ValidAudience = AuthSettings.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(auth.Value.SigningKey)),
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateIssuerSigningKey = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1)
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddScoped<AccessResolver>();

builder.Services.AddHealthChecks()
    .AddDbContextCheck<LogisticsDbContext>("database", tags: new[] { "ready" });

var app = builder.Build();
_ = IntakeLimits.From(app.Configuration);

// Synthetic data only in Development and Testing, and only when a seed password is provided.
var isDevOrTest = app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing");
if (isDevOrTest)
{
    var seedPassword = app.Configuration["SEED_USER_PASSWORD"];
    if (!string.IsNullOrWhiteSpace(seedPassword))
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogisticsDbContext>();
        await DevSeeder.SeedAsync(db, seedPassword);
        await IntakeSeeder.SeedAsync(db);
    }
}

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

// P00 contracts. Unchanged.
// Liveness must NOT depend on the database (P00 contract). Readiness checks it.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") });
app.MapGet("/api/v1/platform", () => TypedResults.Ok(new
{
    product = "Transport & Logistics Management",
    phase = "P00",
    profile = "foundation",
    version = typeof(Program).Assembly.GetName().Version?.ToString(3)
}));

// Development-only token endpoint. It does not exist in Production.
// The token says only WHO the user is. Permissions are never put in the token.
if (isDevOrTest)
{
    app.MapPost("/api/v1/auth/token", async (
        TokenRequest request,
        LogisticsDbContext db,
        IOptions<AuthSettings> auth,
        CancellationToken ct) =>
    {
        if (string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrEmpty(request.Password))
            return Results.Unauthorized();

        var user = await db.UserAccounts.AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserName == request.UserName && u.IsEnabled, ct);
        if (user is null) return Results.Unauthorized();

        var check = new PasswordHasher<UserAccount>().VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (check == PasswordVerificationResult.Failed) return Results.Unauthorized();

        var lifetime = TimeSpan.FromMinutes(60);
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = AuthSettings.Issuer,
            Audience = AuthSettings.Audience,
            Subject = new ClaimsIdentity(new[] { new Claim("sub", user.Id.ToString()) }),
            Expires = DateTime.UtcNow.Add(lifetime),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(auth.Value.SigningKey)),
                SecurityAlgorithms.HmacSha256)
        });

        return Results.Ok(new { accessToken = token, tokenType = "Bearer", expiresInSeconds = (int)lifetime.TotalSeconds });
    });
}

// Shows what the server currently grants the caller. Read from the database on every call.
// 401 = not signed in (or account disabled). 403 = signed in but no active membership.
app.MapGet("/api/v1/me", async (ClaimsPrincipal principal, AccessResolver resolver, CancellationToken ct) =>
{
    var access = await resolver.ResolveAsync(principal, ct);
    if (access is null) return Results.Unauthorized();
    if (access.Grants.Count == 0) return Results.StatusCode(StatusCodes.Status403Forbidden);

    return Results.Ok(new
    {
        userName = access.UserName,
        memberships = access.Grants.Select(g => new
        {
            organization = g.OrganizationCode,
            role = g.Role,
            allSites = g.AllSites,
            sites = g.SiteCodes
        })
    });
}).RequireAuthorization();

app.MapMasterData();
app.MapAdministration();
app.MapIntake();
app.Run();

public sealed class DatabaseSettings
{
    [Required(AllowEmptyStrings = false)]
    public string Default { get; set; } = "";
}

// Lets the test project start the application.
public partial class Program { }
