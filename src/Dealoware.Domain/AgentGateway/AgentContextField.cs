namespace Dealoware.Domain.AgentGateway;

using Dealoware.Domain.FieldAcl;

/// <summary>
/// Represents a field value in agent context with its FieldClass classification.
/// Used by the scrubber to evaluate and strip denied fields before model context.
/// </summary>
public sealed class AgentContextField
{
    public string Name { get; }
    public FieldClass FieldClass { get; }
    public object? Value { get; }

    /// <summary>
    /// T47 (task document 2.3, 2.5): the context this one field is judged in; null for the whole
    /// answer's own, as for every field but a knowledge text. A knowledge text's is built from the
    /// owner on its stored row, so the scrubber judges it as its real reader.
    /// </summary>
    public FieldResourceContext? ResourceContext { get; }

    private AgentContextField(string name, FieldClass fieldClass, object? value, FieldResourceContext? resourceContext)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        FieldClass = fieldClass ?? throw new ArgumentNullException(nameof(fieldClass));
        Value = value;
        ResourceContext = resourceContext;
    }

    public static AgentContextField Create(string name, FieldClass fieldClass, object? value, FieldResourceContext? resourceContext = null)
    {
        return new AgentContextField(name, fieldClass, value, resourceContext);
    }

    public static AgentContextField ForDisplayName(object? value)
    {
        return Create("displayName", FieldClass.DisplayName, value);
    }

    public static AgentContextField ForContactEmail(object? value)
    {
        return Create("contactEmail", FieldClass.ContactEmail, value);
    }

    public static AgentContextField ForLoginEmail(object? value)
    {
        return Create("loginEmail", FieldClass.LoginEmail, value);
    }

    public static AgentContextField ForStrategyBody(object? value)
    {
        return Create("strategyBody", FieldClass.StrategyBody, value);
    }
}
