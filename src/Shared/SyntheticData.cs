namespace AzureClub.Shared;

/// <summary>Generatory i walidatory danych syntetycznych (sekcja 2.6): numery formalnie poprawne, ale nieprzydzielone.</summary>
public static class SyntheticData
{
    private static readonly int[] PeselWeights = [1, 3, 7, 9, 1, 3, 7, 9, 1, 3];
    private static readonly int[] NipWeights = [6, 5, 7, 2, 3, 4, 5, 6, 7];

    /// <summary>PESEL z datą urodzenia z lat 2150–2199 (miesiąc + 40): nie może należeć do żadnej osoby.</summary>
    public static string Pesel(Random random)
    {
        var year = random.Next(2150, 2200);
        var month = random.Next(1, 13);
        var day = random.Next(1, DateTime.DaysInMonth(year, month) + 1);
        var digits = new int[11];
        digits[0] = year / 10 % 10;
        digits[1] = year % 10;
        var m = month + 40;
        digits[2] = m / 10;
        digits[3] = m % 10;
        digits[4] = day / 10;
        digits[5] = day % 10;
        for (var i = 6; i < 10; i++) digits[i] = random.Next(0, 10);
        digits[10] = PeselCheckDigit(digits);
        return string.Concat(digits);
    }

    public static string Nip(Random random)
    {
        while (true)
        {
            var digits = new int[10];
            for (var i = 3; i < 9; i++) digits[i] = random.Next(0, 10);
            var checksum = Enumerable.Range(0, 9).Sum(i => digits[i] * NipWeights[i]) % 11;
            if (checksum == 10) continue;
            digits[9] = checksum;
            return string.Concat(digits);
        }
    }

    public static string Iban(Random random)
    {
        var account = string.Concat(Enumerable.Range(0, 16).Select(_ => random.Next(0, 10)));
        return IbanFromAccount("00000000", account);
    }

    public static string IbanFromAccount(string bankCode, string account)
    {
        var bban = bankCode + account;
        var checksum = 98 - Mod97(bban + "252100");
        return $"PL{checksum:00}{bban}";
    }

    public static string Phone(Random random) => $"+48 000 {random.Next(0, 1000):000} {random.Next(0, 1000):000}";

    public static string Email(string firstName, string lastName) =>
        $"{RemoveDiacritics(firstName).ToLowerInvariant()}.{RemoveDiacritics(lastName).ToLowerInvariant()}@example.com";

    public static bool IsValidPesel(string text)
    {
        if (text.Length != 11 || !text.All(char.IsAsciiDigit)) return false;
        var digits = text.Select(c => c - '0').ToArray();
        if (PeselCheckDigit(digits) != digits[10]) return false;
        var year2 = digits[0] * 10 + digits[1];
        var m = digits[2] * 10 + digits[3];
        var day = digits[4] * 10 + digits[5];
        var (century, month) = m switch
        {
            >= 1 and <= 12 => (1900, m),
            >= 21 and <= 32 => (2000, m - 20),
            >= 41 and <= 52 => (2100, m - 40),
            >= 61 and <= 72 => (2200, m - 60),
            >= 81 and <= 92 => (1800, m - 80),
            _ => (0, 0),
        };
        if (century == 0) return false;
        var year = century + year2;
        return day >= 1 && day <= DateTime.DaysInMonth(Math.Min(year, 9999), month);
    }

    public static bool IsValidNip(string text)
    {
        var digits = text.Where(char.IsAsciiDigit).Select(c => c - '0').ToArray();
        if (digits.Length != 10) return false;
        var checksum = Enumerable.Range(0, 9).Sum(i => digits[i] * NipWeights[i]) % 11;
        return checksum != 10 && checksum == digits[9];
    }

    public static bool IsValidPolishIban(string text)
    {
        var iban = text.Replace(" ", "", StringComparison.Ordinal);
        if (iban.Length == 26 && iban.All(char.IsAsciiDigit)) iban = "PL" + iban;
        if (iban.Length != 28 || !iban.StartsWith("PL", StringComparison.Ordinal) || !iban[2..].All(char.IsAsciiDigit)) return false;
        return Mod97(iban[4..] + "2521" + iban[2..4]) == 1;
    }

    private static int PeselCheckDigit(int[] digits)
    {
        var sum = Enumerable.Range(0, 10).Sum(i => digits[i] * PeselWeights[i]);
        return (10 - sum % 10) % 10;
    }

    private static int Mod97(string digits)
    {
        var remainder = 0;
        foreach (var c in digits) remainder = (remainder * 10 + (c - '0')) % 97;
        return remainder;
    }

    private static string RemoveDiacritics(string text) => string.Concat(text.Select(c => c switch
    {
        'ą' => 'a', 'ć' => 'c', 'ę' => 'e', 'ł' => 'l', 'ń' => 'n', 'ó' => 'o', 'ś' => 's', 'ź' or 'ż' => 'z',
        'Ą' => 'A', 'Ć' => 'C', 'Ę' => 'E', 'Ł' => 'L', 'Ń' => 'N', 'Ó' => 'O', 'Ś' => 'S', 'Ź' or 'Ż' => 'Z',
        _ => c,
    }));
}
