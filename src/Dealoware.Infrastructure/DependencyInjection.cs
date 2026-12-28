using Dealoware.Domain.Admin;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Assistant;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Photos;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Knowledge;
using Dealoware.Infrastructure.Mail;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Photos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dealoware.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Adds infrastructure services including EF Core.
    /// Uses PostgreSQL when DB_HOST is set or the connection string is a PostgreSQL one ("Host=..."),
    /// otherwise SQLite. See <see cref="DatabaseProviderSelector"/>.
    /// When <paramref name="strictNonDevelopment"/> is true (non-Development):
    /// - SQLite selection is refused (throws)
    /// - Postgres enforces SSL Mode=VerifyFull with the RDS root CA
    /// Connection settings should be provided via configuration (env var or appsettings).
    /// Never commit real secrets to source.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString)
        => services.AddInfrastructure(connectionString, Environment.GetEnvironmentVariable, strictNonDevelopment: true);

    /// <summary>
    /// Same as <see cref="AddInfrastructure(IServiceCollection, string)"/> with an explicit
    /// environment lookup (used by tests so they do not mutate process environment).
    /// </summary>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        string connectionString,
        Func<string, string?> getEnv)
        => services.AddInfrastructure(connectionString, getEnv, strictNonDevelopment: true);

    /// <summary>
    /// Adds infrastructure services with explicit strict mode control.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">Connection string from configuration.</param>
    /// <param name="getEnv">Environment variable lookup function.</param>
    /// <param name="strictNonDevelopment">
    /// When true (non-Development):
    /// - Enforces SSL Mode=VerifyFull with the RDS root CA for Postgres
    /// - Throws if SQLite would be selected (requires DB_HOST or Host= connection string)
    /// When false (Development), allows weaker SSL modes and SQLite.
    /// Pass <c>!builder.Environment.IsDevelopment()</c> from Program.cs.
    /// </param>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        string connectionString,
        Func<string, string?> getEnv,
        bool strictNonDevelopment)
    {
        var selection = DatabaseProviderSelector.Select(connectionString, getEnv, strictNonDevelopment);

        services.AddDbContext<DealowareDbContext>(options =>
        {
            if (selection.Provider == DatabaseProvider.Postgres)
            {
                options.UseNpgsql(selection.ConnectionString);
            }
            else
            {
                options.UseSqlite(selection.ConnectionString);
            }
        });

        services.AddScoped<IArtifactRepository, ArtifactRepository>();
        // T11 (spec §9.5): the search's statements, which the listing repository runs.
        services.AddScoped<ListingSearchStore>();
        // T11g (spec §10.2): the search's settings (the engine registers the ones it read and
        // checked at start-up before this; otherwise the defaults), and one gate of searches at
        // once for the engine, of the settings' places.
        services.TryAddSingleton(new ListingSearchOptions());
        services.AddSingleton(provider => new ListingSearchGate(provider.GetRequiredService<ListingSearchOptions>().Places));
        services.AddScoped<IParticipantRepository, ParticipantRepository>();
        // T24 (E6.8, E8.1): blocks, and the reporter's side of the reports.
        services.AddScoped<IParticipantBlockRepository, ParticipantBlockRepository>();
        services.AddScoped<Dealoware.Domain.Reports.IReportRepository, ReportRepository>();
        services.AddScoped<IApiKeyRepository, ApiKeyRepository>();
        services.AddScoped<IRevokedTokenRepository, RevokedTokenRepository>();
        // T18 (task document §2.8): each token recorded at issue, so a revoke by its ID is the owner's.
        services.AddScoped<IIssuedTokenRepository, IssuedTokenRepository>();

        // T18 (task document §2.4): the speed counters on their own data source, the copy's memory
        // of them, the limits read once a minute.
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<Speed.SpeedCounter>();
        services.AddSingleton<Speed.ISpeedCounter>(provider => provider.GetRequiredService<Speed.SpeedCounter>());
        services.AddSingleton(provider => new Speed.SpeedMemory(provider.GetRequiredService<TimeProvider>()));
        // Review fix (nit 4): the configured defaults are read only outside strict mode, so in
        // production a limit changes only through the audited settings page.
        services.AddSingleton(provider => new Speed.SpeedSettings(
            provider.GetRequiredService<Speed.ISpeedCounter>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Speed.SpeedSettings>>(),
            configuredDefaults: !strictNonDevelopment));
        // T22 (task document 2.9): the assistant's settings, the three limits read with the speed
        // limits, "every accept waits" read per accept and T47's "private additions wait" per addition.
        services.AddSingleton<Speed.AssistantSettings>();
        services.AddScoped<INegotiationRepository, NegotiationRepository>();
        services.AddScoped<IOfferRepository, OfferRepository>();
        services.AddScoped<Dealoware.Domain.Events.IEngineEventLog, EngineEventLog>();
        services.AddScoped<IAcceptGrantRepository, AcceptGrantRepository>();
        services.AddScoped<IListingReservationRepository, ListingReservationRepository>();
        services.AddScoped<IRequestReceiptRepository, RequestReceiptRepository>();

        // T13 (spec §10) and T21d (task document 2.6): the strategy's after-deal rule, in place of
        // T13's NoStricterRule, which stays in the code but is no longer registered. It reads the
        // copy that applies to the listing owner's side through the resolver, on the accept's own
        // context and transaction.
        services.TryAddScoped<IAfterDealRule, Dealoware.Infrastructure.AfterDealRules.StrategyAfterDealRule>();
        services.AddScoped<IStrategyRepository, StrategyRepository>();
        // T21b: the copies attached to listings and negotiations, and the holds of their paths
        services.AddScoped<IStrategyCopyRepository, StrategyCopyRepository>();
        services.AddScoped<IStrategyDefaultsRepository, StrategyDefaultsRepository>();
        // T63b: a person's own default choices (the marked original, the usual goal)
        services.AddScoped<IDefaultChoicesRepository, DefaultChoicesRepository>();
        // T63d: the platform defaults in use, as a person and the default finder read them
        services.AddScoped<IPlatformDefaultStrategyRepository, PlatformDefaultStrategyRepository>();
        // T63f: the default copies of the start, the detach and the fill (task document 2.2, 2.3)
        services.AddScoped<DefaultStrategyCopies>();
        // T21c: the copy that applies to one side of one negotiation (task document 2.5)
        services.AddScoped<IStrategyResolver, StrategyResolver>();
        // T49: the ratings the Platform sets, and the feedback after a deal
        services.AddScoped<Dealoware.Domain.Ratings.IRatingRepository, RatingRepository>();
        services.AddScoped<Dealoware.Domain.Ratings.IDealFeedbackRepository, DealFeedbackRepository>();
        services.AddScoped<IEngineSettingRepository, EngineSettingRepository>();
        // T61 (E1.6, E1.8): the field checks' chains and term lists, and the holds of listings.
        // The runner and its settings are registered by the API project.
        services.AddScoped<IFieldCheckRepository, FieldCheckRepository>();
        services.AddScoped<IListingHoldRepository, ListingHoldRepository>();

        // T47 (task document 2.6): the listing checks of a public knowledge text. The default one
        // passes; the field check is registered beside it by the API project, the prohibited list later.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPublicKnowledgeCheck, PassingPublicKnowledgeCheck>());
        services.TryAddScoped<PublicKnowledgeChecks>();
        services.AddScoped<KnowledgeRepository>();

        // T10: one transaction for an engine write that claims its listing first.
        services.AddScoped<IEngineUnitOfWork, EngineUnitOfWork>();

        services.AddSingleton<IFieldPolicy, FieldPolicy>();
        
        services.AddSingleton<IToolAllowlist, ToolAllowlist>();
        services.AddScoped<IAgentContextScrubber, AgentContextScrubber>();
        // T22: the doorway's executor (DoorwayToolExecutor) is registered by the API project,
        // which holds the read code it shares with the public routes.
        services.AddScoped<IAgentGateway, Dealoware.Domain.AgentGateway.AgentGateway>();
        
        // Stage C #66: Thin OwnAgent-only Strategy-driven AI Assistant
        // Mandatory bind to #67 gateway; OwnAgent 1:1 only; no LoginEmail
        services.AddScoped<IAssistantService, AssistantService>();
        
        services.AddScoped<IAdminSessionRepository, AdminSessionRepository>();
        services.AddScoped<IAdminAuditRepository, AdminAuditRepository>();
        services.AddScoped<IAdminCoreOwnerAccountRepository, AdminCoreOwnerAccountRepository>();
        services.AddScoped<IAdminAuditUnitOfWork, AdminAuditUnitOfWork>();
        services.AddScoped<IAdminAuditRecorder, AdminAuditRecorder>();
        // T24 (E6.7, A4): the one way to suspend and to reinstate a participant.
        services.AddScoped<ParticipantSuspension>();
        services.AddScoped<ReportSettlement>();

        return services;
    }

    /// <summary>
    /// T47 (E9.7, task document 2.8): the reader of the secure store of platform knowledge that the
    /// checked settings name. Made at its first use: the start never calls the store.
    /// </summary>
    public static IServiceCollection AddPlatformKnowledge(this IServiceCollection services, PlatformKnowledgeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Adapter == PlatformKnowledgeOptions.Https
            ? services.AddSingleton<IPlatformKnowledgeReader>(_ => new HttpsPlatformKnowledgeReader(options))
            : services.AddSingleton<IPlatformKnowledgeReader, NoPlatformKnowledge>();
    }

    /// <summary>
    /// T23 (E1.5, E1.6, task document 3.5, 3.6): the photo store and the image check that the checked
    /// settings name, and the process that opens an uploaded file. Without photos all three are ones
    /// that fail every call, and the program is not asked for. Nothing is called at start.
    /// </summary>
    /// <param name="engineProgram">The path of Dealoware.Api.dll, which is started again to open one file.</param>
    public static IServiceCollection AddPhotos(this IServiceCollection services, PhotoOptions options, string engineProgram)
    {
        ArgumentNullException.ThrowIfNull(options);
        services.AddSingleton(options);
        if (!options.On)
        {
            var off = new NoPhotoServices();
            return services.AddSingleton<IPhotoStore>(off).AddSingleton<IImageCheck>(off).AddSingleton<IPhotoReencoder>(off);
        }

        services.AddSingleton(PhotoProcessCommand.Of(engineProgram));
        services.AddSingleton<IPhotoReencoder>(provider => new PhotoProcess(
            provider.GetRequiredService<PhotoProcessCommand>(),
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PhotoProcess>>()));

        // One set of the service's own role credentials for both, on a client that writes no log.
        var client = new Lazy<HttpClient>(AwsCall.NewClient);
        var credentials = new Lazy<IAwsCredentialSource>(() => new ContainerAwsCredentialSource(options.Credentials!, client.Value));

        if (options.Bucket == PhotoOptions.Memory)
            services.AddSingleton<IPhotoStore>(provider => new MemoryPhotoStore(provider.GetRequiredService<TimeProvider>()));
        else
            services.AddSingleton<IPhotoStore>(_ => new S3PhotoStore(options.Bucket!, options.Region!, client.Value, credentials.Value));

        if (options.ImageCheck == PhotoOptions.SetAnswers)
            services.AddSingleton<IImageCheck>(new SetAnswersImageCheck());
        else
            services.AddSingleton<IImageCheck>(_ => new RekognitionImageCheck(options.Region!, client.Value, credentials.Value));
        return services;
    }

    /// <summary>
    /// Adds authentication services including JWT handling.
    /// JWT signing key should be provided via environment variable DEALOWARE_JWT_SIGNING_KEY.
    /// Never commit real secrets to source.
    /// </summary>
    public static IServiceCollection AddAuthServices(this IServiceCollection services, JwtSettings jwtSettings)
    {
        services.AddSingleton(jwtSettings);
        services.AddScoped<JwtService>();
        
        return services;
    }
}
