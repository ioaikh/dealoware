using Dealoware.Api;
using Dealoware.Api.Admin;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Events;
using Dealoware.Api.Observability;
using Dealoware.Api.Platform;
using Dealoware.Infrastructure;
using Dealoware.Infrastructure.FieldChecks;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Dealoware.Api.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.OpenApi.Models;

// One-shot photo-decode (T23, task document 3.5): opens one uploaded photo, from its input to its
// output, apart from the engine, which starts it for each photo. Reads no setting; first, so that
// nothing else is made ready for it.
if (Dealoware.Infrastructure.Photos.PhotoDecodeCommand.IsPhotoDecodeArgs(args))
{
    Environment.ExitCode = Dealoware.Infrastructure.Photos.PhotoDecodeCommand.Run();
    return;
}

// One-shot migrate: same image/binary, separate process. Does not start the web host.
// Operator injects migrations-capable DB_* into this task only — never into the long-lived API.
if (DatabaseMigrateCommand.IsMigrateArgs(args))
{
    Environment.ExitCode = await DatabaseMigrateCommand.RunAsync(args);
    return;
}

// One-shot dbroles (H3): as the master, creates the API and migrate logins and their rights;
// with --verify, checks the API login as itself. Does not start the web host. Refused in Development.
if (DatabaseRolesCommand.IsDbRolesArgs(args))
{
    Environment.ExitCode = await DatabaseRolesCommand.RunAsync(args);
    return;
}

// One-shot dbcheck: read-only counts and hashes up to a cutoff, for the restore test. Runs in
// a read-only transaction with the API's own login. Does not start the web host.
if (DatabaseCheckCommand.IsDbCheckArgs(args))
{
    Environment.ExitCode = await DatabaseCheckCommand.RunAsync(args);
    return;
}

// One-shot bootstrap-link: same image/binary, separate process. Does not start the web host.
// The only production trigger for the Core admin first-time setup link.
if (AdminBootstrapLinkCommand.IsBootstrapLinkArgs(args))
{
    Environment.ExitCode = await AdminBootstrapLinkCommand.RunAsync(args);
    return;
}

var builder = WebApplication.CreateBuilder(args);

// Logs as one JSON object per line, each with the request ID; traces off unless
// OTEL_TRACES_EXPORTER=otlp (T09 spec §4.1, §4.2). See ObservabilityExtensions.
builder.AddDealowareObservability();

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    // T18 (task document §2.7): every route's body at most 1,048,576 bytes (BodySizeMiddleware
    // answers 413 with its body; this is Kestrel's own bound behind it).
    options.Limits.MaxRequestBodySize = Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes;
});

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? Environment.GetEnvironmentVariable("DEALOWARE_CONNECTION_STRING")
    ?? "Data Source=dealoware.db";

// Fail closed outside Development: catch InvalidOperationException from provider selection (SQLite
// refused, TLS cert missing, weak SSL mode) and Environment.Exit(1) when running as the real
// Dealoware.Api process. An unhandled throw here aborts the runtime (exit 134/SIGABRT locally;
// some containers report 139/SIGSEGV) instead of a clean exit code 1. WebApplicationFactory hosts
// keep the throw so existing startup tests work.
try
{
    // T11g (spec §10.2): the search's places and work_mem, read and checked here, before the
    // infrastructure, which uses them; a value out of range refuses the start.
    var listingSearchOptions = Dealoware.Infrastructure.Persistence.ListingSearchOptionsValidator.Read(key => builder.Configuration[key]);
    builder.Services.AddSingleton(listingSearchOptions);

    builder.Services.AddInfrastructure(
        connectionString,
        Environment.GetEnvironmentVariable,
        strictNonDevelopment: !builder.Environment.IsDevelopment());
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    var entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
    if (string.Equals(entryName, "Dealoware.Api", StringComparison.Ordinal))
    {
        Environment.Exit(1);
    }

    throw;
}

