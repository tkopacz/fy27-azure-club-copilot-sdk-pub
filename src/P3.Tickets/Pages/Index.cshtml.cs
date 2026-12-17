using AzureClub.Tickets.Data;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace AzureClub.Tickets.Pages;

public sealed class IndexModel(P3Options options, ShopData data) : PageModel
{
    public IReadOnlyList<string> Instances { get; } = options.Instances;

    public IReadOnlyList<Customer> Customers { get; } = data.Customers;

    public Customer? CurrentCustomer { get; private set; }

    public void OnGet()
    {
        if (Request.Cookies.TryGetValue(Endpoints.SessionEndpoints.Cookie, out var id))
            CurrentCustomer = Customers.FirstOrDefault(k => k.Id == id);
    }
}
