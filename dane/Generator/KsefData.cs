using System.Globalization;

namespace AzureClub.Generator;

/// <summary>Zestaw danych przykładu 2 (faktury FA(3), dostawcy, historia dekretacji, plan kont, MPK).</summary>
public static class KsefData
{
    private static readonly DateOnly FirstDay = new(2026, 11, 2);

    public static void Generate(GeneratorContext context)
    {
        var (buyerNip, supplierNips) = KsefCatalog.Nips(context.NewRandom("ksef-nip"));
        var invoices = KsefDataInvoices.Generate(context.NewRandom("ksef-faktury"));

        foreach (var invoice in invoices)
        {
            var number = int.Parse(invoice.Number[^4..], CultureInfo.InvariantCulture);
            var day = FirstDay.AddDays((number - 140) * 25 / 39);
            var createdAt = FormattableString.Invariant($"{day:yyyy-MM-dd}T{8 + number % 9:00}:{number * 7 % 60:00}:00Z");
            var xml = KsefDataWriter.Xml(invoice, supplierNips[invoice.Supplier.Key], buyerNip, day, createdAt);
            context.Write($"ksef/inbox/{invoice.Number.Replace('/', '-')}.xml", xml);
        }

        context.Write("ksef/dostawcy.csv", KsefDataWriter.Csv(
            ["nip", "nazwa", "znany", "regula_konto", "regula_mpk", "regula_kategoria", "regula_slowa"],
            KsefCatalog.Suppliers.Select(d => (IEnumerable<string>)
            [
                supplierNips[d.Key], d.Name, KsefDataWriter.YesNo(d.Known),
                d.Rule?.Account ?? "", d.Rule?.Mpk ?? "", d.Rule?.Category ?? "",
                string.Join(';', d.Rule?.Keywords ?? []),
            ])));

        context.Write("ksef/historia-dekretacji.csv", KsefDataWriter.Csv(
            ["nip", "data", "opis", "konto", "mpk"],
            KsefDataHistory.Entries(context.NewRandom("ksef-historia"), supplierNips).Select(w => (IEnumerable<string>)
            [
                w.Nip, w.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), w.Description, w.Account, w.Mpk,
            ])));

        context.Write("ksef/plan-kont.csv", KsefDataWriter.Csv(
            ["konto", "nazwa", "aktywne", "mpk_wymagane", "nastepca", "nieaktywne_od"],
            KsefCatalog.ChartOfAccounts.Select(k => (IEnumerable<string>)
            [
                k.Number, k.Name, KsefDataWriter.YesNo(k.Active), KsefDataWriter.YesNo(k.MpkRequired), k.Successor, k.InactiveSince,
            ])));

        context.Write("ksef/mpk.csv", KsefDataWriter.Csv(
            ["kod", "nazwa", "aktywne"],
            KsefCatalog.Mpk.Select(m => (IEnumerable<string>)[m.Code, m.Name, KsefDataWriter.YesNo(m.Active)])));

        Console.WriteLine($"  ksef: {invoices.Count} faktur, {KsefCatalog.Suppliers.Count} dostawców");
    }
}
