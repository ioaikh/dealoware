using Dealoware.Application.FieldChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dealoware.Infrastructure.FieldChecks;

/// <summary>
/// T61 (task document 2.4, "Two locks"): the first lock of the two outside services: their keys, and
/// the models they are asked for, as this copy was given them. Without its key a service has no
/// client in the process, so no setting and no fault can make the engine call it. A key or a model
/// name that cannot be one counts as no key, and <see cref="Problems"/> says which variable it was.
/// </summary>
public sealed record FieldCheckAccess
{
    public const string JevKeyVariable = "DEALOWARE_FIELD_CHECK_JEV_KEY";
    public const string JevModelVariable = "DEALOWARE_FIELD_CHECK_JEV_MODEL";
    public const string ModelKeyVariable = "DEALOWARE_FIELD_CHECK_MODEL_KEY";
    public const string ModelVariable = "DEALOWARE_FIELD_CHECK_MODEL";

    /// <summary>The key of TypeSafe AI; null locks Jev.</summary>
    public string? JevKey { get; private init; }

    public string JevModel { get; private init; } = JevFieldCheck.DefaultModel;

    /// <summary>The key of Anthropic; null locks the AI model.</summary>
    public string? ModelKey { get; private init; }

    public string Model { get; private init; } = ModelFieldCheck.DefaultModel;

    /// <summary>A sentence for each variable that holds what it cannot; never its value.</summary>
    public IReadOnlyList<string> Problems { get; private init; } = [];

    /// <summary>A record's own text would show the keys.</summary>
    public override string ToString()
        => $"Jev {(JevKey is null ? "without" : "with")} a key, AI model {(ModelKey is null ? "without" : "with")} a key";

    public static FieldCheckAccess Read(Func<string, string?> variable)
    {
        ArgumentNullException.ThrowIfNull(variable);
        var problems = new List<string>();
        var (jevKey, jevModel) = Service(JevKeyVariable, JevModelVariable, JevFieldCheck.DefaultModel);
        var (modelKey, model) = Service(ModelKeyVariable, ModelVariable, ModelFieldCheck.DefaultModel);
        return new FieldCheckAccess { JevKey = jevKey, JevModel = jevModel, ModelKey = modelKey, Model = model, Problems = problems };

        (string? Key, string Model) Service(string keyVariable, string modelVariable, string defaultModel)
        {
            var key = variable(keyVariable)?.Trim();
            var name = variable(modelVariable)?.Trim();
            if (string.IsNullOrEmpty(name))
                name = defaultModel;
            if (string.IsNullOrEmpty(key))
                return (null, name);

            if (key.Any(c => c is <= ' ' or > '~'))
                problems.Add($"{keyVariable} holds characters a key cannot have, so its service stays locked.");
            else if (!ServiceNames.IsModelName(name))
                problems.Add($"{modelVariable} does not hold the name of a model, so its service stays locked.");
            else
                return (key, name);
            return (null, defaultModel);
        }
    }
}

public static class FieldCheckServiceCollectionExtensions
{
    /// <summary>
    /// The outside adapters this copy has a key for, and the intake of proposed words. With no key,
    /// which is the default, no adapter is registered.
    /// </summary>
    public static IServiceCollection AddOutsideFieldChecks(this IServiceCollection services, FieldCheckAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        services.TryAddSingleton<FieldCheckTransport>();
        services.AddSingleton<FieldTermIntake>();
        if (access.JevKey is { } jevKey)
            Add(provider => new JevFieldCheck(jevKey, access.JevModel, provider.GetRequiredService<FieldCheckTransport>()));
        if (access.ModelKey is { } modelKey)
            Add(provider => new ModelFieldCheck(modelKey, access.Model, provider.GetRequiredService<FieldCheckTransport>()));
        return services;

        void Add<TProvider>(Func<IServiceProvider, TProvider> make) where TProvider : class, IFieldCheckProvider
        {
            services.AddSingleton(make);
            services.AddSingleton<IOutsideFieldCheck>(provider =>
                ActivatorUtilities.CreateInstance<OutsideFieldCheck>(provider, provider.GetRequiredService<TProvider>()));
        }
    }
}
