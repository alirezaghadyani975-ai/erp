using Erp.Personnel.Contracts;
using Erp.Personnel.Domain;
using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Microsoft.EntityFrameworkCore;

namespace Erp.Personnel.Application;

/// <param name="Text">خلاصه وضعیت در آن بازه.</param>
public sealed record OrgStateDto(int Id, string FromDate, string Text);

/// <param name="StateId">وضعیتی که در تاریخ خواسته‌شده معتبر است.</param>
/// <param name="Headcount">ظرفیت پست‌های خود واحد (بدون واحدهای زیر).</param>
public sealed record OrgUnitDto(int Id, string Code, string Title, int StateId, string FromDate, string? EndDate, int? UnitTypeId, string? UnitType,
    int? ParentUnitId, int? CostCenterId, string? CostCenter, string? Notes, int? HeadPositionId, int Headcount, int Filled, List<OrgStateDto> History);

/// <param name="Substitute">اگر امروزِ چارت نیست، جانشینش.</param>
public sealed record OrgHolderDto(int AssignmentId, int EmployeeId, string PersonnelNo, string Name, AssignmentKind Kind, string StartDate, string? EndDate, string? Substitute);

/// <param name="ParentPositionId">پست بالاترِ دستی؛ خالی = طبق قاعده.</param>
/// <param name="ManagerId">پست بالاتر واقعی.</param>
public sealed record PositionDto(int Id, string Code, string Title, int StateId, string FromDate, string? EndDate, int OrgUnitId, int? JobId, string? Job,
    int? RankId, string? Rank, int? ParentPositionId, int? ManagerId, bool IsHead, int Headcount, string? Duties, List<OrgHolderDto> Holders, List<OrgStateDto> History)
{
    public int Filled => Holders.Count(h => h.Kind != AssignmentKind.Acting);
}

/// <summary>چارت در یک تاریخ: واحدها و پست‌ها با شناسه بالادست (درخت را صفحه می‌سازد).</summary>
public sealed record OrgChartDto(string Date, List<OrgUnitDto> Units, List<PositionDto> Positions);

public sealed record SaveOrgUnitRequest(string Code, string Title, string FromDate, int? UnitTypeId = null, int? ParentUnitId = null, int? CostCenterId = null,
    string? EndDate = null, string? Notes = null);

public sealed record SavePositionRequest(string Code, string Title, string FromDate, int OrgUnitId, int? JobId = null, int? RankId = null, int? ParentPositionId = null,
    bool IsHead = false, int Headcount = 1, string? EndDate = null, string? Duties = null);

/// <summary>کارمند برای انتخاب در چارت، انتصاب و جانشین (بدون اطلاعات پرونده).</summary>
public sealed record OrgEmployeeDto(int Id, string PersonnelNo, string Name, bool IsActive);

public sealed record AssignmentDto(int Id, int PositionId, string PositionCode, string Position, string Unit, int EmployeeId, string PersonnelNo, string Employee,
    AssignmentKind Kind, string StartDate, string? EndDate, string? Notes, bool IsCurrent);

public sealed record SaveAssignmentRequest(int PositionId, int EmployeeId, AssignmentKind Kind, string StartDate, string? EndDate = null, string? Notes = null);

public sealed record SubstituteDto(int Id, int EmployeeId, string Employee, int SubstituteId, string Substitute, string StartDate, string? EndDate, string? Reason, bool IsCurrent);

public sealed record SaveSubstituteRequest(int EmployeeId, int SubstituteId, string StartDate, string? EndDate = null, string? Reason = null);

/// <param name="People">تأییدکننده‌ها با نقششان؛ خالی یعنی از این پست رد می‌شود و <see cref="SkipReason"/> علتش است.</param>
public sealed record ApprovalStepDto(string Position, string Unit, List<string> People, string? SkipReason);

public sealed record EmployeeUserDto(int EmployeeId, string PersonnelNo, string Name, int UserId);

