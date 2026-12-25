using Erp.Inventory.Contracts;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.Inventory.Domain;

/// <summary>
/// گروه کالا (inv.ItemGroups): معین‌های فروش، برگشت از فروش و خرید/موجودی کالاهای گروه را تعیین می‌کند.
/// گروه خدمات معین خرید ندارد (خرید خدمت با شناسایی هزینه ثبت می‌شود).
/// </summary>
public class ItemGroup : AggregateRoot<int>
{
    private ItemGroup() { } // EF

    public ItemGroup(string title, ItemKind kind, int salesAccountId, int salesReturnAccountId, int? purchaseAccountId, int? parentId,
        int? costAccountId = null) =>
        Update(title, kind, salesAccountId, salesReturnAccountId, purchaseAccountId, parentId, costAccountId);

    public int? ParentId { get; private set; }
    public string Title { get; private set; } = null!;
    public ItemKind Kind { get; private set; }
    public int SalesAccountId { get; private set; }
    public int SalesReturnAccountId { get; private set; }
    public int? PurchaseAccountId { get; private set; }
    /// <summary>معین بهای تمام‌شده کالای فروش‌رفته (فقط گروه کالا).</summary>
    public int? CostAccountId { get; private set; }
    public bool IsActive { get; private set; } = true;

    public void Update(string title, ItemKind kind, int salesAccountId, int salesReturnAccountId, int? purchaseAccountId, int? parentId,
        int? costAccountId = null)
    {
        Title = Texts.Required(title, "عنوان گروه کالا", 100);
        if (!Enum.IsDefined(kind)) throw new DomainException("نوع گروه (کالا یا خدمت) معتبر نیست.");
        if (salesAccountId <= 0) throw new DomainException("معین فروش گروه الزامی است.");
        if (salesReturnAccountId <= 0) throw new DomainException("معین برگشت از فروش گروه الزامی است.");
        if (kind == ItemKind.Goods && purchaseAccountId is not > 0)
            throw new DomainException("معین خرید (موجودی) برای گروه کالا الزامی است.");
        if (kind == ItemKind.Goods && costAccountId is not > 0)
            throw new DomainException("معین بهای تمام‌شده برای گروه کالا الزامی است.");
        if (parentId is { } p && p == Id && Id != 0) throw new DomainException("گروه نمی‌تواند زیرگروه خودش باشد.");

        Kind = kind;
        SalesAccountId = salesAccountId;
        SalesReturnAccountId = salesReturnAccountId;
        PurchaseAccountId = kind == ItemKind.Goods ? purchaseAccountId : null;
        CostAccountId = kind == ItemKind.Goods ? costAccountId : null;
        ParentId = parentId;
    }

    public void Activate() => IsActive = true;
    public void Deactivate() => IsActive = false;
}

/// <summary>
/// کالا یا خدمت (inv.Items). نوعش همان نوع گروه است و معین‌ها از گروه می‌آیند.
/// شناسه کالا/خدمت سامانه مودیان ۱۳ رقم است و برای ارسال صورتحساب فروش لازم می‌شود.
/// </summary>
public class Item : AggregateRoot<int>
{
    private readonly List<ItemPack> _packs = [];

    private Item() { } // EF

    public Item(string code, string title, ItemGroup group, short unitId, string? taxItemId, bool vatExempt, string? barcode,
        decimal? salesPrice, string? notes, DateTime nowUtc, byte? categoryId = null, decimal? minStock = null, int? assetTypeId = null)
    {
        CreatedAt = nowUtc;
        Update(code, title, group, unitId, taxItemId, vatExempt, barcode, salesPrice, notes, categoryId, minStock, assetTypeId);
    }

    public string Code { get; private set; } = null!;
    public string Title { get; private set; } = null!;
    public ItemKind Kind { get; private set; }
    public int GroupId { get; private set; }
    /// <summary>نوع کالا (inv.ItemCategories): برای کالا اجباری، برای خدمت خالی؛ معین موجودی و قاعده‌های خرید/فروش/تولید از آن.</summary>
    public byte? CategoryId { get; private set; }
    /// <summary>نوع دارایی (ast.AssetGroups) فقط برای «دارایی ثابت»؛ معین خرید و کارت اموالش از آن می‌آید.</summary>
    public int? AssetTypeId { get; private set; }
    public short UnitId { get; private set; }
    public string? TaxItemId { get; private set; }
    public bool VatExempt { get; private set; }
    public string? Barcode { get; private set; }
    public decimal? SalesPrice { get; private set; }
    /// <summary>نقطه سفارش: کمترین موجودی مجاز (جمع انبارها)؛ خالی = کنترل نمی‌شود. فقط کالا.</summary>
    public decimal? MinStock { get; private set; }
    public bool IsActive { get; private set; } = true;
    public string? Notes { get; private set; }
    public DateTime CreatedAt { get; private set; }

