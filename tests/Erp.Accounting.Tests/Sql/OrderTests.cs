using Erp.Accounting.Application.FiscalYears;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.Forms.Application;
using Erp.Forms.Domain;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.Purchases.Application;
using Erp.Purchases.Domain;
using Erp.Sales.Application;
using Erp.Sales.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.Treasury.Application;
using Erp.Treasury.Domain;
using Microsoft.EntityFrameworkCore;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Accounting.Tests.Sql;

/// <summary>سفارش فروش و خرید، رزرو و واحد فرعی (سال ۱۴۱۹).</summary>
[Collection(SqlCollection.Name)]
public class OrderTests(SqlFixture db)
{
    private static readonly SemaphoreSlim Lock = new(1, 1);
    private static Seed? _seed;
    private static int _code;

    private sealed record Seed(int Group, short Unit, short Carton, int ServiceGroup);

    private async Task<Seed> SeedAsync()
    {
        await Lock.WaitAsync();
        try
        {
            if (_seed is { } s) return s;
            // بستن سال ۱۴۱۸ در تست دیگری شاید همین سال را ساخته باشد
            if ((await db.Run<FiscalYearService, List<FiscalYearDto>>(x => x.GetAllAsync(default))).All(y => y.Title != "1419")) await db.Run<FiscalYearService, short>(x => x.CreateAsync(1419, 1, default));
            var goods = (await db.Run<ItemGroupService, List<ItemGroupDto>>(x => x.GetAllAsync(false, default))).Single(g => g.Title == "کالای بازرگانی");
            var service = await db.Run<ItemGroupService, int>(x => x.CreateAsync(new SaveItemGroupRequest("خدمت سفارش", ItemKind.Service, goods.SalesAccountId, goods.SalesReturnAccountId, null, null), default));
            var units = await db.Run<ItemService, List<ItemUnitDto>>(x => x.GetUnitsAsync(default));
            return _seed = new Seed(goods.Id, units[0].Id, units[1].Id, service);
        }
        finally { Lock.Release(); }
    }

    private async Task<int> Item(string title, decimal? min = null, decimal carton = 12)
    {
        var s = await SeedAsync();
        return await db.Run<ItemService, int>(x => x.CreateAsync(new SaveItemRequest(null, title, s.Group, s.Unit, CategoryId: 5, MinStock: min, Packs: [new ItemPackRequest(s.Carton, carton)]), default));
    }