/// <summary>خواندن چارت از دیتابیس؛ ثبت‌ها با ردیابی، نمایش بدون آن.</summary>
internal static class OrgLoader
{
    public static async Task<OrgChart> LoadAsync(IPersonnelDbContext db, bool track, CancellationToken ct)
    {
        IQueryable<T> Q<T>(IQueryable<T> q) where T : class => track ? q : q.AsNoTracking();
        var people = await (from e in db.Employees join p in db.Persons on e.PersonId equals p.Id
                            select new { e.Id, p.DisplayName, e.LeaveDate, e.Status }).ToListAsync(ct);
        return new OrgChart(await Q(db.OrgUnits).Include(u => u.States).OrderBy(u => u.Code).ToListAsync(ct), await Q(db.Positions).Include(p => p.States).OrderBy(p => p.Code).ToListAsync(ct),
            await Q(db.Assignments).OrderBy(a => a.StartDate).ToListAsync(ct), await Q(db.Substitutes).ToListAsync(ct),
            people.Select(p => new OrgPerson(p.Id, p.DisplayName, p.LeaveDate, p.Status == EmployeeStatus.Suspended)));
    }

    public const string Lock = "hr:org";

    public static string? Date(DateOnly? d) => d is { } x ? PersianDate.ToPersian(x) : null;

    public static DateOnly? ParseOptional(string? value) => string.IsNullOrWhiteSpace(value) ? null : PersianDate.Parse(value);

    public static DateOnly Today(this TimeProvider clock) => DateOnly.FromDateTime(PersianDate.ToIranTime(clock.GetUtcNow().UtcDateTime));
}

/// <summary>
/// ساختار چارت سازمانی: واحدها و پست‌ها. هر تغییر یا «اصلاح» همان وضعیت است یا «تغییر از یک تاریخ» که چارت پیش از آن را نگه می‌دارد.
/// بعد از هر تغییر کل چارت در همه تاریخ‌ها کنترل می‌شود (حلقه، دو رئیس، واحد غیرفعال، ظرفیت).
/// </summary>
public class OrgService(IPersonnelDbContext db, IAccessControl access, IUnitOfWork uow, TimeProvider clock)
{
    public async Task<OrgChartDto> GetAsync(string? date, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgView);
        var on = OrgLoader.ParseOptional(date) ?? clock.Today();
        var chart = await OrgLoader.LoadAsync(db, false, ct);
        var day = chart.At(on);
        var jobs = await db.Jobs.ToDictionaryAsync(j => j.Id, j => j.Title, ct);
        var lookups = await db.OrgLookups.ToDictionaryAsync(l => l.Id, l => l.Title, ct);
        var centers = await db.Centers.ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var numbers = await db.Employees.ToDictionaryAsync(e => e.Id, e => e.PersonnelNo, ct);
        var units = chart.Units.ToDictionary(u => u.Id);
        string Name(int employee) => chart.People.GetValueOrDefault(employee)?.Name ?? "؟";
        string? UnitTitle(int? id, DateOnly at) => id is int i ? units[i].At(at)?.Title ?? units[i].Code : null;

        var positions = chart.Positions.Where(p => day.Positions.ContainsKey(p.Id)).Select(p =>
        {
            var s = day.Positions[p.Id];
            return new PositionDto(p.Id, p.Code, s.Title, s.Id, PersianDate.ToPersian(s.FromDate), OrgLoader.Date(p.EndDate), s.OrgUnitId, s.JobId, s.JobId is int j ? jobs.GetValueOrDefault(j) : null,
                s.RankId, s.RankId is int r ? lookups.GetValueOrDefault(r) : null, s.ParentPositionId, day.ManagerOf(p.Id), s.IsHead, s.Headcount, p.Duties,
                day.Holders(p.Id).OrderBy(a => a.Kind).ThenBy(a => Name(a.EmployeeId)).Select(a => new OrgHolderDto(a.Id, a.EmployeeId, numbers.GetValueOrDefault(a.EmployeeId, ""), Name(a.EmployeeId), a.Kind,
                    PersianDate.ToPersian(a.StartDate), OrgLoader.Date(chart.EndOf(a)), day.SubstituteOf(a.EmployeeId) is int sub ? Name(sub) : null)).ToList(),
                p.States.OrderByDescending(x => x.FromDate).Select(x => new OrgStateDto(x.Id, PersianDate.ToPersian(x.FromDate),
                    $"{x.Title}، {UnitTitle(x.OrgUnitId, x.FromDate)}{(x.IsHead ? "، رئیس واحد" : "")}، ظرفیت {x.Headcount}")).ToList());
        }).ToList();

