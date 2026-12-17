namespace Contoso.Shop.Catalog;

public sealed class ProductStore
{
    public IReadOnlyList<Product> List(string? category) =>
        string.IsNullOrWhiteSpace(category)
            ? ProductData.All
            : ProductData.All.Where(p => string.Equals(p.Category, category, StringComparison.OrdinalIgnoreCase)).ToList();

    public Product? Find(int id) => ProductData.All.FirstOrDefault(p => p.Id == id);
}