// T11 (spec §9.4): the search-text refill pass, once at start and then every 5 minutes.
builder.Services.AddHostedService<Dealoware.Api.Search.SearchTextRefillService>();

// T62 (task document 2.9): the strategy fill, once at start and then every 5 minutes.
builder.Services.AddHostedService<Dealoware.Api.Strategies.StrategyFillService>();

// T13 (spec §9.2): the pause-limit task, once at start and then every 60 seconds.
builder.Services.AddHostedService<Dealoware.Api.Negotiations.NegotiationPauseLimitService>();

// T15 (E3.9): negotiations past their end time, once at start and then every 60 seconds.
builder.Services.AddHostedService<Dealoware.Api.Negotiations.NegotiationExpiryService>();

// T11 (spec §10.2): the search's first-call work, done once at start.
builder.Services.AddHostedService<Dealoware.Api.Search.ListingSearchWarmUpService>();

// T18 (task document §2.4): the clean-up of old speed counters and issued-token records, every
// 10 minutes on every copy.
builder.Services.AddHostedService<Dealoware.Api.Speed.SpeedCleanupService>();

// T18 (E6.6, task document §2.8): the copy's one store of checked credentials.
builder.Services.AddSingleton(provider => new Dealoware.Api.Auth.CallerCheck(provider.GetRequiredService<TimeProvider>()));
// T30 (E7.1): the event log asks which full bot is asking; the checked caller answers.
builder.Services.AddScoped<Dealoware.Domain.Events.IAskingFullBot, Dealoware.Api.Auth.AskingFullBotOfRequest>();

// T11 (spec §3.1, §10.2): the one search function, with its time limit (tests replace it).
builder.Services.AddSingleton(Dealoware.Application.Search.ListingSearchTimeLimit.Default);
builder.Services.AddScoped<Dealoware.Application.Search.ListingSearch>();

// T61 (E1.8, task document 2.2 to 2.5): the field check of a listing's texts and a start's intent,
// and its settings, which the offers and the strategies read too.
builder.Services.AddSingleton<Dealoware.Application.FieldChecks.FieldCheckWarnings>();
builder.Services.AddSingleton<Dealoware.Application.FieldChecks.FieldCheckSettings>();
builder.Services.AddScoped<Dealoware.Application.FieldChecks.FieldCheckRunner>();
// T61 (task document 2.4, "Two locks"): an outside service has a client here only when this copy was
// given its key. The second lock, its switch, is an engine setting and starts off.
var fieldCheckAccess = FieldCheckAccess.Read(key => builder.Configuration[key]);
builder.Services.AddOutsideFieldChecks(fieldCheckAccess);
// T23 (E1.6, task document 3.7): the prohibited list's check of a listing's texts, before the field check.
builder.Services.AddScoped<Dealoware.Application.Prohibited.ProhibitedListCheck>();
// T47 (E9.6, task document 2.6), T23 (task document 3.7): both checks for a public knowledge text,
// behind T47's seam. They are asked in this order: the list first, which calls no outside service.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<Dealoware.Domain.Knowledge.IPublicKnowledgeCheck, Dealoware.Api.Knowledge.PublicKnowledgeProhibitedCheck>();
builder.Services.AddScoped<Dealoware.Domain.Knowledge.IPublicKnowledgeCheck, Dealoware.Api.Knowledge.PublicKnowledgeFieldCheck>();

// T22 (task document 2.2, step 4): the assistant doorway's executor, in place of the Stage C stub.
builder.Services.AddScoped<Dealoware.Domain.AgentGateway.IToolExecutor, Dealoware.Api.Doorway.DoorwayToolExecutor>();