    private async Task<int> Person(string name, string role)
    {
        var roles = await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default));
        return await db.Run<PersonService, int>(s => s.CreateAsync(new SavePersonRequest { Kind = PersonKind.Natural, FirstName = "سفارش", LastName = name, RoleIds = [roles.Single(r => r.Code == role).Id] }, default));
    }

    private Task<int> Warehouse() => db.Run<WarehouseService, int>(s => s.CreateAsync(new SaveWarehouseRequest($"ORD{++_code}", $"انبار سفارش {_code}"), default));

    private Task<long> Stock(StockDocType type, int warehouse, int? party, string date, params StockLineRequest[] lines) =>
        db.Run<StockDocService, long>(s => s.CreateAsync(new SaveStockDocRequest(type, date, warehouse, party, null, [.. lines]), default));

    /// <summary>اجرا مثل رابط کاربری: هشدار پرسیده می‌شود.</summary>
    private async Task<T> Ask<TService, T>(Func<TService, Task<T>> operation, params string[] accept) where TService : notnull
    {
        await using var scope = db.Services.CreateAsyncScope();
        var c = scope.ServiceProvider.GetRequiredService<Confirmations>();
        c.Interactive = true;
        foreach (var key in accept) c.Accept(key);
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private static SaveSalesOrderRequest Order(int customer, int? warehouse, params SalesOrderLineRequest[] lines) => new("1419/02/01", "1419/02/20", customer, warehouse, null, "PO-7", true, null, null, [.. lines]);

    private async Task<decimal> Available(int item, int warehouse) => (await db.Run<SupplyService, Dictionary<int, AvailabilityDto>>(s => s.AvailabilityAsync([item], warehouse, null, default)))[item].Available;

    [Fact]
    public async Task Secondary_unit_is_kept_and_checked_against_factor()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        var (item, warehouse) = (await Item("واحد فرعی الف"), await Warehouse());
        var pack = new PackInput(s.Carton, 3);
        await Assert.ThrowsAsync<DomainException>(() => Stock(StockDocType.Opening, warehouse, null, "1419/01/01", new StockLineRequest(item, 35, EnteredPrice: 10, Pack: pack)));
        var doc = await Stock(StockDocType.Opening, warehouse, null, "1419/01/01", new StockLineRequest(item, 36, EnteredPrice: 10, Pack: pack));
        var line = (await db.Run<StockDocService, StockDocDto>(x => x.GetAsync(doc, default))).Lines.Single();
        Assert.Equal((36m, pack), (line.Quantity, line.Pack));
        Assert.NotNull(line.PackUnit);

        SaveItemRequest Save(params ItemPackRequest[] packs) => new(null, "واحد فرعی الف", s.Group, s.Unit, CategoryId: 5, Packs: [.. packs]);
        foreach (var bad in new[] { Save(new ItemPackRequest(s.Unit, 2)), Save(new ItemPackRequest(s.Carton, 0)), Save(new ItemPackRequest(s.Carton, 2), new ItemPackRequest(s.Carton, 3)) })
            await Assert.ThrowsAsync<DomainException>(() => db.Run<ItemService>(x => x.UpdateAsync(item, bad, default)));
        // عوض شدن ضریب، سندهای قبلی را عوض نمی‌کند
        await db.Run<ItemService>(x => x.UpdateAsync(item, Save(new ItemPackRequest(s.Carton, 10)), default));
        Assert.Equal((36m, pack), (await db.Run<StockDocService, StockDocDto>(x => x.GetAsync(doc, default))).Lines.Select(l => (l.Quantity, l.Pack!)).Single());
    }

    [Fact]
    public async Task Measure_units_are_managed_and_protected_when_used()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        Assert.Contains(await db.Run<MeasureUnitService, List<MeasureUnitDto>>(x => x.GetAllAsync(default)), u => u.Title == "کارتن");
        var id = await db.Run<MeasureUnitService, short>(x => x.SaveAsync(null, "پالت  آزمون", true, default));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<MeasureUnitService, short>(x => x.SaveAsync(null, "پالت آزمون", true, default)));
        await db.Run<MeasureUnitService, short>(x => x.SaveAsync(id, "پالت بزرگ آزمون", false, default));
        Assert.DoesNotContain(await db.Run<ItemService, List<ItemUnitDto>>(x => x.GetUnitsAsync(default)), u => u.Id == id);
        await db.Run<MeasureUnitService>(x => x.DeleteAsync(id, default));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<MeasureUnitService>(x => x.DeleteAsync(s.Unit, default)));
    }

    [Fact]
    public async Task Sales_order_reserves_delivers_and_prices_the_invoice()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        var (item, warehouse) = (await Item("رزرو الف"), await Warehouse());
        var (ali, sara) = (await Person("مشتری الف", RoleCodes.Customer), await Person("مشتری ب", RoleCodes.Customer));
        var service = await db.Run<ItemService, int>(x => x.CreateAsync(new SaveItemRequest(null, "نصب سفارش", s.ServiceGroup, s.Unit, VatExempt: true), default));
        await Stock(StockDocType.Opening, warehouse, null, "1419/01/01", new StockLineRequest(item, 100, EnteredPrice: 10));

        await Assert.ThrowsAsync<DomainException>(() => db.Run<SalesOrderService, long>(x => x.CreateAsync(Order(ali, null, new SalesOrderLineRequest(null, item, 1, 1)), default))); // کالا انبار می‌خواهد
        var order = await db.Run<SalesOrderService, long>(x => x.CreateAsync(Order(ali, warehouse, new SalesOrderLineRequest(null, item, 60, 1000, 6000, Pack: new PackInput(s.Carton, 5)), new SalesOrderLineRequest(null, service, 2, 500)), default));
        var dto = await db.Run<SalesOrderService, SalesOrderDto>(x => x.GetAsync(order, default));
        Assert.Equal((55000m, OrderProgress.None), (dto.Total, dto.Progress));
        var (goods, install) = (dto.Lines[0], dto.Lines[1]);
        Assert.Equal(40m, await Available(item, warehouse));
        Assert.Equal((60m, 40m), (await db.Run<StockReportService, List<StockBalanceDto>>(x => x.BalancesAsync(warehouse, null, null, false, default))).Select(b => (b.Reserved, b.Available)).Single());

        // کالای رزروشده: بی‌مجوز ممنوع، با مجوز پرسیده می‌شود، تا ۴۰ آزاد
        StockLineRequest Take(decimal q, long? ol = null) => new(item, q, OrderLineId: ol);
        var free = await Stock(StockDocType.SalesIssue, warehouse, sara, "1419/02/02", Take(40));
        await db.Run<StockDocService>(x => x.DeleteAsync(free, default));
        var reserved = new SaveStockDocRequest(StockDocType.SalesIssue, "1419/02/02", warehouse, sara, null, [Take(41)]);
        using (TestAccess.As(new Restricted(9, InventoryPermissions.IssueCreate, InventoryPermissions.IssueView)))
            Assert.Contains("رزرو", (await Assert.ThrowsAsync<DomainException>(() => db.Run<StockDocService, long>(x => x.CreateAsync(reserved, default)))).Message);
        await Assert.ThrowsAsync<ConfirmationRequiredException>(() => Ask<StockDocService, long>(x => x.CreateAsync(reserved, default)));

        // تحویل: مشتری دیگر نه؛ دو نوبت، دومی بیش از مانده با تأیید
        await Assert.ThrowsAsync<DomainException>(() => Stock(StockDocType.SalesIssue, warehouse, sara, "1419/02/03", Take(10, goods.Id)));
        var open = await db.Run<StockDocService, List<OpenOrderLineDto>>(x => x.OpenOrderLinesAsync(StockDocType.SalesIssue, ali, null, default));
        Assert.Equal((goods.Id, 60m), open.Select(o => (o.LineId, o.Remaining)).Single());
        var first = await Stock(StockDocType.SalesIssue, warehouse, ali, "1419/02/03", Take(20, goods.Id));
        Assert.Equal(40m, await Available(item, warehouse)); // ۸۰ موجودی − ۴۰ رزرو
        var over = await Assert.ThrowsAsync<ConfirmationRequiredException>(() => Ask<StockDocService, long>(x => x.CreateAsync(new(StockDocType.SalesIssue, "1419/02/04", warehouse, ali, null, [Take(45, goods.Id)]), default)));
        Assert.Contains("بیشتر از سفارش", over.Message);

        dto = await db.Run<SalesOrderService, SalesOrderDto>(x => x.GetAsync(order, default));
        Assert.Equal((OrderProgress.Partial, 20m, 40m), (dto.Progress, dto.Lines[0].Done, dto.Lines[0].Remaining));
        Assert.Equal(first, Assert.Single(dto.Issues).Id);
        // ردیف تحویل‌شده کمتر از تحویل‌شده یا حذف نمی‌شود؛ بیشتر می‌شود
        SaveSalesOrderRequest Edit(params SalesOrderLineRequest[] lines) => Order(ali, warehouse, lines);
        foreach (var bad in new[] { Edit(new SalesOrderLineRequest(goods.Id, item, 19, 1000)), Edit(new SalesOrderLineRequest(install.Id, service, 2, 500)), Edit(new SalesOrderLineRequest(goods.Id, item, 60, 1000)) with { CustomerId = sara } })
            await Assert.ThrowsAsync<DomainException>(() => db.Run<SalesOrderService>(x => x.UpdateAsync(order, bad, default)));
        await db.Run<SalesOrderService>(x => x.UpdateAsync(order, Edit(new SalesOrderLineRequest(goods.Id, item, 50, 1000, 5000), new SalesOrderLineRequest(install.Id, service, 2, 500)), default));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<SalesOrderService>(x => x.DeleteAsync(order, default)));

        // فاکتور: فی و تخفیف سفارش به نسبت؛ خدمت از خود سفارش و نه بیشتر از مانده
        var pending = (await db.Run<SalesInvoiceService, List<PendingStockLineDto>>(x => x.PendingIssuesAsync(ali, null, default))).Single();
        Assert.Equal((1000m, 2000m, order), (pending.Price!.Value, pending.Discount, pending.OrderId!.Value));
        SaveSalesInvoiceRequest Invoice(decimal services) => new("1419/02/05", ali, TaxInvoiceType.WithBuyer, SettlementMethod.Credit, null, null, null,
            [new SalesLineRequest(item, 20, 1000, 2000, IssueLineId: pending.LineId), new SalesLineRequest(service, services, 500, OrderLineId: install.Id)]);
        await Assert.ThrowsAsync<DomainException>(() => db.Run<SalesInvoiceService, long>(x => x.CreateAsync(Invoice(3), default)));
        var invoice = await db.Run<SalesInvoiceService, long>(x => x.CreateAsync(Invoice(2), default));
        await db.Run<SalesInvoiceService>(x => x.UpdateAsync(invoice, Invoice(2), default)); // ردیف‌های خودش مانده را پر نمی‌کند
        Assert.All((await db.Run<SalesInvoiceService, SalesInvoiceDto>(x => x.GetAsync(invoice, default))).Lines, l => Assert.Equal(order, l.OrderId));

        // پیش‌بینی نقدینگی فقط باقی فاکتورنشده را می‌بیند: ۳۰ از ۵۰ کالا؛ تحویل بی‌فاکتور هم هنوز باقی است
        async Task<decimal> Forecast(ForecastKind kind, long id) => (await db.Run<ITreasuryDbContext, List<ForecastOrderRef>>(x => x.ForecastOrders.Where(o => o.Kind == (byte)kind && o.Id == id).ToListAsync())).Sum(o => o.Amount);
        Assert.Equal(27000m, await Forecast(ForecastKind.SalesOrder, order));

        // بستن: رزرو آزاد، تحویل تازه ممنوع، دوباره باز
        await db.Run<SalesOrderService>(x => x.CloseAsync(order, "انصراف مشتری", default));
        Assert.Equal(0m, await Forecast(ForecastKind.SalesOrder, order));
        Assert.Equal(80m, await Available(item, warehouse));
        await Assert.ThrowsAsync<DomainException>(() => Stock(StockDocType.SalesIssue, warehouse, ali, "1419/02/06", Take(5, goods.Id)));
        Assert.Equal(OrderProgress.Closed, (await db.Run<SalesOrderService, SalesOrderDto>(x => x.GetAsync(order, default))).Progress);
        await db.Run<SalesOrderService>(x => x.ReopenAsync(order, default));
        await Stock(StockDocType.SalesIssue, warehouse, ali, "1419/02/06", Take(30, goods.Id));
        Assert.Equal(27000m, await Forecast(ForecastKind.SalesOrder, order));
        var list = (await db.Run<SalesOrderService, List<SalesOrderListItemDto>>(x => x.ListAsync(null, "1419/01/01", null, false, default))).Single(o => o.Id == order);
        Assert.Equal((OrderProgress.Done, 100m, false), (list.Progress, list.Percent, list.Late));
        Assert.DoesNotContain(await db.Run<SalesOrderService, List<SalesOrderListItemDto>>(x => x.ListAsync(null, null, null, true, default)), o => o.Id == order);

        await using var c = new SqlConnection(SqlFixture.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new SqlCommand($"UPDATE d SET PartyId = {sara} FROM inv.StockDocs d WHERE d.Id = {first}; UPDATE inv.StockDocLines SET SalesOrderLineId = {goods.Id} WHERE DocId = {first}", c);
        Assert.Equal(50520, (await Assert.ThrowsAsync<SqlException>(() => cmd.ExecuteNonQueryAsync())).Number);
        await using var undo = new SqlCommand($"UPDATE inv.StockDocs SET PartyId = {ali} WHERE Id = {first}", c);
        await undo.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Quote_becomes_one_order_and_credit_counts_the_order()
    {
        if (!db.Enabled) return;
        var (item, warehouse, customer) = (await Item("پیش‌فاکتور سفارش"), await Warehouse(), await Person("اعتبار سفارش", RoleCodes.Customer));
        var request = new SaveQuoteRequest("1419/03/01", null, customer, null, null, [new SalesLineRequest(item, 2, 100)]);
        var quote = await db.Run<QuoteService, long>(s => s.CreateAsync(request, default));
        var order = Order(customer, warehouse, new SalesOrderLineRequest(null, item, 2, 100)) with { Date = "1419/03/02", DeliveryDate = null, QuoteId = quote };
        var id = await db.Run<SalesOrderService, long>(s => s.CreateAsync(order, default));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<SalesOrderService, long>(s => s.CreateAsync(order, default)));
        Assert.Equal(id, (await db.Run<QuoteService, QuoteDto>(s => s.GetAsync(quote, default))).Order!.Id);
        await Assert.ThrowsAsync<DomainException>(() => db.Run<QuoteService>(s => s.UpdateAsync(quote, request, default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<QuoteService>(s => s.DeleteAsync(quote, default)));
        await db.Run<SalesOrderService>(s => s.DeleteAsync(id, default));
        await db.Run<QuoteService>(s => s.DeleteAsync(quote, default));

        await db.Run<CustomerTermsService>(s => s.SaveAsync(customer, new SaveCustomerTermsRequest(1000, CreditPolicy.Block, 30, null, null), default));
        var big = order with { QuoteId = null, Lines = [new SalesOrderLineRequest(null, item, 11, 100)] };
        Assert.Contains("سفارش", (await Assert.ThrowsAsync<DomainException>(() => Ask<SalesOrderService, long>(s => s.CreateAsync(big, default)))).Message);
        using (TestAccess.As(new Restricted(8, SalesPermissions.OrderCreate).Limit(ScopeKind.Warehouse, warehouse + 1000)))
            await Assert.ThrowsAsync<ForbiddenException>(() => db.Run<SalesOrderService, long>(s => s.CreateAsync(big, default)));
    }

    [Fact]
    public async Task Request_inquiry_order_receipt_and_invoice_follow_each_other()
    {
        if (!db.Enabled) return;
        var s = await SeedAsync();
        var (a, b, warehouse) = (await Item("خرید الف"), await Item("خرید ب"), await Warehouse());
        var (x1, x2) = (await Person("فروشنده الف", RoleCodes.Supplier), await Person("فروشنده ب", RoleCodes.Supplier));
        var request = await db.Run<PurchaseRequestService, long>(x => x.CreateAsync(new("1419/04/01", null, null, "1419/04/20", "خرید فصل", [new(null, a, 24, Pack: new PackInput(s.Carton, 2)), new(null, b, 10)]), default));
        var lines = await db.Run<PurchaseRequestService, List<OpenRequestLineDto>>(x => x.OpenLinesAsync(request, default));
        Assert.Equal([24m, 10m], lines.Select(l => l.Remaining));

        SaveInquiryRequest Inquiry(int? first, int? second) => new("1419/04/02", "1419/04/05", null, [new(a, 24, lines[0].LineId, first), new(b, 10, lines[1].LineId, second)],
            [new(x1, 7, "نقد", null, [100, null]), new(x2, 3, null, null, [110, 50])]);
        Assert.Contains("قیمت نداده", (await Assert.ThrowsAsync<DomainException>(() => db.Run<PurchaseInquiryService, long>(x => x.CreateAsync(Inquiry(x1, x1), default)))).Message);
        var inquiry = await db.Run<PurchaseInquiryService, long>(x => x.CreateAsync(Inquiry(null, null), default));
        await db.Run<PurchaseInquiryService>(x => x.UpdateAsync(inquiry, Inquiry(x1, x2), default));
        var q = await db.Run<PurchaseInquiryService, InquiryDto>(x => x.GetAsync(inquiry, default));
        Assert.Equal([110m, 50m], q.Offers[1].Prices);
        Assert.Equal([x1, x2], q.Lines.Select(l => l.WinnerId!.Value));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<PurchaseRequestService>(x => x.DeleteAsync(request, default)));

        SavePurchaseOrderRequest Buy(int supplier, int item, decimal quantity, decimal price, long? line) => new("1419/04/06", "1419/04/15", supplier, warehouse, inquiry, "PF-1", null, null, [new(null, item, quantity, price, 100, RequestLineId: line)]);
        var order = await db.Run<PurchaseOrderService, long>(x => x.CreateAsync(Buy(x1, a, 24, 100, lines[0].LineId), default));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<PurchaseOrderService, long>(x => x.CreateAsync(Buy(x1, a, 24, 100, null), default))); // هر فروشنده یک سفارش از استعلام
        await Assert.ThrowsAsync<DomainException>(() => db.Run<PurchaseOrderService, long>(x => x.CreateAsync(Buy(x2, a, 1, 1, lines[1].LineId), default))); // کالای درخواست دیگری
        await Assert.ThrowsAsync<DomainException>(() => db.Run<PurchaseInquiryService>(x => x.UpdateAsync(inquiry, Inquiry(x1, x2), default)));
        var r = await db.Run<PurchaseRequestService, PurchaseRequestDto>(x => x.GetAsync(request, default));
        Assert.Equal((OrderProgress.Partial, 24m, 0m, 10m), (r.Progress, r.Lines[0].Ordered, r.Lines[0].Remaining, r.Lines[1].Remaining));
        Assert.Equal((1, 1), (r.Inquiries.Count, r.Orders.Count));

        var line = (await db.Run<PurchaseOrderService, PurchaseOrderDto>(x => x.GetAsync(order, default))).Lines.Single();
        Assert.Equal(24m, (await db.Run<SupplyService, Dictionary<int, AvailabilityDto>>(x => x.AvailabilityAsync([a], warehouse, null, default)))[a].OnOrder);
        await Assert.ThrowsAsync<DomainException>(() => Stock(StockDocType.PurchaseReceipt, warehouse, x2, "1419/04/10", new StockLineRequest(a, 6, OrderLineId: line.Id)));
        var receipt = await Stock(StockDocType.PurchaseReceipt, warehouse, x1, "1419/04/10", new StockLineRequest(a, 6, OrderLineId: line.Id));
        var pending = (await db.Run<PurchaseInvoiceService, List<PendingStockLineDto>>(x => x.PendingReceiptsAsync(x1, null, default))).Single();
        Assert.Equal((100m, 25m, order), (pending.Price!.Value, pending.Discount, pending.OrderId!.Value));
        var invoice = await db.Run<PurchaseInvoiceService, long>(x => x.CreateAsync(new("1419/04/11", x1, PayableKind.Trade, null, null, null, null, [new PurchaseLineRequest(a, 6, 100, 25, ReceiptLineId: pending.LineId)]), default));
        Assert.Equal(order, (await db.Run<PurchaseInvoiceService, PurchaseInvoiceDto>(x => x.GetAsync(invoice, default))).Lines.Single().OrderId);
        var po = await db.Run<PurchaseOrderService, PurchaseOrderDto>(x => x.GetAsync(order, default));
        Assert.Equal((OrderProgress.Partial, 18m, receipt, invoice), (po.Progress, po.Lines[0].Remaining, po.Receipts.Single().Id, po.Invoices.Single().Id));
        Assert.Equal((100m, x1), (await db.Run<PurchaseRequestService, Dictionary<int, LastPurchaseDto>>(x => x.LastPurchasesAsync([a, b], null, default))).Values.Select(l => (l.UnitPrice, l.SupplierId)).Single());

        Assert.Equal(1725m, (await db.Run<ITreasuryDbContext, List<ForecastOrderRef>>(x => x.ForecastOrders.Where(o => o.Kind == (byte)ForecastKind.PurchaseOrder && o.Id == order).ToListAsync())).Single().Amount); // ۲۳۰۰ × ۱۸ ÷ ۲۴

        // بستن سفارش نیمه‌کاره: درخواست فقط به اندازه رسیده پر شده است
        await db.Run<PurchaseOrderService>(x => x.CloseAsync(order, null, default));
        Assert.Equal([18m, 10m], (await db.Run<PurchaseRequestService, List<OpenRequestLineDto>>(x => x.OpenLinesAsync(request, default))).Select(l => l.Remaining));
        Assert.Contains((await db.Run<PurchaseOrderService, List<PurchaseOrderListItemDto>>(x => x.ListAsync("PF-1", null, null, false, default))), o => o.Id == order && o.Progress == OrderProgress.Closed);
    }

    [Fact]
    public async Task Suggestion_covers_orders_and_reorder_point_minus_what_is_coming()
    {
        if (!db.Enabled) return;
        var (item, warehouse) = (await Item("پیشنهاد خرید", 20), await Warehouse());
        var (customer, supplier) = (await Person("پیشنهاد مشتری", RoleCodes.Customer), await Person("پیشنهاد فروشنده", RoleCodes.Supplier));
        async Task<PurchaseSuggestionDto?> Suggest() => (await db.Run<PurchaseRequestService, List<PurchaseSuggestionDto>>(x => x.SuggestionsAsync(default))).SingleOrDefault(x => x.ItemId == item);
        Assert.Equal(20m, (await Suggest())!.Suggested);
        await Stock(StockDocType.Opening, warehouse, null, "1419/01/01", new StockLineRequest(item, 30, EnteredPrice: 10));
        Assert.Null(await Suggest());
        await db.Run<SalesOrderService, long>(x => x.CreateAsync(Order(customer, warehouse, new SalesOrderLineRequest(null, item, 50, 1)) with { Reserve = false }, default));
        Assert.Equal((50m, 40m), ((await Suggest())!.Demand, (await Suggest())!.Suggested)); // ۵۰ + ۲۰ − ۳۰
        var request = await db.Run<PurchaseRequestService, long>(x => x.CreateAsync(new("1419/02/02", null, null, null, null, [new(null, item, 25)]), default));
        Assert.Equal(15m, (await Suggest())!.Suggested);
        var line = (await db.Run<PurchaseRequestService, PurchaseRequestDto>(x => x.GetAsync(request, default))).Lines[0].Id;
        await db.Run<PurchaseOrderService, long>(x => x.CreateAsync(new("1419/02/03", null, supplier, warehouse, null, null, null, null, [new(null, item, 40, 10, RequestLineId: line)]), default));
        Assert.Null(await Suggest()); // ۴۰ در راه؛ درخواست پر شده و دو بار حساب نمی‌شود
        using (TestAccess.As(new Restricted(8, PurchasePermissions.RequestCreate).Limit(ScopeKind.Warehouse, warehouse)))
            await Assert.ThrowsAsync<DomainException>(Suggest);
    }

    [Fact]
    public async Task Process_gate_holds_delivery_until_the_order_is_approved()
    {
        if (!db.Enabled) return;
        var (item, warehouse, customer) = (await Item("تأیید سفارش"), await Warehouse(), await Person("تأیید", RoleCodes.Customer));
        await Stock(StockDocType.Opening, warehouse, null, "1419/01/01", new StockLineRequest(item, 10, EnteredPrice: 10));
        // همه فرم‌های تازه با SQL خودشان خوانده می‌شوند
        foreach (var entity in new[] { "SalesOrder", "PurchaseRequest", "PurchaseInquiry", "PurchaseOrder" }) Assert.NotNull(BuiltInSubject.Find(entity)!.Gate);
        var p = new ProcessDefinition { Start = StartMode.OnCreate, Gate = true };
        var task = p.Add(NodeKind.Task, "تأیید سفارش", x => x.Assignee = new AssigneeRule { Kind = AssigneeKind.User, Refs = [new AssigneeRef(5, "کاربر ۵")] });
        p.Owners.Add(new AssigneeRef(1, "کاربر یک"));
        var (yes, no) = (p.Add(NodeKind.End, "تأیید شد"), p.Add(NodeKind.End, "رد شد", x => x.Result = OutcomeStyle.Reject));
        ProcessDefinition.Outcome(task, "تأیید", OutcomeStyle.Approve, yes.Key);
        ProcessDefinition.Outcome(task, "رد", OutcomeStyle.Reject, no.Key);
        var process = await db.Run<ProcessDesignService, int>(x => x.CreateAsync("تأیید سفارش فروش تست", "SalesOrder", null, null, default));
        await db.Run<ProcessDesignService>(x => x.SaveDraftAsync(process, new SaveProcessDraftRequest("تأیید سفارش فروش تست", null, p), default));
        await db.Run<ProcessDesignService, int>(x => x.PublishAsync(process, default));
        try
        {
            var order = await db.Run<SalesOrderService, long>(x => x.CreateAsync(Order(customer, warehouse, new SalesOrderLineRequest(null, item, 5, 1)), default));
            var line = (await db.Run<SalesOrderService, SalesOrderDto>(x => x.GetAsync(order, default))).Lines[0].Id;
            Assert.Contains("تأیید نشده", (await Assert.ThrowsAsync<DomainException>(() => Stock(StockDocType.SalesIssue, warehouse, customer, "1419/02/02", new StockLineRequest(item, 5, OrderLineId: line)))).Message);
        }
        finally { await db.Run<ProcessDesignService>(x => x.SetActiveAsync(process, false, default)); }
    }
}
