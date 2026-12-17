using AzureClub.Shared;
using Microsoft.Extensions.Configuration;

namespace AzureClub.Tickets;

public sealed class BlobOptions
{
    /// <summary>Domyślnie Azurite (emulator Azure Storage) na localhost:10000.</summary>
    public string ConnectionString { get; set; } = "UseDevelopmentStorage=true";

    [ConfigurationKeyName("Kontener")]
    public string Container { get; set; } = "zgloszenia";
}

public sealed class ConsentOptions
{
    /// <summary>Po tylu sekundach bez decyzji klienta prośba o zgodę kończy się odmową (5 minut).</summary>
    [ConfigurationKeyName("LimitSekund")]
    public int TimeoutSeconds { get; set; } = 300;
}

public sealed class AhpOptions
{
    [ConfigurationKeyName("Wlaczony")]
    public bool Enabled { get; set; }
    public int Port { get; set; } = 7400;

    /// <summary>Token połączenia konsultanta L2; tylko z konfiguracji lokalnej (<c>Ahp:Token</c>, zmienna <c>P3__Ahp__Token</c>). Puste = losowy token na czas działania.</summary>
    public string? Token { get; set; }

    /// <summary>Token połączenia WebSocket (<c>?tkn=</c>) hosta; puste = losowy na czas działania.</summary>
    [ConfigurationKeyName("TokenPolaczenia")]
    public string? ConnectionToken { get; set; }

    [ConfigurationKeyName("WaznoscMinut")]
    public int ValidityMinutes { get; set; } = 480;

    /// <summary>Prawda, gdy aplikacja sama wylosowała tokeny (wtedy wypisuje je raz na konsolę, tylko do użytku lokalnego).</summary>
    public bool TokensGenerated { get; internal set; }

    internal void FillMissingTokens(Func<string> generate)
    {
        if (string.IsNullOrWhiteSpace(Token)) { Token = generate(); TokensGenerated = true; }
        if (string.IsNullOrWhiteSpace(ConnectionToken)) { ConnectionToken = generate(); TokensGenerated = true; }
    }
}

public sealed class P3Options
{
    public string Tenant { get; set; } = "contoso";
    public BlobOptions Blob { get; set; } = new();
    [ConfigurationKeyName("Zgoda")]
    public ConsentOptions Consent { get; set; } = new();
    public AhpOptions Ahp { get; set; } = new();

    /// <summary>Plik SQLite współdzielony przez instancje (właściciele sesji, zwroty, eskalacje, notatki).</summary>
    [ConfigurationKeyName("SciezkaSqlite")]
    public string? SqlitePath { get; set; }

    /// <summary>Bezczynność, po której runtime zwalnia sesję z pamięci (domyślnie 30 minut); stan zostaje w blobach.</summary>
    [ConfigurationKeyName("IdleSekundy")]
    public int IdleSeconds { get; set; } = 1800;

    [ConfigurationKeyName("Instancje")]
    public string[] Instances { get; set; } = [];

    public string SqlitePathOrDefault => SqlitePath ?? Repo.Out("p3", "zgloszenia.db");

    public static P3Options Load(IConfiguration configuration)
    {
        var options = new P3Options();
        configuration.GetSection("P3").Bind(options);
        return options;
    }
}