    /// <summary>رهگیری سری ساخت؛ روشن کردنش برای کالای دارای گردش، موجودی قبلی را در یک سری «پیش از رهگیری» می‌گذارد (ItemService).</summary>
    public LotTracking LotTracking { get; private set; }
    /// <summary>عمر مفید (روز): انقضای پیشنهادی = تاریخ تولید + همین.</summary>
    public int? ShelfLifeDays { get; private set; }
    /// <summary>چند روز مانده به انقضا یادآوری شود؛ خالی = <see cref="DefaultAlertDays"/>.</summary>
    public int? ExpiryAlertDays { get; private set; }
    /// <summary>سری تازه رسید خرید و تولید در قرنطینه می‌ماند تا آزاد شود.</summary>
    public bool LotQuarantine { get; private set; }

    public const int DefaultAlertDays = 30;

    /// <summary>برنامه‌ریزی مواد: روز کاری از سفارش (یا شروع تولید) تا رسیدن.</summary>
    public int? LeadTimeDays { get; private set; }
    /// <summary>کمترین مقدار یک سفارش یا دستور تولید.</summary>
    public decimal? MinOrderQuantity { get; private set; }
    /// <summary>مضرب سفارش (مثلاً فقط ۲۵ تایی).</summary>
    public decimal? OrderMultiple { get; private set; }

    public void SetPlanning(int? leadTimeDays, decimal? minOrder, decimal? multiple)
    {
        if (Kind != ItemKind.Goods) (leadTimeDays, minOrder, multiple) = (null, null, null);
        if (leadTimeDays is < 0 or > 730) throw new DomainException("مدت تأمین باید بین صفر تا ۷۳۰ روز کاری باشد.");
        if (minOrder is <= 0 || multiple is <= 0) throw new DomainException("کمترین مقدار و مضرب سفارش باید بزرگتر از صفر باشد.");
        (LeadTimeDays, MinOrderQuantity, OrderMultiple) = (leadTimeDays, minOrder is { } m ? Math.Round(m, 6) : null, multiple is { } x ? Math.Round(x, 6) : null);
    }

    public void SetLots(LotTracking tracking, int? shelfLifeDays, int? expiryAlertDays, bool quarantine)
    {
        if (!Enum.IsDefined(tracking)) throw new DomainException("نوع رهگیری سری معتبر نیست.");
        if (tracking != LotTracking.None)
        {
            if (Kind != ItemKind.Goods) throw new DomainException("خدمت سری ساخت ندارد.");
            if (CategoryId is ItemCategory.Scrap or ItemCategory.FixedAsset) throw new DomainException("ضایعات و دارایی ثابت سری ساخت ندارند.");
        }
        if (shelfLifeDays is < 1 or > 36500) throw new DomainException("عمر مفید باید بین ۱ تا ۳۶۵۰۰ روز باشد.");
        if (expiryAlertDays is < 1 or > 3650) throw new DomainException("مهلت یادآوری انقضا باید بین ۱ تا ۳۶۵۰ روز باشد.");
        LotTracking = tracking;
        (ShelfLifeDays, ExpiryAlertDays) = tracking == LotTracking.LotExpiry ? (shelfLifeDays, expiryAlertDays) : (null, null);
        LotQuarantine = tracking != LotTracking.None && quarantine;
    }

    /// <summary>واحدهای فرعی (کارتن، بسته، ...) با ضریب به واحد اصلی.</summary>
    public IReadOnlyList<ItemPack> Packs => _packs.AsReadOnly();

    /// <summary>ضریب تازه روی فرم‌های ثبت‌شده اثر ندارد؛ مقدار آن‌ها به واحد اصلی ذخیره شده است.</summary>
    public void SetPacks(IReadOnlyCollection<(short UnitId, decimal Factor)> packs)
    {
        if (packs.Count > 5) throw new DomainException("هر کالا حداکثر ۵ واحد فرعی دارد.");
        if (packs.Any(p => p.UnitId <= 0)) throw new DomainException("واحد فرعی انتخاب نشده است.");
        if (packs.Any(p => p.UnitId == UnitId)) throw new DomainException("واحد فرعی نباید همان واحد اصلی کالا باشد.");
        if (packs.GroupBy(p => p.UnitId).Any(g => g.Count() > 1)) throw new DomainException("یک واحد فرعی دو بار آمده است.");
        if (packs.Any(p => Math.Round(p.Factor, 6) <= 0)) throw new DomainException("ضریب واحد فرعی باید بزرگتر از صفر باشد.");
        _packs.RemoveAll(x => packs.All(p => p.UnitId != x.UnitId));
        foreach (var (unit, factor) in packs)
            if (_packs.FirstOrDefault(x => x.UnitId == unit) is { } existing) existing.SetFactor(factor);
            else _packs.Add(new ItemPack(unit, factor));
    }

