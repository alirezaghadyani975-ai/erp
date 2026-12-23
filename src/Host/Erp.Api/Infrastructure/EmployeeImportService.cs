using Erp.BaseData.Application.Persons;
using Erp.BaseData.Contracts;
using Erp.BaseData.Domain.Persons;
using Erp.BaseData.Infrastructure.Persistence;
using Erp.Personnel.Application;
using Erp.Personnel.Infrastructure;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Validation;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Infrastructure;

/// <param name="Employee">پرونده؛ PersonId را خود سرویس پر می‌کند.</param>
public sealed record EmployeeImportRow(string NationalId, string? FirstName, string? LastName, string? FatherName, string? Mobile, SaveEmployeeRequest Employee);

/// <summary>
/// ورود گروهی کارکنان از اکسل: شخص (با کد ملی پیدا یا ساخته می‌شود و نقش کارمند می‌گیرد) و پرونده پرسنلی، همه در یک تراکنش.
/// بررسی همان ثبت واقعی است که در پایان برگردانده می‌شود، پس همه قواعد دو فرم (شخص و پرونده) را دارد. در Host است چون دو ماژول را با هم صدا می‌زند.
/// </summary>
public sealed class EmployeeImportService(PersonService persons, EmployeeService employees, BaseDataDbContext baseData, PersonnelDbContext personnel, IUnitOfWork uow)
{
    /// <returns>خطای هر سطر به ترتیب (null = بی‌خطا)؛ با commit فقط اگر هیچ سطری خطا ندارد ثبت می‌شود.</returns>
    public async Task<List<string?>> ImportAsync(List<EmployeeImportRow> rows, bool commit, CancellationToken ct)
    {
        var role = (await persons.GetRoleTypesAsync(false, ct)).Single(r => r.Code == RoleCodes.Employee).Id;
        var errors = new List<string?>(rows.Count);
        var seen = new HashSet<string>();
        await using var tx = await uow.BeginAsync(ct);
        foreach (var row in rows)
        {
            try
            {
                var nid = IranianIds.Digits(row.NationalId) ?? "";
                if (!seen.Add(nid)) throw new DomainException($"کد ملی {nid} در همین فایل تکراری است.");
                await employees.CreateAsync(row.Employee with { PersonId = await PersonAsync(row, nid, role, ct) }, ct);
                errors.Add(null);
            }
            catch (Exception ex) when (ex is DomainException or FormatException)
            {
                errors.Add(ex.Message);
                // تغییر ذخیره‌نشده سطر خطادار نباید با سطر بعدی ذخیره شود
                baseData.ChangeTracker.Clear();
                personnel.ChangeTracker.Clear();
            }
        }
        if (commit && errors.All(e => e is null)) await tx.CommitAsync(ct);
        return errors;
    }

    private async Task<int> PersonAsync(EmployeeImportRow r, string nationalId, short role, CancellationToken ct)
    {
        var id = await baseData.Set<Person>().Where(p => p.Kind == PersonKind.Natural && p.NationalId == nationalId).Select(p => (int?)p.Id).FirstOrDefaultAsync(ct);
        if (id is null)
            return await persons.CreateAsync(new SavePersonRequest
            {
                Kind = PersonKind.Natural, FirstName = r.FirstName, LastName = r.LastName, FatherName = r.FatherName, NationalId = nationalId, Mobile = r.Mobile, RoleIds = [role]
            }, ct);
        var existing = await persons.GetAsync(id.Value, ct);
        if (existing.RoleIds.Contains(role)) return id.Value;
        existing.RoleIds.Add(role);
        await persons.UpdateAsync(id.Value, existing, ct);
        return id.Value;
    }
}