// T22b (task document 2.2): the six deal moves, which the public routes call and, from T22e1, the
// assistant doorway too.
builder.Services.AddScoped<Dealoware.Api.Moves.DealMoves>();
// T67 (E5.11): the start of a negotiation, which the public route and the doorway call.
builder.Services.AddScoped<Dealoware.Api.Moves.NegotiationStarts>();
builder.Services.AddScoped<Dealoware.Api.Doorway.DoorwayStarts>();
// T24 (A3, task document 3.8): a listing's removal, by its owner or by the operator's reports queue.
builder.Services.AddScoped<Dealoware.Api.Moves.ListingRemoval>();
builder.Services.AddScoped<AdminListingRemoval>();
// T22e1 (task document 2.2, 2.4): the doorway's moves through DealMoves, and the guard.
builder.Services.AddScoped<Dealoware.Api.Doorway.DoorwayGuard>();
builder.Services.AddScoped<Dealoware.Api.Doorway.DoorwayMoveRunner>();
builder.Services.AddScoped<Dealoware.Api.Doorway.DoorwayLimits>();
builder.Services.AddScoped<Dealoware.Api.Doorway.DoorwayAccepts>();
// T47 (task document 2.5): what an assistant suggests for its owner's knowledge files.
builder.Services.AddScoped<Dealoware.Api.Doorway.DoorwayKnowledgeSuggestions>();

// Fail closed outside Development: catch InvalidOperationException from key validation and
// Environment.Exit(1) when running as the real Dealoware.Api process. An unhandled throw here
// aborts the runtime (exit 134/SIGABRT locally; some containers report 139/SIGSEGV) instead of a
// clean exit code 1. WebApplicationFactory hosts keep the throw so existing startup tests work.
string signingKey;
try
{
    // Every environment except Development fails fast on a missing, placeholder, or too-short key;
    // only Development keeps the placeholder fallback. The environment variable is read through
    // configuration (environment variables are a default configuration source).
    signingKey = JwtSigningKeyValidator.Validate(
        builder.Configuration[JwtSigningKeyValidator.EnvironmentVariableName]
            ?? builder.Configuration["Jwt:SigningKey"],
        requireStrictKey: !builder.Environment.IsDevelopment());
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    var entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
    if (string.Equals(entryName, "Dealoware.Api", StringComparison.Ordinal))
    {
        Environment.Exit(1);
    }

    throw;
}

// T17 (task document 2.9): the event signing key, read and checked once, after the token key and
// in the same way. Outside Development a missing or wrong key, or the contract's published
// test-only key (T25e), exits with 1 when running as the real Dealoware.Api process; Development
// makes its own key when none is set. The one-shot commands above return before this and need
// no key.
Dealoware.Infrastructure.Events.EventSigningKeys eventSigningKeys;
EventDeliverySettings eventDeliverySettings;
try
{
    eventSigningKeys = Dealoware.Infrastructure.Events.EventSigningKeyValidator.Load(
        key => builder.Configuration[key],
        builder.Environment.IsDevelopment());
    // T17 (task document 2.4): the Platform's address, its form only, no lookup at start.
    eventDeliverySettings = EventDeliverySettings.From(
        key => builder.Configuration[key],
        Dealoware.Domain.Events.AddressRule.RefusedHostsFrom(
            builder.Configuration[Dealoware.Domain.Events.AddressRule.RefusedHostsSetting]));
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    var entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
    if (string.Equals(entryName, "Dealoware.Api", StringComparison.Ordinal))
    {
        Environment.Exit(1);
    }

    throw;
}

builder.Services.AddSingleton(eventSigningKeys);
builder.Services.AddSingleton(eventDeliverySettings);
builder.Services.AddSingleton<Dealoware.Infrastructure.Events.EventSigner>();

// T20 (task document 2.3, 2.4, 3.1): the Platform's identity and open sign-up, read and checked
// once. A malformed DEALOWARE_PLATFORM_KEYS or DEALOWARE_OPEN_SIGNUP, or a Platform identity with
// open sign-up on, exits with 1 when running as the real Dealoware.Api process, with one line
// saying why; so does, outside Development, the contract's published test-only secret (T25e).
// The start-up line names the key IDs, never a secret.
Dealoware.Api.Platform.PlatformSettings platformSettings;
try
{
    platformSettings = Dealoware.Api.Platform.PlatformSettings.Read(
        key => builder.Configuration[key], signingKey, builder.Environment.IsDevelopment());
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    var entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
    if (string.Equals(entryName, "Dealoware.Api", StringComparison.Ordinal))
    {
        Environment.Exit(1);
    }

    throw;
}