        var byUnit = positions.ToLookup(p => p.OrgUnitId);
        var unitDtos = chart.Units.Where(u => day.Units.ContainsKey(u.Id)).Select(u =>
        {
            var s = day.Units[u.Id];
            return new OrgUnitDto(u.Id, u.Code, s.Title, s.Id, PersianDate.ToPersian(s.FromDate), OrgLoader.Date(u.EndDate), s.UnitTypeId, s.UnitTypeId is int t ? lookups.GetValueOrDefault(t) : null,
                s.ParentUnitId, s.CostCenterId, s.CostCenterId is int c ? centers.GetValueOrDefault(c) : null, u.Notes, day.HeadOf(u.Id), byUnit[u.Id].Sum(p => p.Headcount), byUnit[u.Id].Sum(p => p.Filled),
                u.States.OrderByDescending(x => x.FromDate).Select(x => new OrgStateDto(x.Id, PersianDate.ToPersian(x.FromDate),
                    x.Title + (UnitTitle(x.ParentUnitId, x.FromDate) is { } parent ? $"، زیر {parent}" : "، بالاترین سطح"))).ToList());
        }).ToList();
        return new OrgChartDto(PersianDate.ToPersian(on), unitDtos, positions);
    }

    /// <summary>کارکنان برای انتخاب در چارت؛ با همان مجوز مشاهده چارت (نه پرونده پرسنلی).</summary>
    public async Task<List<OrgEmployeeDto>> EmployeesAsync(CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgView);
        return await (from e in db.Employees join p in db.Persons on e.PersonId equals p.Id orderby p.DisplayName
                      select new OrgEmployeeDto(e.Id, e.PersonnelNo, p.DisplayName, e.Status != EmployeeStatus.Left)).ToListAsync(ct);
    }

    /// <summary>کد پیشنهادی: واحد = کد واحد بالاتر + دو رقم؛ پست = بزرگ‌ترین شماره + ۱ (از 1001).</summary>
    public async Task<string> NextUnitCodeAsync(int? parentUnitId, CancellationToken ct)
    {
        var prefix = parentUnitId is int p ? await db.OrgUnits.Where(u => u.Id == p).Select(u => u.Code).FirstOrDefaultAsync(ct) ?? "" : "";
        var codes = await db.OrgUnits.Where(u => u.Code.StartsWith(prefix)).Select(u => u.Code).ToListAsync(ct);
        var max = codes.Where(c => c.Length == prefix.Length + 2).Select(c => int.TryParse(c[prefix.Length..], out var n) ? n : 0).DefaultIfEmpty(0).Max();
        return prefix + (max + 1).ToString("00");
    }

    public async Task<string> NextPositionCodeAsync(CancellationToken ct)
    {
        var codes = await db.Positions.Select(p => p.Code).ToListAsync(ct);
        return (Math.Max(1000, codes.Select(c => c.Length <= 9 && int.TryParse(c, out var n) ? n : 0).DefaultIfEmpty(0).Max()) + 1).ToString();
    }

    public Task<int> CreateUnitAsync(SaveOrgUnitRequest r, CancellationToken ct) => ChangeAsync(async chart =>
    {
        var unit = new OrgUnit(r.Code, PersianDate.Parse(r.FromDate), await UnitValuesAsync(r, chart, ct));
        unit.Update(r.Code, OrgLoader.ParseOptional(r.EndDate), r.Notes);
        EnsureUnitCode(chart, unit);
        chart.Units.Add(unit);
        db.Add(unit);
        return () => unit.Id;
    }, ct);

    /// <param name="stateId">وضعیتی که اصلاح می‌شود؛ خالی = وضعیت تازه از تاریخ درخواست (تغییر ساختار با حفظ گذشته).</param>
    public Task UpdateUnitAsync(int id, int? stateId, SaveOrgUnitRequest r, CancellationToken ct) => ChangeAsync(async chart =>
    {
        var unit = chart.Units.FirstOrDefault(u => u.Id == id) ?? throw new NotFoundException("واحد سازمانی پیدا نشد.");
        var (from, values) = (PersianDate.Parse(r.FromDate), await UnitValuesAsync(r, chart, ct));
        if (stateId is int s) unit.Correct(s, from, values); else unit.ChangeFrom(from, values);
        unit.Update(r.Code, OrgLoader.ParseOptional(r.EndDate), r.Notes);
        EnsureUnitCode(chart, unit);
        return () => id;
    }, ct);

    public Task DeleteUnitAsync(int id, CancellationToken ct) => ChangeAsync(chart =>
    {
        var unit = chart.Units.FirstOrDefault(u => u.Id == id) ?? throw new NotFoundException("واحد سازمانی پیدا نشد.");
        if (chart.Units.Any(u => u.States.Any(s => s.ParentUnitId == id))) throw new DomainException($"واحد {unit.Code} زیرمجموعه دارد (یا داشته است) و حذف نمی‌شود؛ تاریخ پایان بدهید.");
        if (chart.Positions.Any(p => p.States.Any(s => s.OrgUnitId == id))) throw new DomainException($"واحد {unit.Code} پست دارد (یا داشته است) و حذف نمی‌شود؛ تاریخ پایان بدهید.");
        chart.Units.Remove(unit);
        db.Remove(unit);
        return Task.FromResult<Func<int>>(() => id);
    }, ct);

    public Task DeleteUnitStateAsync(int id, int stateId, CancellationToken ct) => ChangeAsync(chart =>
    {
        (chart.Units.FirstOrDefault(u => u.Id == id) ?? throw new NotFoundException("واحد سازمانی پیدا نشد.")).RemoveState(stateId);
        return Task.FromResult<Func<int>>(() => id);
    }, ct);

    public Task<int> CreatePositionAsync(SavePositionRequest r, CancellationToken ct) => ChangeAsync(async chart =>
    {
        var position = new Position(r.Code, PersianDate.Parse(r.FromDate), await PositionValuesAsync(r, chart, ct));
        position.Update(r.Code, OrgLoader.ParseOptional(r.EndDate), r.Duties);
        EnsurePositionCode(chart, position);
        chart.Positions.Add(position);
        db.Add(position);
        return () => position.Id;
    }, ct);

    public Task UpdatePositionAsync(int id, int? stateId, SavePositionRequest r, CancellationToken ct) => ChangeAsync(async chart =>
    {
        var position = chart.Positions.FirstOrDefault(p => p.Id == id) ?? throw new NotFoundException("پست سازمانی پیدا نشد.");
        var (from, values) = (PersianDate.Parse(r.FromDate), await PositionValuesAsync(r, chart, ct));
        if (stateId is int s) position.Correct(s, from, values); else position.ChangeFrom(from, values);
        position.Update(r.Code, OrgLoader.ParseOptional(r.EndDate), r.Duties);
        EnsurePositionCode(chart, position);
        return () => id;
    }, ct);

    public Task DeletePositionAsync(int id, CancellationToken ct) => ChangeAsync(chart =>
    {
        var position = chart.Positions.FirstOrDefault(p => p.Id == id) ?? throw new NotFoundException("پست سازمانی پیدا نشد.");
        if (chart.Assignments.Any(a => a.PositionId == id)) throw new DomainException($"پست {position.Code} سابقه انتصاب دارد و حذف نمی‌شود؛ تاریخ پایان بدهید.");
        if (chart.Positions.Any(p => p.States.Any(s => s.ParentPositionId == id))) throw new DomainException($"پست {position.Code} پست بالاترِ پست دیگری است و حذف نمی‌شود.");
        chart.Positions.Remove(position);
        db.Remove(position);
        return Task.FromResult<Func<int>>(() => id);
    }, ct);

    public Task DeletePositionStateAsync(int id, int stateId, CancellationToken ct) => ChangeAsync(chart =>
    {
        (chart.Positions.FirstOrDefault(p => p.Id == id) ?? throw new NotFoundException("پست سازمانی پیدا نشد.")).RemoveState(stateId);
        return Task.FromResult<Func<int>>(() => id);
    }, ct);

    /// <summary>درخواست این کارمند به ترتیب به چه کسانی می‌رسد (همان قاعده‌ای که فرایندها استفاده می‌کنند).</summary>
    public async Task<List<ApprovalStepDto>> ApprovalPathAsync(int employeeId, string? date, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgView);
        var chart = await OrgLoader.LoadAsync(db, false, ct);
        var on = OrgLoader.ParseOptional(date) ?? clock.Today();
        var day = chart.At(on);
        string Name(int id) => chart.People.GetValueOrDefault(id)?.Name ?? "؟";
        var post = day.Positions.Keys.SelectMany(day.Holders).Where(a => a.EmployeeId == employeeId).MinBy(a => a.Kind)
            ?? throw new DomainException($"«{Name(employeeId)}» در تاریخ {PersianDate.ToPersian(on)} پستی ندارد؛ اول انتصابش را ثبت کنید.");
        return day.ApprovalPath(post.PositionId, employeeId).Select(s => new ApprovalStepDto(day.Positions[s.PositionId].Title, day.Units[day.Positions[s.PositionId].OrgUnitId].Title,
            s.Approvers.Select(a => a.Role switch
            {
                ApproverRole.Acting => $"{Name(a.EmployeeId)} (سرپرست)",
                ApproverRole.Substitute => $"{Name(a.EmployeeId)} (جانشین {Name(a.InsteadOf!.Value)})",
                _ => Name(a.EmployeeId),
            }).ToList(), s.SkipReason)).ToList();
    }

    /// <summary>ورود گروهی واحد و پست (و شاغل) از اکسل، به ترتیب سطرها؛ بالادست باید زودتر آمده یا از قبل تعریف شده باشد.</summary>
    /// <returns>خطای هر سطر (null = بی‌خطا)؛ با commit فقط اگر هیچ سطری خطا ندارد ثبت می‌شود.</returns>
    public async Task<List<string?>> ImportAsync(List<OrgImportRow> rows, bool commit, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgEdit);
        if (rows.Any(r => r.PersonnelNumbers.Count > 0)) access.Demand(PersonnelPermissions.OrgAssign);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync(OrgLoader.Lock, ct);
        var chart = await OrgLoader.LoadAsync(db, true, ct);
        var employees = await db.Employees.ToDictionaryAsync(e => e.PersonnelNo, e => e.Id, ct);
        var errors = new List<string?>(rows.Count);
        foreach (var row in rows)
        {
            OrgUnit? unit = null;
            Position? position = null;
            var added = new List<Assignment>();
            try
            {
                int UnitId(string? code) => chart.Units.FirstOrDefault(u => u.Code == PersianText.NormalizeOrNull(code))?.Id
                    ?? throw new DomainException($"واحد «{code}» تعریف نشده یا در سطر خطادار یا پایین‌تر آمده است.");
                var from = PersianDate.Parse(row.FromDate);
                if (row.IsPosition)
                {
                    int? parent = row.ParentPositionCode is null ? null : chart.Positions.FirstOrDefault(p => p.Code == PersianText.NormalizeOrNull(row.ParentPositionCode))?.Id
                        ?? throw new DomainException($"پست بالاتر «{row.ParentPositionCode}» تعریف نشده یا پایین‌تر آمده است.");
                    position = new Position(row.Code, from, new PositionValues(row.Title, UnitId(row.UnitCode), row.JobId, row.RankId, parent, row.IsHead, row.Headcount));
                    EnsurePositionCode(chart, position);
                    chart.Positions.Add(position);
                    chart.EnsureStructure();
                    db.Add(position);
                    await db.SaveChangesAsync(ct);
                    foreach (var number in row.PersonnelNumbers)
                    {
                        var employee = employees.TryGetValue(number, out var id) ? id : throw new DomainException($"کارمند با شماره پرسنلی {number} پیدا نشد.");
                        added.Add(new Assignment(position.Id, employee, AssignmentKind.Main, from, null, null));
                        chart.Assignments.Add(added[^1]);
                    }
                    if (added.Count > 0)
                    {
                        chart.EnsureAssignments();
                        added.ForEach(db.Add);
                        await db.SaveChangesAsync(ct);
                    }
                }
                else
                {
                    unit = new OrgUnit(row.Code, from, new OrgUnitValues(row.Title, row.UnitTypeId, row.UnitCode is null ? null : UnitId(row.UnitCode), row.CostCenterId));
                    EnsureUnitCode(chart, unit);
                    chart.Units.Add(unit);
                    chart.EnsureStructure();
                    db.Add(unit);
                    await db.SaveChangesAsync(ct);
                }
                errors.Add(null);
            }
            catch (Exception ex) when (ex is DomainException or FormatException)
            {
                errors.Add(ex.Message);
                // سطر خطادار نباید در کنترل سطرهای بعد بیاید؛ پستی که ذخیره شده می‌ماند چون با خطا کل فایل ثبت نمی‌شود
                // (مقایسه با ارجاع: موجودیت بی‌شناسه با هیچ‌چیز برابر نیست، حتی با خودش)
                chart.Units.RemoveAll(u => ReferenceEquals(u, unit));
                if (position is { Id: 0 }) chart.Positions.RemoveAll(p => ReferenceEquals(p, position));
                chart.Assignments.RemoveAll(a => added.Exists(x => ReferenceEquals(x, a)));
            }
        }
        if (commit && errors.All(e => e is null)) await tx.CommitAsync(ct);
        return errors;
    }

    private async Task<int> ChangeAsync(Func<OrgChart, Task<Func<int>>> change, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgEdit);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync(OrgLoader.Lock, ct);
        var chart = await OrgLoader.LoadAsync(db, true, ct);
        var id = await change(chart);
        chart.EnsureStructure();
        chart.EnsureAssignments();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return id();
    }

    private async Task<OrgUnitValues> UnitValuesAsync(SaveOrgUnitRequest r, OrgChart chart, CancellationToken ct)
    {
        await EnsureLookupAsync(r.UnitTypeId, OrgLookupRef.UnitType, "نوع واحد", ct);
        if (r.CostCenterId is int c && !await db.Centers.AnyAsync(x => x.Id == c, ct)) throw new DomainException("مرکز هزینه پیدا نشد.");
        if (r.ParentUnitId is int p && chart.Units.All(u => u.Id != p)) throw new DomainException("واحد بالاتر پیدا نشد.");
        return new OrgUnitValues(r.Title, r.UnitTypeId, r.ParentUnitId, r.CostCenterId);
    }

    private async Task<PositionValues> PositionValuesAsync(SavePositionRequest r, OrgChart chart, CancellationToken ct)
    {
        await EnsureLookupAsync(r.RankId, OrgLookupRef.Rank, "رده سازمانی", ct);
        if (r.JobId is int j && !await db.Jobs.AnyAsync(x => x.Id == j, ct)) throw new DomainException("شغل پیدا نشد.");
        if (r.OrgUnitId > 0 && chart.Units.All(u => u.Id != r.OrgUnitId)) throw new DomainException("واحد سازمانی پیدا نشد.");
        if (r.ParentPositionId is int p && chart.Positions.All(x => x.Id != p)) throw new DomainException("پست بالاتر پیدا نشد.");
        return new PositionValues(r.Title, r.OrgUnitId, r.JobId, r.RankId, r.ParentPositionId, r.IsHead, r.Headcount);
    }

    private async Task EnsureLookupAsync(int? id, string category, string label, CancellationToken ct)
    {
        if (id is int i && !await db.OrgLookups.AnyAsync(l => l.Id == i && l.Category == category, ct)) throw new DomainException($"{label} معتبر نیست.");
    }

    private static void EnsureUnitCode(OrgChart chart, OrgUnit unit)
    {
        if (chart.Units.Any(u => !ReferenceEquals(u, unit) && u.Code == unit.Code)) throw new DomainException($"کد واحد {unit.Code} تکراری است.");
    }

    private static void EnsurePositionCode(OrgChart chart, Position position)
    {
        if (chart.Positions.Any(p => !ReferenceEquals(p, position) && p.Code == position.Code)) throw new DomainException($"کد پست {position.Code} تکراری است.");
    }
}

