using System.Security.Cryptography;
using Dealoware.Api.Admin;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Dealoware.Api.Tests;

/// <summary>
/// Isolated (in-memory SQLite) test host that runs under an explicit environment name with an
/// explicit JWT signing key setting. Host settings override process environment variables, so
/// these tests do not depend on (or leak into) the runner's environment. No Postgres or DB_HOST needed.
/// </summary>
public sealed class EnvironmentWebApplicationFactory : IsolatedWebApplicationFactory
{
    /// <summary>Test-only 64-character alphanumeric signing key. Not a real secret.</summary>
    public static readonly string TestSigningKey64 =
        string.Concat(Enumerable.Repeat("TestOnlyNotSecret0123456789", 3))[..64];

    /// <summary>Runtime-generated HMAC key for Production test hosts. Not a real secret.</summary>
    public static readonly string TestIpHmacKey =
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    /// <summary>Test-only CIDR so non-Development hosts pass F3. Not a deploy value.</summary>
    public const string TestKnownNetworks = "10.0.0.0/16";

    private readonly string _environment;
    private readonly string? _signingKey;

    /// <param name="environment">Host environment name, e.g. Development, Staging, Production.</param>
    /// <param name="signingKey">Signing key setting; null means "no key configured".</param>
    public EnvironmentWebApplicationFactory(string environment, string? signingKey)
    {
        _environment = environment;
        _signingKey = signingKey;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseEnvironment(_environment);
        // Empty string = blank, which strict mode treats as "not set" and overrides any runner env value.
        builder.UseSetting(JwtSigningKeyValidator.EnvironmentVariableName, _signingKey ?? string.Empty);
        builder.UseSetting("Jwt:SigningKey", string.Empty);
        builder.UseSetting(IpHasher.KeyEnvironmentVariable, TestIpHmacKey);
        builder.UseSetting(
            TotpSecretProtector.KeyEnvironmentVariable,
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        builder.UseSetting(
            AdminRecoveryCodeHasher.KeyEnvironmentVariable,
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        // Non-Development refuses silent SQLite. Supply a Host= connection string so Production/Staging
        // hosts pass provider selection; ConfigureServices still swaps to in-memory SQLite for the test.
        if (!string.Equals(_environment, Environments.Development, StringComparison.OrdinalIgnoreCase))
        {
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=127.0.0.1;Port=5432;Database=dealoware_test;Username=test;Password=test");
            builder.UseSetting(ForwardedHeadersTrust.ConfigurationKey, TestKnownNetworks);
        }
    }

    /// <summary>
    /// T18: outside Development the engine makes no schema at start (the release's migrate step
    /// does, before the engine runs), and since T18 every request but <c>GET /health</c> writes its
    /// speed counter, so a host with no tables answers 503. The test store is given the schema a
    /// released engine's database has. On PostgreSQL the shared test database has it already.
    /// </summary>
    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        if (SqliteConnectionString is not null
            && !string.Equals(_environment, Environments.Development, StringComparison.OrdinalIgnoreCase))
        {
            using var scope = host.Services.CreateScope();
            scope.ServiceProvider.GetRequiredService<DealowareDbContext>().Database.EnsureCreated();
        }

        return host;
    }
}