builder.Services.AddSingleton(platformSettings);
builder.Services.AddSingleton<Dealoware.Api.Platform.PlatformSignatureWarnings>();
// T28 (P1.2): the nonces of the Platform's accepted calls, this copy's own.
builder.Services.AddSingleton<Dealoware.Api.Platform.PlatformNonces>();
builder.Services.AddPlatformEndpoints();
builder.Services.AddEventServices(builder.Configuration);

// T47 (E9.7, task document 2.8): the secure store of platform knowledge, none by default. An
// unknown adapter, or a missing or wrong setting of the https one, exits with 1 when running as
// the real Dealoware.Api process, with one line naming the setting, never its value. The store
// itself is not called at start.
Dealoware.Infrastructure.Knowledge.PlatformKnowledgeOptions platformKnowledge;
try
{
    platformKnowledge = Dealoware.Infrastructure.Knowledge.PlatformKnowledgeOptions.Read(
        key => builder.Configuration[key], builder.Environment.IsDevelopment());
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    var entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
    if (string.Equals(entryName, "Dealoware.Api", StringComparison.Ordinal))
    {
        Environment.Exit(1);
    }

    throw;
}

builder.Services.AddPlatformKnowledge(platformKnowledge);

// T23 (E1.5, task document 3.12): the photo store. With no store photos are off. A store with a wrong
// or missing setting, or outside Development the one in memory, exits with 1 when running as the real
// Dealoware.Api process, with one line saying why.
Dealoware.Infrastructure.Photos.PhotoOptions photoOptions;
try
{
    photoOptions = Dealoware.Infrastructure.Photos.PhotoOptions.Read(
        key => builder.Configuration[key], builder.Environment.IsDevelopment());
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    var entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
    if (string.Equals(entryName, "Dealoware.Api", StringComparison.Ordinal))
    {
        Environment.Exit(1);
    }

    throw;
}

builder.Services.AddPhotos(photoOptions, typeof(Program).Assembly.Location);
// T23 (E1.5, task document 3.4, 3.5): the photos in the answers, "uploaded" with its one turn for each
// copy and its times (tests replace them), and the clean-up of the files, where there is a store.
builder.Services.AddScoped<Dealoware.Api.Photos.ListingPhotoAnswers>();
// T28 (E3.10): a party's negotiations, each with its listing and where its offers stand.
builder.Services.AddScoped<Dealoware.Api.Negotiations.PartyNegotiationAnswers>();
builder.Services.AddScoped<Dealoware.Api.Negotiations.PartyNegotiationPages>();
builder.Services.AddSingleton<Dealoware.Api.Photos.PhotoTurns>();
builder.Services.AddSingleton(Dealoware.Api.Photos.PhotoUploadTimes.Default);
builder.Services.AddSingleton<Dealoware.Api.Photos.PhotoUploads>();
if (photoOptions.On)
    builder.Services.AddHostedService<Dealoware.Api.Photos.PhotoCleanupService>();

// T47 (E9.2, E9.5, task document 2.3): the one place that says who reads and writes which file.
builder.Services.AddScoped<Dealoware.Api.Knowledge.KnowledgeAccess>();
// T47 (E7.1, task document 2.10): tells the owner, once a UTC day, that a suggestion waits.
builder.Services.AddScoped<Dealoware.Api.Knowledge.KnowledgeWaitingTeller>();

var jwtSettings = new JwtSettings
{
    SigningKey = signingKey,
    TokenLifetimeMinutes = int.TryParse(
        Environment.GetEnvironmentVariable("DEALOWARE_JWT_LIFETIME_MINUTES") 
        ?? builder.Configuration["Jwt:LifetimeMinutes"], 
        out var lifetime) ? lifetime : 60
};

builder.Services.AddAuthServices(jwtSettings);

