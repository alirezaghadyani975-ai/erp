using Erp.Inventory.Domain;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;

namespace Erp.Inventory.Application;

/// <param name="Used">در کالا یا فرمی آمده است و حذف نمی‌شود.</param>
public sealed record MeasureUnitDto(short Id, string Title, bool IsActive, bool Used);

/// <summary>تعریف واحدهای سنجش؛ با مجوز تعریف کالا.</summary>
public class MeasureUnitService(IInventoryDbContext db, IAccessControl access)
{
    public async Task<List<MeasureUnitDto>> GetAllAsync(CancellationToken ct)
    {
        access.Demand(InventoryPermissions.ItemView);
        return await db.MeasureUnits.AsNoTracking().OrderBy(u => u.Title).Select(u => new MeasureUnitDto(u.Id, u.Title, u.IsActive, db.UsedUnits.Any(x => x.Id == u.Id))).ToListAsync(ct);
    }

    public async Task<short> SaveAsync(short? id, string title, bool active, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.ItemEdit);
        var unit = id is short i ? await LoadAsync(i, ct) : new MeasureUnit(title);
        unit.Update(title, active);
        if (await db.MeasureUnits.AnyAsync(u => u.Id != (id ?? 0) && u.Title == unit.Title, ct)) throw new DomainException($"واحد «{unit.Title}» قبلاً تعریف شده است.");
        if (id is null) db.Add(unit);
        await db.SaveChangesAsync(ct);
        return unit.Id;
    }

    public async Task DeleteAsync(short id, CancellationToken ct)
    {
        access.Demand(InventoryPermissions.ItemEdit);
        var unit = await LoadAsync(id, ct);
        if (await db.UsedUnits.AnyAsync(u => u.Id == id, ct)) throw new DomainException($"واحد «{unit.Title}» در کالاها یا فرم‌ها به کار رفته است و حذف نمی‌شود؛ غیرفعالش کنید.");
        db.Remove(unit);
        await db.SaveChangesAsync(ct);
    }

    private async Task<MeasureUnit> LoadAsync(short id, CancellationToken ct) => await db.MeasureUnits.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("واحد سنجش پیدا نشد.");
}
