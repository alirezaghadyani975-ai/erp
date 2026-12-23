using Erp.Accounting.Application.FiscalYears;
using Erp.BaseData.Application.Companies;
using Erp.BaseData.Application.Lookups;
using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.BaseData.Domain.Lookups;
using Erp.Inventory.Application;
using Erp.Inventory.Contracts;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.Accounting.Tests.Sql;

/// <summary>مشخصات شرکت و طرف حساب برای چاپ، و نقطه سفارش کالا (اسکریپت ۳۹).</summary>
[Collection(SqlCollection.Name)]
public class CompanyAndReorderTests(SqlFixture db)
{
    [Fact]
    public async Task Company_profile_is_validated_and_printed_with_party_address()
    {
        if (!db.Enabled) return;
        Assert.Equal("نام کاتالوگ", (await db.Run<CompanyProfileService, PrintParty>(s => s.SelfAsync("نام کاتالوگ", default))).Name);
        await Assert.ThrowsAsync<DomainException>(() => db.Run<CompanyProfileService>(s => s.SetLogoAsync("a.png", [1], default))); // هنوز مشخصات ندارد

        var cities = await db.Run<LookupService, List<LookupItemDto>>(s => s.GetItemsAsync(LookupCodes.City, null, true, default));
        var provinces = await db.Run<LookupService, List<LookupItemDto>>(s => s.GetItemsAsync(LookupCodes.Province, null, true, default));
        var city = cities.First(c => c.ParentId is not null && provinces.Single(p => p.Id == c.ParentId).Title != c.Title);
        var place = $"{provinces.Single(p => p.Id == city.ParentId).Title}، {city.Title}";
        var profile = new CompanyProfileDto("شركت نمونه", null, "12345678901", "۱۲۳", city.Id, "خیابان اول", "1457843993", "021-88776655", "شماره حساب ۱");
        Task Save(CompanyProfileDto p) => db.Run<CompanyProfileService>(s => s.SaveAsync(p, default));
        await Assert.ThrowsAsync<DomainException>(() => Save(profile with { NationalId = "12345678901" })); // رقم کنترل
        await Assert.ThrowsAsync<DomainException>(() => Save(profile with { CityId = provinces[0].Id }));   // استان به‌جای شهر
        await Assert.ThrowsAsync<DomainException>(() => Save(profile with { Name = " " }));
        await Save(profile);
        await Save(profile with { NationalId = "0499370899" }); // فروشنده حقیقی: کد ملی؛ بار دوم همان ردیف اصلاح می‌شود
        var self = await db.Run<CompanyProfileService, PrintParty>(s => s.SelfAsync("نام کاتالوگ", default));
        Assert.Equal(new PrintParty("شرکت نمونه", "0499370899", "12345678901", "123", $"{place}، خیابان اول", "1457843993", "02188776655"), self);

        await Assert.ThrowsAsync<DomainException>(() => db.Run<CompanyProfileService>(s => s.SetLogoAsync("logo.svg", [1], default)));
        await Assert.ThrowsAsync<DomainException>(() => db.Run<CompanyProfileService>(s => s.SetLogoAsync("logo.png", new byte[600 * 1024], default)));
        await db.Run<CompanyProfileService>(s => s.SetLogoAsync("logo.png", [1, 2], default));
        await db.Run<CompanyProfileService>(s => s.SetLogoAsync("logo.JPG", [3], default));
        Assert.True(await db.Run<CompanyProfileService, CompanyLogo?>(s => s.GetLogoAsync(default)) is { ContentType: "image/jpeg", Content: [3] });
        await db.Run<CompanyProfileService>(s => s.RemoveLogoAsync(default));
        Assert.Null(await db.Run<CompanyProfileService, CompanyLogo?>(s => s.GetLogoAsync(default)));

        var roles = await db.Run<PersonService, List<PersonRoleTypeDto>>(s => s.GetRoleTypesAsync(false, default));
        var person = await db.Run<PersonService, int>(s => s.CreateAsync(new SavePersonRequest
        {
            Kind = PersonKind.Natural, FirstName = "خریدار", LastName = "چاپ", RoleIds = [roles.Single(r => r.Code == RoleCodes.Customer).Id], Mobile = "09121234567",
        }, default));
        var party = await db.Run<CompanyProfileService, PrintParty?>(s => s.PersonAsync(person, default));
        Assert.True(party is { Name: "خریدار چاپ", Address: null, Phone: "09121234567" });

        using var _ = TestAccess.As(new Restricted(5));
        await Assert.ThrowsAsync<ForbiddenException>(() => Save(profile));
        Assert.NotNull(await db.Run<CompanyProfileService, CompanyProfileDto?>(s => s.GetAsync(default))); // خواندن آزاد است
    }

