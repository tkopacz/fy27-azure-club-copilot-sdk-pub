namespace Contoso.Shop.Catalog;

internal static class ProductData
{
    public static readonly IReadOnlyList<Product> All =
    [
        new(1, "Marker permanentny", "biuro", 23.19m, 46),
        new(2, "Kabel HDMI", "elektronika", 243.93m, 39),
        new(3, "Słuchawki bezprzewodowe", "elektronika", 331.61m, 50),
        new(4, "Segregator", "biuro", 223.06m, 71),
        new(5, "Świeca zapachowa", "dom", 358.2m, 36),
        new(6, "Ładowarka USB-C", "elektronika", 53.98m, 10),
        new(7, "Zszywacz", "biuro", 101.88m, 56),
        new(8, "Mysz bezprzewodowa", "elektronika", 329.35m, 81),
        new(9, "Klawiatura", "elektronika", 159.45m, 57),
        new(10, "Termos", "dom", 275.5m, 70),
    ];
}