builder.Services.Configure<CoreOwnerOptions>(
    builder.Configuration.GetSection(CoreOwnerOptions.SectionName));
builder.Services.Configure<AdminHostOptions>(
    builder.Configuration.GetSection(AdminHostOptions.SectionName));
builder.Services.AddAdminAuth(builder.Configuration, builder.Environment);

try
{
    var adminHostOptions = new AdminHostOptions { AllowedHosts = [] };
    builder.Configuration.GetSection(AdminHostOptions.SectionName).Bind(adminHostOptions);
    AdminHostOptionsValidator.Validate(
        adminHostOptions,
        builder.Environment.EnvironmentName);

    // Only Development may verify Turnstile against anything but Cloudflare.
    var turnstileOptions = new TurnstileOptions();
    builder.Configuration.GetSection(TurnstileOptions.SectionName).Bind(turnstileOptions);
    TurnstileOptionsValidator.Validate(
        turnstileOptions,
        builder.Environment.EnvironmentName);
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    var entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
    if (string.Equals(entryName, "Dealoware.Api", StringComparison.Ordinal))
    {
        Environment.Exit(1);
    }

    throw;
}

builder.Services.AddAdminPasswordReset();
builder.Services.AddAdminBootstrap();
builder.Services.AddAdminSecuritySettings();

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AdminSessionMiddleware.PolicyName, policy =>
        policy.RequireAuthenticatedUser()
            .RequireRole(AdminSessionMiddleware.CoreOwnerRole));
});
builder.Services.AddAdminAuthorizationResultHandler();

try
{
    var hmacKey = IpHasher.LoadKey(
        name => builder.Configuration[name] ?? Environment.GetEnvironmentVariable(name),
        isDevelopment: builder.Environment.IsDevelopment());
    builder.Services.AddSingleton<IIpHasher>(new IpHasher(hmacKey));
    builder.Services.AddSingleton<IAuditActorHasher>(new AuditActorHasher(hmacKey));
    builder.Services.AddAdminTotp(builder.Configuration, builder.Environment.IsDevelopment());
}
catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
{
    Console.Error.WriteLine(ex.Message);
    var entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
    if (string.Equals(entryName, "Dealoware.Api", StringComparison.Ordinal))
    {
        Environment.Exit(1);
    }

    throw;
}

builder.Services.AddAdminMail(builder.Configuration);


var rateLimitOptions = builder.Configuration
    .GetSection(AuthRateLimitOptions.SectionName)
    .Get<AuthRateLimitOptions>() ?? new AuthRateLimitOptions();


// F3: Admin:ForwardedHeaders:KnownNetworks is one comma-separated CIDR string
// (env Admin__ForwardedHeaders__KnownNetworks). ForwardLimit=1; no CIDRs
// hard-coded. Outside Development an empty or invalid value refuses startup.
IReadOnlyList<System.Net.IPNetwork> forwardedNetworks;
try
{
    forwardedNetworks = ForwardedHeadersTrust.Resolve(
        builder.Configuration[ForwardedHeadersTrust.ConfigurationKey],
        requireConfigured: !builder.Environment.IsDevelopment());
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    var entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
    if (string.Equals(entryName, "Dealoware.Api", StringComparison.Ordinal))
    {
        Environment.Exit(1);
    }

    throw;
}

builder.Services.Configure<ForwardedHeadersOptions>(options =>
    ForwardedHeadersTrust.Apply(options, forwardedNetworks));

// T18 (task document §2.1): the two auth limits are database counters now, read from the same
// configuration keys (RateLimiting:AuthRegister:*, RateLimiting:AuthToken:*) by the counting step.
builder.Services.Configure<AuthRateLimitOptions>(builder.Configuration.GetSection(AuthRateLimitOptions.SectionName));

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Dealoware API",
        Version = "v1",
        Description = "Universal Negotiation Platform API - PoC"
    });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "JWT Bearer token authentication. Use 'Bearer {token}' obtained from POST /auth/token.",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT"
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

