namespace Contoso.Shop.Orders;

public sealed class OrderStore(TimeProvider clock)
{
    private readonly Dictionary<string, Order> _orders = [];
    private readonly Lock _lock = new();

    public Order Create(NewOrder newOrder)
    {
        lock (_lock)
        {
            var number = $"ZAM-{_orders.Count + 1:D6}";
            var total = newOrder.Items.Sum(p => p.Price * p.Quantity);
            var order = new Order(number, newOrder.CustomerId, newOrder.Items, total, clock.GetUtcNow());
            _orders[number] = order;
            return order;
        }
    }

    public Order? Get(string number)
    {
        lock (_lock)
        {
            return _orders.GetValueOrDefault(number);
        }
    }

    public IReadOnlyList<Order> List(string? customerId)
    {
        lock (_lock)
        {
            return _orders.Values
                .Where(z => customerId is null || z.CustomerId == customerId)
                .OrderBy(z => z.Number, StringComparer.Ordinal)
                .ToList();
        }
    }
}