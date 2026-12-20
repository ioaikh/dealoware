namespace Dealoware.Domain.Settings;

/// <summary>
/// T20 (E6.2): open sign-up is on unless a setting says otherwise.
/// On is the default for an engine someone runs themselves.
/// Off is the hosted service, where a participant exists only through the Platform.
/// The verified-email rules apply when it is off, because that is when the Platform can set the mark.
/// </summary>
public static class OpenSignUp
{
    public const string Key = "open-sign-up";

    public const string ConfigKey = "Platform:OpenSignUp";

    public static async Task<bool> IsOnAsync(string? configured, Func<CancellationToken, Task<string?>> readSetting, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return !IsOff(configured);
        var stored = await readSetting(cancellationToken);
        return stored is null || !IsOff(stored);
    }

    public static bool IsOff(string value)
        => string.Equals(value.Trim(), "false", StringComparison.OrdinalIgnoreCase)
           || string.Equals(value.Trim(), "off", StringComparison.OrdinalIgnoreCase)
           || value.Trim() == "0";
}