/// <param name="UnitCode">برای واحد: کد واحد بالاتر (خالی = بالاترین سطح)؛ برای پست: کد واحدش.</param>
public sealed record OrgImportRow(bool IsPosition, string Code, string Title, string? UnitCode, string FromDate, int? UnitTypeId, int? CostCenterId, int? RankId, int? JobId,
    bool IsHead, int Headcount, string? ParentPositionCode, List<string> PersonnelNumbers);

/// <summary>انتصاب کارکنان به پست‌ها.</summary>
public class AssignmentService(IPersonnelDbContext db, IAccessControl access, IUnitOfWork uow, Confirmations confirmations, TimeProvider clock)
{
    /// <param name="currentOnly">فقط انتصاب‌هایی که امروز معتبرند یا هنوز شروع نشده‌اند.</param>
    public async Task<List<AssignmentDto>> ListAsync(int? employeeId, bool currentOnly, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgView);
        var chart = await OrgLoader.LoadAsync(db, false, ct);
        var numbers = await db.Employees.ToDictionaryAsync(e => e.Id, e => e.PersonnelNo, ct);
        var (today, positions, units) = (clock.Today(), chart.Positions.ToDictionary(p => p.Id), chart.Units.ToDictionary(u => u.Id));
        return chart.Assignments.Where(a => (employeeId is null || a.EmployeeId == employeeId) && (!currentOnly || !(chart.EndOf(a) < today)))
            .OrderByDescending(a => a.StartDate).ThenByDescending(a => a.Id).Select(a =>
            {
                // عنوان پست در روزی که معنی دارد: امروز، وگرنه آخرین یا اولین روز انتصاب
                var p = positions[a.PositionId];
                var end = chart.EndOf(a);
                var on = a.StartDate > today ? a.StartDate : end < today ? end.Value : today;
                var s = p.At(on) ?? p.States.MaxBy(x => x.FromDate)!;
                return new AssignmentDto(a.Id, a.PositionId, p.Code, s.Title, units[s.OrgUnitId].At(on)?.Title ?? units[s.OrgUnitId].Code, a.EmployeeId, numbers[a.EmployeeId],
                    chart.People[a.EmployeeId].Name, a.Kind, PersianDate.ToPersian(a.StartDate), OrgLoader.Date(end), a.Notes, a.StartDate <= today && !(end < today));
            }).ToList();
    }

    public async Task<int> CreateAsync(SaveAssignmentRequest r, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgAssign);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync(OrgLoader.Lock, ct);
        var chart = await OrgLoader.LoadAsync(db, true, ct);
        var a = new Assignment(r.PositionId, r.EmployeeId, r.Kind, PersianDate.Parse(r.StartDate), OrgLoader.ParseOptional(r.EndDate), r.Notes);
        EnsureParties(chart, a);

        // جابه‌جایی: انتصاب اصلیِ باز قبلی تا روز پیش بسته می‌شود
        if (a.Kind == AssignmentKind.Main && chart.Assignments.FirstOrDefault(x => x.EmployeeId == a.EmployeeId && x.Kind == AssignmentKind.Main && x.StartDate < a.StartDate && !(x.EndDate < a.StartDate)) is { } open)
        {
            var title = chart.Positions.First(p => p.Id == open.PositionId).At(a.StartDate)?.Title ?? "قبلی";
            confirmations.Demand($"org-move:{open.Id}", $"«{chart.People[a.EmployeeId].Name}» الان در پست «{title}» است. انتصاب قبلی تا {PersianDate.ToPersian(a.StartDate.AddDays(-1))} بسته و به پست تازه منتقل شود؟");
            open.Close(a.StartDate.AddDays(-1));
            // بستن قبلی باید پیش از درج تازه ذخیره شود (تریگر هم‌پوشانی)
            await db.SaveChangesAsync(ct);
        }
        chart.Assignments.Add(a);
        chart.EnsureAssignments();
        db.Add(a);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return a.Id;
    }

    public async Task UpdateAsync(int id, SaveAssignmentRequest r, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgAssign);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync(OrgLoader.Lock, ct);
        var chart = await OrgLoader.LoadAsync(db, true, ct);
        var a = chart.Assignments.FirstOrDefault(x => x.Id == id) ?? throw new NotFoundException("انتصاب پیدا نشد.");
        if (a.EmployeeId != r.EmployeeId) throw new DomainException("کارمند انتصاب عوض نمی‌شود؛ این انتصاب را ببندید و برای نفر دیگر انتصاب تازه ثبت کنید.");
        a.Update(r.PositionId, r.Kind, PersianDate.Parse(r.StartDate), OrgLoader.ParseOptional(r.EndDate), r.Notes);
        EnsureParties(chart, a);
        chart.EnsureAssignments();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgAssign);
        db.Remove(await db.Assignments.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("انتصاب پیدا نشد."));
        await db.SaveChangesAsync(ct);
    }

    private static void EnsureParties(OrgChart chart, Assignment a)
    {
        var person = chart.People.GetValueOrDefault(a.EmployeeId) ?? throw new DomainException("کارمند پیدا نشد.");
        if (person.LeaveDate < a.StartDate) throw new DomainException($"«{person.Name}» در {PersianDate.ToPersian(person.LeaveDate.Value)} ترک کار کرده است.");
        var position = chart.Positions.FirstOrDefault(p => p.Id == a.PositionId) ?? throw new DomainException("پست سازمانی پیدا نشد.");
        if (a.StartDate >= position.StartDate && position.At(a.StartDate) is null) throw new DomainException($"پست {position.Code} در تاریخ {PersianDate.ToPersian(a.StartDate)} فعال نیست.");
    }
}