    public void Update(string code, string title, ItemGroup group, short unitId, string? taxItemId, bool vatExempt, string? barcode,
        decimal? salesPrice, string? notes, byte? categoryId = null, decimal? minStock = null, int? assetTypeId = null)
    {
        if (group.Kind == ItemKind.Goods && categoryId is null) throw new DomainException("نوع کالا (مواد، نیم‌ساخته، محصول، ...) الزامی است.");
        Code = Texts.Required(code, "کد کالا", 30);
        Title = Texts.Required(title, "عنوان کالا", 200);
        if (unitId <= 0) throw new DomainException("واحد سنجش الزامی است.");
        if (salesPrice is < 0) throw new DomainException("قیمت فروش نمی‌تواند منفی باشد.");
        if (minStock is < 0) throw new DomainException("نقطه سفارش نمی‌تواند منفی باشد.");

        var tax = PersianText.NormalizeOrNull(taxItemId)?.Replace(" ", "");
        if (tax is not null && (tax.Length != 13 || !tax.All(char.IsAsciiDigit)))
            throw new DomainException("شناسه کالا/خدمت سامانه مودیان باید ۱۳ رقم باشد.");

        GroupId = group.Id;
        Kind = group.Kind;
        CategoryId = group.Kind == ItemKind.Goods ? categoryId : null;
        if (CategoryId == ItemCategory.FixedAsset && assetTypeId is not > 0) throw new DomainException("برای کالای «دارایی ثابت»، نوع دارایی الزامی است.");
        AssetTypeId = CategoryId == ItemCategory.FixedAsset ? assetTypeId : null;
        UnitId = unitId;
        TaxItemId = tax;
        VatExempt = vatExempt;
        Barcode = PersianText.NormalizeOrNull(barcode)?.Replace(" ", "") is { } b
            ? (b.Length <= 50 ? b : throw new DomainException("بارکد حداکثر ۵۰ نویسه است."))
            : null;
        SalesPrice = salesPrice is { } p ? Math.Round(p, 4) : null;
        MinStock = group.Kind == ItemKind.Goods && minStock is > 0 and var m ? Math.Round(m, 6) : null;
        Notes = Texts.Optional(notes, "توضیحات", 500);
    }

    public void Activate() => IsActive = true;
    public void Deactivate() => IsActive = false;
}

internal static class Texts
{
    public static string Required(string? value, string label, int max)
    {
        var v = PersianText.NormalizeOrNull(value) ?? throw new DomainException($"{label} الزامی است.");
        return v.Length <= max ? v : throw new DomainException($"{label} حداکثر {max} نویسه است.");
    }

    public static string? Optional(string? value, string label, int max)
    {
        var v = PersianText.NormalizeOrNull(value);
        return v is null || v.Length <= max ? v : throw new DomainException($"{label} حداکثر {max} نویسه است.");
    }
}

/// <summary>
/// نوع کالا (inv.ItemCategories، هفت نوع ثابت): معین موجودی و قاعده‌های مجاز خرید، فروش، مصرف و تولید.
/// </summary>
public class ItemCategory
{
    public const byte Material = 1, SemiFinished = 2, Product = 3, Scrap = 4, Trading = 5, Consumable = 6, FixedAsset = 7;

    private ItemCategory() { } // EF

    public byte Id { get; private set; }
    public string Title { get; private set; } = null!;
    public int? InventoryAccountId { get; private set; }
    public bool CanPurchase { get; private set; }
    public bool CanSell { get; private set; }
    public bool CanConsume { get; private set; }
    public bool CanProductionInput { get; private set; }
    public bool CanProductionOutput { get; private set; }
    public bool IsScrap { get; private set; }
    public byte SortOrder { get; private set; }

    public void Update(int? inventoryAccountId, bool canPurchase, bool canSell, bool canConsume, bool canProductionInput, bool canProductionOutput)
    {
        if (Id == FixedAsset) throw new DomainException("قاعده‌های «دارایی ثابت» ثابت است؛ فقط خریدنی است و معینش از «انواع دارایی» می‌آید.");
        if (inventoryAccountId is null) throw new DomainException($"معین موجودی نوع «{Title}» الزامی است.");
        if (IsScrap && canProductionOutput) throw new DomainException("ضایعات به‌عنوان ردیف ضایعات تولید می‌شود، نه محصول.");
        if (canProductionInput && canProductionOutput && Id != SemiFinished)
            throw new DomainException("فقط نیم‌ساخته هم ورودی و هم خروجی تولید است.");
        (InventoryAccountId, CanPurchase, CanSell, CanConsume, CanProductionInput, CanProductionOutput) =
            (inventoryAccountId, canPurchase, canSell, canConsume, canProductionInput, canProductionOutput);
    }
}

/// <summary>واحد فرعی کالا (inv.ItemPacks): هر واحد فرعی چند واحد اصلی است.</summary>
public class ItemPack
{
    private ItemPack() { } // EF

    internal ItemPack(short unitId, decimal factor) => (UnitId, Factor) = (unitId, Math.Round(factor, 6));

    public int Id { get; private set; }
    public int ItemId { get; private set; }
    public short UnitId { get; private set; }
    public decimal Factor { get; private set; }

    internal void SetFactor(decimal factor) => Factor = Math.Round(factor, 6);
}