// T17: the signing key in use, by its ID; a Development key made at start is said to be one.
if (eventSigningKeys.Generated)
    app.Logger.LogWarning("Events: no signing key is set; Development made key {KeyId} for this run", eventSigningKeys.CurrentKeyId);
else
    app.Logger.LogInformation("Events: signing with key {KeyId}", eventSigningKeys.CurrentKeyId);
if (eventDeliverySettings.PlatformHost is { } platformHost)
    app.Logger.LogInformation("Events: the Platform is at host {Host}", platformHost);
else
    app.Logger.LogInformation("Events: no Platform address is set; no Platform deliveries are written");

// T20 (task document 2.4): the Platform identity, open sign-up and the rule, in one line.
app.Logger.LogInformation("{PlatformLine}", platformSettings.StartupLine());
if (platformSettings.NoWayToMakeParticipants)
    app.Logger.LogWarning("[Platform] Open sign-up is off and no Platform identity is set: no participant can be made.");

// T47 (task document 2.8): which adapter reads platform knowledge, never the store's address or key.
app.Logger.LogInformation("[PlatformKnowledge] Adapter: {Adapter}", platformKnowledge.Adapter);

// T23 (task document 3.13): whether photos are on, and with which kind of store; never the store's name.
app.Logger.LogInformation("{PhotosLine}", photoOptions.StartLine());
if (photoOptions.Problem is { } photosProblem)
    app.Logger.LogWarning("[Photos] {Problem}", photosProblem);

// The speed limits, said once at start-up (a JSON log line like every other), T18 (task document
// §2.1): every limit, the engine settings' five as their defaults on this copy (a settings row
// replaces its default within a minute), the two auth limits from configuration, and the body bound.
var speedDefaults = app.Services.GetRequiredService<Dealoware.Infrastructure.Speed.SpeedSettings>().Defaults;
app.Logger.LogInformation(
    "[SpeedLimits] PerKey: {KeyLimit}/60s, PerParticipantChanges: {ChangesLimit}/60s, PerParticipantSearches: {SearchesLimit}/60s, " +
    "PerAddress: {AddressLimit}/60s, NegotiationStarts: {StartsLimit}/24h (defaults; engine settings rows replace them), " +
    "AuthRegister: {RegisterLimit}/{RegisterWindow}s, AuthToken: {TokenLimit}/{TokenWindow}s per address, Body: {BodyBytes} bytes",
    speedDefaults.KeyPerMinute, speedDefaults.ChangesPerMinute, speedDefaults.SearchesPerMinute,
    speedDefaults.AddressPerMinute, speedDefaults.StartsPerDay,
    rateLimitOptions.AuthRegister.PermitLimit, rateLimitOptions.AuthRegister.WindowSeconds,
    rateLimitOptions.AuthToken.PermitLimit, rateLimitOptions.AuthToken.WindowSeconds,
    Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes);

// T61: which outside field checks this copy could ask, said once at start-up. Never a key.
app.Logger.LogInformation("[FieldCheck] Outside services: {Services}", fieldCheckAccess.ToString());
foreach (var problem in fieldCheckAccess.Problems)
    app.Logger.LogWarning("[FieldCheck] {Problem}", problem);

// The search's settings, said once at start-up (spec §10.2): the release checks them here.
var searchOptions = app.Services.GetRequiredService<Dealoware.Infrastructure.Persistence.ListingSearchOptions>();
app.Logger.LogInformation(
    "[Search] Places: {Places}, WorkMemMegabytes: {WorkMemMegabytes}, at most {MostMegabytes} MB per engine task",
    searchOptions.Places, searchOptions.WorkMemMegabytes, searchOptions.MostMegabytesPerEngineTask);

// Said once at start-up: without the public site key the admin forms cannot be submitted.
if (TurnstileOptionsValidator.SiteKeyWarning(
        app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<TurnstileOptions>>().Value,
        app.Environment.EnvironmentName) is { } siteKeyWarning)
{
    app.Logger.LogWarning("{Warning}", siteKeyWarning);
}

