namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (task document 2.5): one text to check. <see cref="Kind"/> is one of
/// <see cref="FieldKinds.All"/>; <see cref="Field"/> names the field in a refusal, as the
/// validator names it (<c>Entities[0]: Description</c>); <see cref="Text"/> is the text as sent.
/// </summary>
public sealed record CheckedText(string Kind, string Field, string Text);
