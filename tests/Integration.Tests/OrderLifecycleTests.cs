using System.Net;
using System.Net.Http.Json;

namespace Integration.Tests;

/// <summary>
/// The whole cross-module saga end to end, over HTTP, against real PostgreSQL:
/// Catalog → (ProductCreated) → Inventory; Sales → (OrderPlaced) → Inventory
/// → (StockReserved) → Sales → (OrderConfirmed) → Notifications + Reporting;
/// cancel → (OrderCancelled) → Inventory releases, Reporting reverses.
/// No module references another module's internals — only *.Contracts.
/// </summary>
[Collection(PlatformCollection.Name)]
public sealed class OrderLifecycleTests(PlatformFixture fixture)
{
    [Fact]
    public async Task Order_IsConfirmed_ReportedAndNotified_ThenCancellationReleasesStock()
    {
        var tenant = await fixture.RegisterTenantAsync();
        var api = tenant.Client;

        // Catalog: create a product. Inventory opens a stock record for it via ProductCreated.
        var product = await (await api.PostAsJsonAsync("/api/catalog/products", new { Sku = "widget-1", Name = "Widget", Price = 12.50m }))
            .ReadAsync<ProductView>(HttpStatusCode.Created);
        Assert.Equal("WIDGET-1", product.Sku);

        await Api.EventuallyAsync(
            () => api.GetAsync("/api/inventory/stock/WIDGET-1"),
            r => r.StatusCode == HttpStatusCode.OK,
            "Inventory has created a stock record from ProductCreated");

        (await api.PostAsJsonAsync("/api/inventory/stock", new { Sku = "WIDGET-1", Quantity = 100 })).EnsureSuccessStatusCode();

        // Sales: the price comes from Catalog, not the request.
        var placed = await (await api.PostAsJsonAsync("/api/sales/orders", new
        {
            CustomerName = "Ada Lovelace",
            CustomerEmail = "ada@example.com",
            Lines = new[] { new { Sku = "widget-1", Quantity = 7 } },
        })).ReadAsync<OrderView>(HttpStatusCode.Created);
        Assert.Equal("Placed", placed.Status);
        Assert.Equal(87.50m, placed.Total);

        await Api.EventuallyAsync(
            () => api.GetAsync<OrderView>($"/api/sales/orders/{placed.Id}"),
            o => o.Status == "Confirmed",
            "Sales confirmed the order after Inventory reserved stock");

        var reserved = await api.GetAsync<StockView>("/api/inventory/stock/WIDGET-1");
        Assert.Equal(7, reserved.QuantityReserved);
        Assert.Equal(93, reserved.QuantityAvailable);
        Assert.Equal(new StockSummaryView(1, 100, 7, 93, 0), await api.GetAsync<StockSummaryView>("/api/inventory/summary"));

        var holding = await api.GetAsync<Paged<ReservationView>>("/api/inventory/reservations?status=Active&sku=widget-1");
        Assert.Equal(placed.Id, Assert.Single(holding.Items).OrderId);
        Assert.Empty((await api.GetAsync<Paged<ReservationView>>("/api/inventory/reservations?sku=OTHER")).Items);

        await Api.EventuallyAsync(
            () => api.GetAsync<SalesReportView>("/api/reporting/sales"),
            r => r is { ConfirmedOrders: 1, Revenue: 87.50m, ItemsSold: 7 },
            "Reporting booked the confirmed order");

        var top = await api.GetAsync<TopOrdersView>("/api/reporting/sales/top-orders");
        Assert.Equal(new TopOrderView(placed.Id, 87.50m, 7), Assert.Single(top.Orders));

        var monthly = await api.GetAsync<MonthlySalesView>("/api/reporting/sales/monthly");
        Assert.Equal(DateTime.UtcNow.Year, monthly.Year);
        Assert.Equal(Enumerable.Range(1, 12), monthly.Months.Select(m => m.Month));
        Assert.Equal(new MonthlySalesRowView(DateTime.UtcNow.Month, 1, 0, 87.50m, 7), monthly.Months.Single(m => m.ConfirmedOrders > 0));
        Assert.Equal((87.50m, 1, 7), (monthly.Revenue, monthly.ConfirmedOrders, monthly.ItemsSold));
        Assert.Equal(0, (await api.GetAsync<MonthlySalesView>($"/api/reporting/sales/monthly?year={DateTime.UtcNow.Year - 1}")).ConfirmedOrders);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.GetAsync("/api/reporting/sales/monthly?year=1999")).StatusCode);

        var today = DateTime.UtcNow.DayOfWeek.ToString();
        var byWeekday = await api.GetAsync<WeekdaySalesView>("/api/reporting/sales/by-weekday");
        Assert.Equal(["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"], byWeekday.Weekdays.Select(w => w.DayOfWeek));
        Assert.All(byWeekday.Weekdays, w => Assert.Equal(4, w.Days));
        Assert.Equal(new WeekdaySalesRowView(today, 4, 1, 0, 87.50m, 7), byWeekday.Weekdays.Single(w => w.ConfirmedOrders > 0));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await api.GetAsync("/api/reporting/sales/by-weekday?from=2026-03-02&to=2026-03-01")).StatusCode);

        // Cancel: the compensating path.
        var cancelled = await (await api.PostAsync($"/api/sales/orders/{placed.Id}/cancel", null)).ReadAsync<OrderView>();
        Assert.Equal("Cancelled", cancelled.Status);

        await Api.EventuallyAsync(
            () => api.GetAsync<StockView>("/api/inventory/stock/WIDGET-1"),
            s => s.QuantityReserved == 0 && s.QuantityAvailable == 100,
            "Inventory released the reservation");
        Assert.Empty((await api.GetAsync<Paged<ReservationView>>("/api/inventory/reservations?status=Active")).Items);
        var released = Assert.Single((await api.GetAsync<Paged<ReservationView>>("/api/inventory/reservations?status=Released")).Items);
        Assert.Equal(placed.Id, released.OrderId);

        await Api.EventuallyAsync(
            () => api.GetAsync<SalesReportView>("/api/reporting/sales"),
            r => r is { CancelledOrders: 1, Revenue: 0m },
            "Reporting reversed the cancelled revenue");
        Assert.Empty((await api.GetAsync<TopOrdersView>("/api/reporting/sales/top-orders")).Orders);
        var monthlyAfterCancel = await api.GetAsync<MonthlySalesView>("/api/reporting/sales/monthly");
        Assert.Equal((0m, 1, 1, 0), (monthlyAfterCancel.Revenue, monthlyAfterCancel.ConfirmedOrders, monthlyAfterCancel.CancelledOrders, monthlyAfterCancel.ItemsSold));
        var weekdayAfterCancel = (await api.GetAsync<WeekdaySalesView>("/api/reporting/sales/by-weekday")).Weekdays.Single(w => w.ConfirmedOrders > 0);
        Assert.Equal((0m, 1), (weekdayAfterCancel.Revenue, weekdayAfterCancel.CancelledOrders));

        var notifications = await Api.EventuallyAsync(
            () => api.GetAsync<Paged<NotificationView>>("/api/notifications"),
            p => p.Items.Count >= 3,
            "welcome, confirmation and cancellation emails were sent");
        Assert.Contains(notifications.Items, n => n.Recipient == tenant.OwnerEmail && n.Subject.StartsWith("Welcome"));
        Assert.Contains(notifications.Items, n => n.Recipient == "ada@example.com" && n.Subject.EndsWith("confirmed"));
        Assert.Contains(notifications.Items, n => n.Recipient == "ada@example.com" && n.Subject.EndsWith("cancelled"));
    }

    [Fact]
    public async Task PlacingOrder_WithoutEnoughStock_IsRejectedUpFront()
    {
        var api = (await fixture.RegisterTenantAsync()).Client;
        (await api.PostAsJsonAsync("/api/catalog/products", new { Sku = "SCARCE", Name = "Scarce thing", Price = 5m })).EnsureSuccessStatusCode();
        (await api.PostAsJsonAsync("/api/inventory/stock", new { Sku = "SCARCE", Quantity = 2 })).EnsureSuccessStatusCode();

        var response = await api.PostAsJsonAsync("/api/sales/orders", new
        {
            CustomerName = "Grace Hopper",
            CustomerEmail = "grace@example.com",
            Lines = new[] { new { Sku = "SCARCE", Quantity = 3 } },
        });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Orders.InsufficientStock", await response.ErrorCodeAsync());
    }

    [Fact]
    public async Task StockSummary_CountsOutOfStockSkus()
    {
        var api = (await fixture.RegisterTenantAsync()).Client;
        Assert.Equal(new StockSummaryView(0, 0, 0, 0, 0), await api.GetAsync<StockSummaryView>("/api/inventory/summary"));

        (await api.PostAsJsonAsync("/api/inventory/stock", new { Sku = "IN-STOCK", Quantity = 5 })).EnsureSuccessStatusCode();
        (await api.PostAsJsonAsync("/api/inventory/stock", new { Sku = "SOLD-OUT", Quantity = 3 })).EnsureSuccessStatusCode();
        (await api.PutAsJsonAsync("/api/inventory/stock/SOLD-OUT", new { QuantityOnHand = 0 })).EnsureSuccessStatusCode();

        Assert.Equal(new StockSummaryView(2, 5, 0, 5, 1), await api.GetAsync<StockSummaryView>("/api/inventory/summary"));
    }

    [Fact]
    public async Task WriteOff_RemovesUnreservedUnits_AndRejectsReservedOnes()
    {
        var api = (await fixture.RegisterTenantAsync()).Client;
        (await api.PostAsJsonAsync("/api/catalog/products", new { Sku = "WHATSIT", Name = "Whatsit", Price = 2m })).EnsureSuccessStatusCode();
        (await api.PostAsJsonAsync("/api/inventory/stock", new { Sku = "WHATSIT", Quantity = 10 })).EnsureSuccessStatusCode();
        (await api.PostAsJsonAsync("/api/sales/orders", new
        {
            CustomerName = "Ada Lovelace",
            CustomerEmail = "ada@example.com",
            Lines = new[] { new { Sku = "WHATSIT", Quantity = 4 } },
        })).EnsureSuccessStatusCode();
        await Api.EventuallyAsync(
            () => api.GetAsync<StockView>("/api/inventory/stock/WHATSIT"),
            s => s.QuantityReserved == 4,
            "Inventory reserved stock for the order");

        var tooMany = await api.PostAsJsonAsync("/api/inventory/stock/whatsit/write-off", new { Quantity = 7 });
        Assert.Equal(HttpStatusCode.Conflict, tooMany.StatusCode);
        Assert.Equal("Stock.BelowReserved", await tooMany.ErrorCodeAsync());

        var after = await (await api.PostAsJsonAsync("/api/inventory/stock/whatsit/write-off", new { Quantity = 6 })).ReadAsync<StockView>();
        Assert.Equal((4, 4, 0), (after.QuantityOnHand, after.QuantityReserved, after.QuantityAvailable));

        Assert.Equal(HttpStatusCode.BadRequest,
            (await api.PostAsJsonAsync("/api/inventory/stock/WHATSIT/write-off", new { Quantity = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.PostAsJsonAsync("/api/inventory/stock/NOPE/write-off", new { Quantity = 1 })).StatusCode);
    }

    [Fact]
    public async Task ListStock_SearchesSkus_CaseInsensitively_AndLiterally()
    {
        var api = (await fixture.RegisterTenantAsync()).Client;
        foreach (var (sku, quantity) in new[] { ("WIDGET-1", 1), ("WIDGET-2", 50), ("GADGET_1", 1) })
        {
            (await api.PostAsJsonAsync("/api/inventory/stock", new { Sku = sku, Quantity = quantity })).EnsureSuccessStatusCode();
        }

        var widgets = await api.GetAsync<Paged<StockView>>("/api/inventory/stock?search=%20widg%20");
        Assert.Equal(["WIDGET-1", "WIDGET-2"], widgets.Items.Select(s => s.Sku));

        // "_" and "%" are plain characters here, not SQL wildcards.
        Assert.Equal("GADGET_1", Assert.Single((await api.GetAsync<Paged<StockView>>("/api/inventory/stock?search=_")).Items).Sku);
        Assert.Empty((await api.GetAsync<Paged<StockView>>("/api/inventory/stock?search=%25")).Items);

        // Combines with the low-stock filter.
        var lowWidgets = await api.GetAsync<Paged<StockView>>("/api/inventory/stock?search=widget&maxAvailable=5");
        Assert.Equal("WIDGET-1", Assert.Single(lowWidgets.Items).Sku);
    }

    [Fact]
    public async Task ListOrders_FiltersByCustomerEmail_CaseInsensitively()
    {
        var api = (await fixture.RegisterTenantAsync()).Client;
        (await api.PostAsJsonAsync("/api/catalog/products", new { Sku = "GIZMO", Name = "Gizmo", Price = 3m })).EnsureSuccessStatusCode();
        (await api.PostAsJsonAsync("/api/inventory/stock", new { Sku = "GIZMO", Quantity = 10 })).EnsureSuccessStatusCode();

        var adas = await (await api.PostAsJsonAsync("/api/sales/orders", new
        {
            CustomerName = "Ada Lovelace",
            CustomerEmail = "Ada@Example.com",
            Lines = new[] { new { Sku = "GIZMO", Quantity = 1 } },
        })).ReadAsync<OrderView>(HttpStatusCode.Created);
        (await api.PostAsJsonAsync("/api/sales/orders", new
        {
            CustomerName = "Grace Hopper",
            CustomerEmail = "grace@example.com",
            Lines = new[] { new { Sku = "GIZMO", Quantity = 1 } },
        })).EnsureSuccessStatusCode();

        var forAda = await api.GetAsync<Paged<OrderView>>("/api/sales/orders?customerEmail=%20ada@example.COM%20");
        Assert.Equal(adas.Id, Assert.Single(forAda.Items).Id);

        Assert.Equal(2, (await api.GetAsync<Paged<OrderView>>("/api/sales/orders")).TotalCount);
        Assert.Equal(0, (await api.GetAsync<Paged<OrderView>>("/api/sales/orders?customerEmail=nobody@example.com")).TotalCount);
    }

    [Fact]
    public async Task CustomerSummary_CountsOrdersByStatus_AndConfirmedSpend()
    {
        var api = (await fixture.RegisterTenantAsync()).Client;
        (await api.PostAsJsonAsync("/api/catalog/products", new { Sku = "THINGAMAJIG", Name = "Thingamajig", Price = 10m })).EnsureSuccessStatusCode();
        (await api.PostAsJsonAsync("/api/inventory/stock", new { Sku = "THINGAMAJIG", Quantity = 20 })).EnsureSuccessStatusCode();

        async Task<OrderView> Place(string email, int quantity) => await (await api.PostAsJsonAsync("/api/sales/orders", new
        {
            CustomerName = "Someone",
            CustomerEmail = email,
            Lines = new[] { new { Sku = "THINGAMAJIG", Quantity = quantity } },
        })).ReadAsync<OrderView>(HttpStatusCode.Created);

        var first = await Place("Ada@Example.com", 1);
        await Place("ada@example.com", 3);
        await Place("grace@example.com", 5);

        await Api.EventuallyAsync(
            () => api.GetAsync<CustomerSummaryView>("/api/sales/customers/summary?email=ada@example.com"),
            s => s is { TotalOrders: 2, TotalSpent: 40m },
            "both of Ada's orders were confirmed");

        (await api.PostAsync($"/api/sales/orders/{first.Id}/cancel", null)).EnsureSuccessStatusCode();
        var summary = await api.GetAsync<CustomerSummaryView>("/api/sales/customers/summary?email=%20ADA@example.com");
        Assert.Equal("ada@example.com", summary.CustomerEmail);
        Assert.Equal(30m, summary.TotalSpent);
        Assert.Equal(1, summary.ByStatus.Single(s => s.Status == "Confirmed").Count);
        Assert.Equal(1, summary.ByStatus.Single(s => s.Status == "Cancelled").Count);

        var unknown = await api.GetAsync("/api/sales/customers/summary?email=nobody@example.com");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("Orders.CustomerNotFound", await unknown.ErrorCodeAsync());
    }

    [Fact]
    public async Task ListOrders_FiltersByPlacedDateRange()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var api = (await fixture.RegisterTenantAsync()).Client;
        (await api.PostAsJsonAsync("/api/catalog/products", new { Sku = "DOOHICKEY", Name = "Doohickey", Price = 4m })).EnsureSuccessStatusCode();
        (await api.PostAsJsonAsync("/api/inventory/stock", new { Sku = "DOOHICKEY", Quantity = 10 })).EnsureSuccessStatusCode();
        var placed = await (await api.PostAsJsonAsync("/api/sales/orders", new
        {
            CustomerName = "Ada Lovelace",
            CustomerEmail = "ada@example.com",
            Lines = new[] { new { Sku = "DOOHICKEY", Quantity = 1 } },
        })).ReadAsync<OrderView>(HttpStatusCode.Created);

        var fromToday = await api.GetAsync<Paged<OrderView>>($"/api/sales/orders?from={today:yyyy-MM-dd}");
        Assert.Equal(placed.Id, Assert.Single(fromToday.Items).Id);
        Assert.Equal(0, (await api.GetAsync<Paged<OrderView>>($"/api/sales/orders?to={today.AddDays(-1):yyyy-MM-dd}")).TotalCount);

        var inverted = await api.GetAsync($"/api/sales/orders?from={today:yyyy-MM-dd}&to={today.AddDays(-1):yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.BadRequest, inverted.StatusCode);

        // Status counts honour the same range.
        Assert.Equal(1, (await api.GetAsync<StatusCountsView>($"/api/sales/orders/status-counts?from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}")).Total);
        Assert.Equal(0, (await api.GetAsync<StatusCountsView>($"/api/sales/orders/status-counts?to={today.AddDays(-1):yyyy-MM-dd}")).Total);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await api.GetAsync($"/api/sales/orders/status-counts?from={today:yyyy-MM-dd}&to={today.AddDays(-1):yyyy-MM-dd}")).StatusCode);
    }

    [Fact]
    public async Task PlacingOrder_ForUnknownProduct_Fails()
    {
        var api = (await fixture.RegisterTenantAsync()).Client;

        var response = await api.PostAsJsonAsync("/api/sales/orders", new
        {
            CustomerName = "Grace Hopper",
            CustomerEmail = "grace@example.com",
            Lines = new[] { new { Sku = "NOPE", Quantity = 1 } },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Orders.UnknownProduct", await response.ErrorCodeAsync());
    }
}
