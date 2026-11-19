namespace Salon.Core;

public sealed class NormalizationException : FormatException
{
    public NormalizationException(string message) : base(message) { }
}

public readonly record struct PhoneNumber(string Digits, bool IsPakistani)
{
    /// <summary>International subscriber number; never the Pakistani domestic leading zero.</summary>
    public string WhatsAppNumber => IsPakistani ? "92" + Digits[1..] : Digits;
}

/// <summary>D8 input canonicalization. No whitespace is introduced into stored identifiers.</summary>
public static class Normalization
{
    public static PhoneNumber Phone(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) throw Invalid("Phone is required");
        string raw = input.Trim();
        bool international = raw.StartsWith('+');
        bool doubleZero = false;
        if (international) raw = raw[1..];
        else if (raw.StartsWith("00", StringComparison.Ordinal)) { raw = raw[2..]; doubleZero = true; }

        if ((international || doubleZero) && raw.StartsWith("920", StringComparison.Ordinal))
            throw Invalid("Phone repeats the Pakistani prefix and domestic zero");
        var digits = new char[raw.Length];
        var count = 0;
        foreach (char c in raw)
        {
            if (char.IsAsciiDigit(c)) digits[count++] = c;
            else if (c is not (' ' or '-')) throw Invalid("Phone contains characters other than digits, spaces or dashes");
        }
        return Canonical(international, doubleZero, new string(digits, 0, count));
    }

    private static PhoneNumber Canonical(bool plus, bool doubleZero, string digits)
    {
        if ((plus || doubleZero) && digits.StartsWith("00", StringComparison.Ordinal))
            throw Invalid("Phone contains a repeated international prefix");
        bool countryPrefix = plus || doubleZero || digits.StartsWith("92", StringComparison.Ordinal);
        if (countryPrefix && digits.StartsWith("92", StringComparison.Ordinal) && digits.Length == 12)
            digits = "0" + digits[2..]; // +92 / 0092 / bare Pakistani international form
        else if (!countryPrefix && digits.Length == 10 && digits.StartsWith('3'))
            digits = "0" + digits;

        bool isPk = System.Text.RegularExpressions.Regex.IsMatch(digits, "^03[0-9]{9}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!isPk && (digits.Length < 10 || digits.Length > 15 || (plus || doubleZero) && digits.StartsWith('0')))
            throw Invalid("Phone must be a Pakistani 03X number or 10-15 international digits");
        return new PhoneNumber(digits, isPk);
    }

    /// <summary>BIL-12 sends the text; this method never sends a message or embeds credentials.</summary>
    public static string WhatsAppUrl(string? phone, string? text)
    {
        if (text is null) throw Invalid("Message text is required");
        return $"https://wa.me/{Phone(phone).WhatsAppNumber}?text={Uri.EscapeDataString(text)}";
    }

    public static string Cnic(string? input)
    {
        if (input is null) throw Invalid("CNIC is required");
        if (!System.Text.RegularExpressions.Regex.IsMatch(input, "^([0-9]{5})-?([0-9]{7})-?([0-9])$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            || digitsOnlyLength(input) != 13) throw Invalid("CNIC must be 13 digits, optionally with two dashes");
        return string.Concat(input.Where(char.IsAsciiDigit));
    }

    public static string MaskCnic(string? input) => "*********" + Cnic(input)[^4..];

    private static int digitsOnlyLength(string input) => input.Count(char.IsAsciiDigit);
    private static NormalizationException Invalid(string message) => new(message);
}