// Said once at start-up: without the private verification key every security check is refused.
// Read the way the verifier reads it; only its emptiness is tested.
if (TurnstileOptionsValidator.VerifierKeyWarning(
        app.Configuration[TurnstileOptions.SecretEnvironmentVariable]
            ?? Environment.GetEnvironmentVariable(TurnstileOptions.SecretEnvironmentVariable),
        app.Environment.EnvironmentName) is { } verifierKeyWarning)
{
    app.Logger.LogWarning("{Warning}", verifierKeyWarning);
}

// Said once at start-up: the owner address comes only from the environment (the stack binds it
// from a secret). Without it nobody can sign in and bootstrap-link issues nothing. Never names it.
if (CoreOwnerOptions.MissingEmailWarning(
        app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<CoreOwnerOptions>>().Value.Email,
        app.Environment.EnvironmentName) is { } ownerWarning)
{
    app.Logger.LogWarning("{Warning}", ownerWarning);
}

// The request ID first: every answer carries it, even one refused by a later gate.
app.UseMiddleware<RequestIdMiddleware>();

// Before everything else that reads the client: RemoteIpAddress is the client IP before the
// speed limits (T18) and endpoints run.
app.UseForwardedHeaders();

// Admin-host-only headers wrap the host gate so 404s, errors, pages, APIs, and
// signed-out /admin/sign-in and /admin/auth/ responses all receive them.
app.UseMiddleware<AdminSecurityHeadersMiddleware>();

// Two-way admin host gate: admin paths only on the allowlist host; that host
// serves only /admin/* and /health.
app.UseMiddleware<AdminHostMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "Dealoware API v1");
        c.RoutePrefix = "swagger";
    });
}

// Static files are served before the session gate, so under /admin only the
// signed-out assets (/admin/auth/) may be served here. Any other /admin path
// goes on to the gate, whatever wwwroot holds.
app.UseWhen(
    context => !context.Request.Path.StartsWithSegments(AdminHostMiddleware.AdminPathPrefix)
               || context.Request.Path.StartsWithSegments(AdminSignedOutExemptions.AuthStaticPrefix),
    branch =>
    {
        branch.UseDefaultFiles();
        branch.UseStaticFiles();
    });

// T18 (task document §2.7): every route's body bound, then the one counting step (E6.5): after the
// forwarded headers, the admin host gate, the static files and routing, before the endpoint.
app.UseMiddleware<Dealoware.Api.Speed.BodySizeMiddleware>();
app.UseMiddleware<Dealoware.Api.Speed.SpeedLimitMiddleware>();

// T24 (E6.7, task document 3.2): the body of a 401 whose only cause is the caller's suspension.
app.UseMiddleware<Dealoware.Api.Auth.SuspendedAnswerMiddleware>();

// T20 (E6.3, task document 2.5): the scope rule, deny by default, on the caller the counting step
// checked (no second check).
app.UseMiddleware<Dealoware.Api.Auth.CallerScopeGate>();

// An engine request whose row another write changed first: 409, not 500.
app.UseMiddleware<EngineWriteConflictMiddleware>();

app.UseMiddleware<AdminSessionMiddleware>();

// The signed-in pages' own files: after the gate, so only a valid session
// gets one, and from a folder outside wwwroot, so nothing before the gate can
// serve them.
app.UseStaticFiles(new StaticFileOptions
{
    RequestPath = AdminSignedInPage.AssetPrefix,
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(
        Path.Combine(app.Environment.ContentRootPath, AdminSignedInPage.AssetFolder))
});
app.UseAuthorization();
app.UseAntiforgery();

// UXR-A40: whether this session's recovery-code banner is still to be shown on its pages.
app.UseAdminRecoveryNotice();

// S-D3 for a signed-in GET of a page path that no route answers.
app.UseAdminPageNotFound();

