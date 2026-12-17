namespace Contoso.Shop.Cart;

public sealed class CartStore
{
    public const int MaxQuantity = 44;

    private readonly Dictionary<Guid, Cart> _carts = [];
    private readonly Lock _lock = new();

    public Cart Create()
    {
        var cart = new Cart(Guid.NewGuid(), []);
        lock (_lock)
        {
            _carts[cart.Id] = cart;
        }
        return cart;
    }

    public Cart? Get(Guid id)
    {
        lock (_lock)
        {
            return _carts.GetValueOrDefault(id);
        }
    }

    /// <returns>Zaktualizowany koszyk; null, gdy koszyk nie istnieje; błąd, gdy ilość przekracza limit.</returns>
    public (Cart? Cart, string? Error) Add(Guid id, int productId, int quantity)
    {
        lock (_lock)
        {
            if (!_carts.TryGetValue(id, out var cart))
                return (null, null);

            var items = cart.Items.ToList();
            var index = items.FindIndex(x => x.ProductId == productId);
            var total = quantity + (index >= 0 ? items[index].Quantity : 0);
            if (total > MaxQuantity)
                return (cart, $"Maksymalna ilość jednego produktu to {MaxQuantity}.");

            if (index >= 0)
                items[index] = items[index] with { Quantity = total };
            else
                items.Add(new CartItem(productId, quantity));

            var updated = cart with { Items = items };
            _carts[id] = updated;
            return (updated, null);
        }
    }
}