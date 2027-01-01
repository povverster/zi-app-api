namespace ZiApp.Domain.Accounts;

public enum ColorMode
{
    Light = 1,
    Dark = 2,
}

/// <summary>
/// How a person wants the app to look. The database keeps all of it in one JSON column, so a new setting needs no migration.
/// A setting without a value follows the device or the app.
/// </summary>
public sealed record Personalization
{
    public const int ThemeMaximumLength = 32;

    public const int MaximumHue = 359;

    /// <param name="mode">Null follows the device.</param>
    /// <param name="theme">The web app owns the list of color themes and their colors. Null is its first theme.</param>
    /// <param name="hue">The person's own color as an angle on the color wheel. Null until they choose one.</param>
    public Personalization(ColorMode? mode, string? theme, int? hue)
    {
        if (theme is not null && (theme.Length is 0 or > ThemeMaximumLength || !theme.All(char.IsAsciiLetterLower)))
        {
            throw new ArgumentException("A theme name has 1 to 32 small Latin letters.", nameof(theme));
        }

        if (hue is < 0 or > MaximumHue)
        {
            throw new ArgumentOutOfRangeException(nameof(hue), "A hue is between 0 and 359 degrees.");
        }

        Mode = mode is null ? null : Common.DomainGuard.DefinedEnum(mode.Value, nameof(mode));
        Theme = theme;
        Hue = hue;
    }

    public ColorMode? Mode { get; private init; }

    public string? Theme { get; private init; }

    public int? Hue { get; private init; }
}