// Development only: EnsureCreated for local SQLite. Non-Development schema changes
// use the migrate one-shot (see DatabaseMigrateCommand) — not baked into API startup.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
    await DatabaseSchemaBootstrap.ApplyStartupSchemaAsync(db, app.Environment.EnvironmentName);

    // Long-lived API only (this path is after the migrate early-return). PostgreSQL
    // outside Development: fail closed if the current login is privileged.
    try
    {
        var allowPrivilegedRuntimeLogin = app.Configuration.GetValue(
            RuntimeLoginPrivilegeGuard.AllowPrivilegedRuntimeLoginKey,
            false);
        await RuntimeLoginPrivilegeGuard.EnforceAsync(
            db,
            app.Environment.EnvironmentName,
            allowPrivilegedRuntimeLogin);
    }
    catch (InvalidOperationException ex)
    {
        Console.Error.WriteLine(ex.Message);
        var entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
        if (string.Equals(entryName, "Dealoware.Api", StringComparison.Ordinal))
        {
            Environment.Exit(1);
        }

        throw;
    }
}

// /health (the process is up) and /health/ready (and the database answers), both signed
// out, both with the release's short commit hash. See HealthEndpoints.
app.MapHealthEndpoints();
app.MapEventKeysEndpoints();
app.MapCallbackEndpoints();

app.MapAuthEndpoints();
app.MapArtifactEndpoints();
app.MapSearchEndpoints();
app.MapNegotiationEndpoints();
// T23 (E1.5): the photos of a listing
app.MapListingPhotoEndpoints();
app.MapOfferEndpoints();
app.MapWaitingAcceptEndpoints();
app.MapProfileEndpoints();
app.MapStrategyEndpoints();
// T21b: the copies of strategies on listings and negotiations
app.MapStrategyCopyEndpoints();
// T62c: saving a strategy copy as a new template (an original)
app.MapStrategyTemplateEndpoints();
// T62e: a person's own default strategy parameters
app.MapStrategyDefaultsEndpoints();
// T63b: a person's usual negotiation goal
app.MapNegotiationGoalEndpoints();
// T24 (E8.1, E6.8): reports, and the caller's blocks.
app.MapReportEndpoints();
app.MapBlockEndpoints();
// T63d: which default a person's side would get, and a person's reads of the platform defaults
app.MapDefaultStrategyReadEndpoints();
// T49: a person's own standing, and a side's feedback after a deal
app.MapStandingEndpoints();
app.MapDealFeedbackEndpoints();
// T47: the owner's calls on their knowledge files, and the public files others may read
app.MapKnowledgeEndpoints();
// T47: the owner's decisions on what their assistant suggested for those files
app.MapKnowledgeSuggestionEndpoints();
app.MapAssistantEndpoints();
app.MapBudgetEndpoints();
app.MapInboundConnectorEndpoints();
// T20 (task document 2.3, 3.2): the Platform's routes exist only with a Platform identity;
// without one every /platform path answers 404 as an unknown route.
if (platformSettings.IdentitySet)
{
    app.MapPlatformEndpoints();
}
app.MapAdminMeEndpoints();
app.MapAdminSessionEndpoints();
app.MapAdminReadEndpoints();
app.MapAdminEventEndpoints();
app.MapAdminPlatformUseEndpoints();
app.MapAdminEditEndpoints();
app.MapAdminListingHoldEndpoints();
app.MapAdminListingRemoval();
app.MapAdminListingPhotos();
app.MapAdminDeleteEndpoints();
app.MapAdminReportEndpoints();
app.MapAdminAuthEndpoints();
app.MapAdminTestExceptionEndpoint();
app.MapAdminAuditEndpoints();
app.MapAdminCsrfProbeEndpoint();
app.MapAdminPasswordReset();
app.MapAdminBootstrap();
app.MapAdminSecuritySettings();
app.MapAdminEngineSettings();
app.MapAdminPlatformDefaults();
app.MapAdminFieldChecks();
app.MapAdminProhibitedList();
app.MapAdminRecoveryNotice();
app.MapAdminConsolePages();
app.MapAdminAuditPages();

app.Run();

public partial class Program { }
