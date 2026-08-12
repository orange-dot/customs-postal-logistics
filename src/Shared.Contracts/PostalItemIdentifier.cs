using System.Text;

namespace CustomsPostalLogistics.Shared.Contracts;

public sealed record PostalItemIdentifier
{
    public PostalItemIdentifier(string scheme, string value)
    {
        Scheme = NormalizeScheme(scheme);
        Value = NormalizeValue(value);
    }

    public string Scheme { get; }

    public string Value { get; }

    public string Canonical => $"{Scheme}:{Value}";

    private static string NormalizeScheme(string scheme)
    {
        ArgumentNullException.ThrowIfNull(scheme);
        var normalized = scheme.Trim().ToLowerInvariant();
        if (normalized.Length == 0 || !IsAsciiLetter(normalized[0]))
        {
            throw new ArgumentException("Postal scheme must start with a lowercase ASCII letter.", nameof(scheme));
        }

        foreach (var character in normalized)
        {
            if (!IsAsciiLetter(character) && !char.IsAsciiDigit(character) && character is not '-' and not '_')
            {
                throw new ArgumentException("Postal scheme must be an ASCII code identifier.", nameof(scheme));
            }
        }

        return normalized;
    }

    private static string NormalizeValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var normalized = value.Trim().Normalize(NormalizationForm.FormC);
        return normalized.Length > 0
            ? normalized
            : throw new ArgumentException("Postal value cannot be empty.", nameof(value));
    }

    private static bool IsAsciiLetter(char character) => character is >= 'a' and <= 'z';
}