    [Fact]
    public async Task Items_at_reorder_point_are_reported_and_reminded()
    {
        if (!db.Enabled) return;
        await db.Run<FiscalYearService, short>(s => s.CreateAsync(1403, 1, default));
        var group = (await db.Run<ItemGroupService, List<ItemGroupDto>>(s => s.GetAllAsync(false, default))).First(g => g.Kind == ItemKind.Goods).Id;
        var unit = (await db.Run<ItemService, List<ItemUnitDto>>(s => s.GetUnitsAsync(default)))[0].Id;
        Task<int> Item(string title, decimal? min) => db.Run<ItemService, int>(s => s.CreateAsync(
            new SaveItemRequest(null, title, group, unit, CategoryId: Erp.Inventory.Domain.ItemCategory.Trading, MinStock: min), default));
        await Assert.ThrowsAsync<DomainException>(() => Item("منفی", -1));
        var (low, enough, unchecked_, none) = (await Item("سفارش کم", 10), await Item("سفارش کافی", 10), await Item("سفارش بی‌کنترل", 0), await Item("سفارش بی‌موجودی", 5));
        Task<int> Warehouse(string code) => db.Run<WarehouseService, int>(s => s.CreateAsync(new SaveWarehouseRequest(code, $"انبار سفارش {code}"), default));
        var (w1, w2) = (await Warehouse("RO1"), await Warehouse("RO2"));
        Task Opening(int warehouse, params (int Item, decimal Qty)[] lines) => db.Run<StockDocService, long>(s => s.CreateAsync(new SaveStockDocRequest(
            StockDocType.Opening, "1403/01/01", warehouse, null, null, lines.Select(l => new StockLineRequest(l.Item, l.Qty, EnteredPrice: 1)).ToList()), default));
        await Opening(w1, (low, 6), (enough, 6), (unchecked_, 1));
        await Opening(w2, (low, 4), (enough, 5)); // جمع انبارها: ۱۰ = نقطه سفارش، و ۱۱

        var report = await db.Run<InventoryReportService, ReportTable>(s => s.RunAsync("reorder", new InventoryReportFilter(null, null), default));
        var rows = report.Rows.Where(r => ((string)r["title"]!).Contains("سفارش")).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal((10m, 10m, 0m, 2), ((decimal)rows[0]["stock"]!, (decimal)rows[0]["min"]!, (decimal)rows[0]["short"]!, rows[0].Children!.Count));
        Assert.Equal((0m, 5m, 5m), ((decimal)rows[1]["stock"]!, (decimal)rows[1]["min"]!, (decimal)rows[1]["short"]!));

        async Task<bool> Reminded()
        {
            await using var scope = db.Services.CreateAsyncScope();
            var source = scope.ServiceProvider.GetServices<Erp.SharedKernel.Reminders.IReminderSource>().OfType<InventoryReminders>().Single();
            return (await source.GetAsync(default)).Any(r => r.Kind == "inv.reorder");
        }
        Assert.True(await Reminded());
        // کاربر محدود به یک انبار جمع موجودی شرکت را نمی‌بیند
        using var _ = TestAccess.As(new Restricted(5, InventoryPermissions.Reports).Limit(ScopeKind.Warehouse, w1));
        Assert.False(await Reminded());
        await Assert.ThrowsAsync<DomainException>(() => db.Run<InventoryReportService, ReportTable>(s => s.RunAsync("reorder", new InventoryReportFilter(null, null), default)));
    }
}