/// <summary>جانشین کارکنان در مرخصی، مأموریت و مانند آن.</summary>
public class SubstituteService(IPersonnelDbContext db, IAccessControl access, IUnitOfWork uow, TimeProvider clock)
{
    public async Task<List<SubstituteDto>> ListAsync(bool currentOnly, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgView);
        var today = clock.Today();
        var names = await NamesAsync(ct);
        var rows = await db.Substitutes.AsNoTracking().Where(s => !currentOnly || s.EndDate == null || s.EndDate >= today).OrderByDescending(s => s.StartDate).ThenByDescending(s => s.Id).ToListAsync(ct);
        return rows.Select(s => new SubstituteDto(s.Id, s.EmployeeId, names[s.EmployeeId], s.SubstituteId, names[s.SubstituteId], PersianDate.ToPersian(s.StartDate), OrgLoader.Date(s.EndDate), s.Reason,
            s.StartDate <= today && !(s.EndDate < today))).ToList();
    }

    public async Task<int> SaveAsync(int? id, SaveSubstituteRequest r, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgSubstitute);
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync(OrgLoader.Lock, ct);
        var (start, end) = (PersianDate.Parse(r.StartDate), OrgLoader.ParseOptional(r.EndDate));
        Substitute s;
        if (id is int i)
        {
            s = await db.Substitutes.FirstOrDefaultAsync(x => x.Id == i, ct) ?? throw new NotFoundException("جانشین پیدا نشد.");
            s.Update(r.EmployeeId, r.SubstituteId, start, end, r.Reason);
        }
        else
        {
            s = new Substitute(r.EmployeeId, r.SubstituteId, start, end, r.Reason);
            db.Add(s);
        }
        var names = await NamesAsync(ct);
        if (!names.ContainsKey(s.EmployeeId) || !names.ContainsKey(s.SubstituteId)) throw new DomainException("کارمند پیدا نشد.");
        if (await db.Employees.AnyAsync(e => e.Id == s.SubstituteId && e.LeaveDate < start, ct)) throw new DomainException($"«{names[s.SubstituteId]}» ترک کار کرده است و جانشین نمی‌شود.");
        if (await db.Substitutes.AnyAsync(x => x.Id != s.Id && x.EmployeeId == s.EmployeeId && (end == null || x.StartDate <= end) && (x.EndDate == null || x.EndDate >= start), ct))
            throw new DomainException($"برای «{names[s.EmployeeId]}» در همین بازه جانشین دیگری تعیین شده است.");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return s.Id;
    }

    public async Task DeleteAsync(int id, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgSubstitute);
        db.Remove(await db.Substitutes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("جانشین پیدا نشد."));
        await db.SaveChangesAsync(ct);
    }

    private Task<Dictionary<int, string>> NamesAsync(CancellationToken ct) =>
        (from e in db.Employees join p in db.Persons on e.PersonId equals p.Id select new { e.Id, p.DisplayName }).ToDictionaryAsync(x => x.Id, x => x.DisplayName, ct);
}

