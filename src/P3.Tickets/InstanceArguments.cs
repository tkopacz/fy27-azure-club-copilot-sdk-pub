namespace AzureClub.Tickets;

/// <summary>Wydziela własne przełączniki instancji, żeby dostawca konfiguracji wiersza poleceń nie traktował <c>--ahp</c> jak pary klucz-wartość.</summary>
public static class InstanceArguments
{
    public static (int? Port, bool Ahp, string[] Remaining) Parse(string[] args)
    {
        int? port = null;
        var ahp = false;
        var remaining = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--ahp":
                    ahp = true;
                    break;
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p) && p is > 0 and < 65536:
                    port = p;
                    i++;
                    break;
                case "--port":
                    throw new ArgumentException("Przełącznik --port wymaga numeru portu (1–65535).");
                default:
                    remaining.Add(args[i]);
                    break;
            }
        }
        return (port, ahp, remaining.ToArray());
    }
}