/// <summary>اتصال کاربر برنامه به کارمند تا برنامه بداند چه کسی پشت صفحه است و مدیرش کیست. هر کارمند یک کاربر و هر کاربر یک کارمند.</summary>
public class EmployeeUserService(IPersonnelDbContext db, IAccessControl access)
{
    public async Task<List<EmployeeUserDto>> ListAsync(CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgUsers);
        return await (from e in db.Employees join p in db.Persons on e.PersonId equals p.Id where e.UserId != null
                      select new EmployeeUserDto(e.Id, e.PersonnelNo, p.DisplayName, e.UserId!.Value)).ToListAsync(ct);
    }

    /// <param name="employeeId">خالی = اتصال این کاربر برداشته شود.</param>
    public async Task LinkAsync(int userId, int? employeeId, CancellationToken ct)
    {
        access.Demand(PersonnelPermissions.OrgUsers);
        if (userId <= 0) throw new DomainException("کاربر الزامی است.");
        var previous = await db.Employees.FirstOrDefaultAsync(e => e.UserId == userId, ct);
        if (previous?.Id == employeeId) return;
        Employee? employee = null;
        if (employeeId is int id)
        {
            employee = await db.Employees.FirstOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("کارمند پیدا نشد.");
            if (employee.UserId is not null) throw new DomainException($"کارمند {employee.PersonnelNo} به کاربر دیگری وصل است؛ اول آن اتصال را بردارید.");
            if (employee.Status == EmployeeStatus.Left) throw new DomainException($"کارمند {employee.PersonnelNo} ترک کار کرده است.");
        }
        previous?.LinkUser(null);
        if (previous is not null) await db.SaveChangesAsync(ct); // یکتایی کاربر: اول آزاد، بعد وصل
        employee?.LinkUser(userId);
        await db.SaveChangesAsync(ct);
    }
}
