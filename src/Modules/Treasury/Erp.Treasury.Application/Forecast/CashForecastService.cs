using Erp.SharedKernel.Abstractions;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Reminders;
using Erp.SharedKernel.Reports;
using Erp.SharedKernel.Security;
using Erp.SharedKernel.Text;
using Erp.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Treasury.Application;

/// <param name="Months">افق: ۱ تا ۲۴ ماه از امروز.</param>
public sealed record CashForecastRequest(string Type, int Months = 3, ForecastBucket Bucket = ForecastBucket.Week, int DelayDays = 0, int CollectPercent = 100);

/// <param name="ShortDate">اولین روزی که موجودی از حداقل کمتر می‌شود.</param>
public sealed record CashForecastDto(ReportTable Report, string Until, decimal Opening, decimal In, decimal Out, decimal Close, decimal Low, string LowDate, decimal MinBalance, string? ShortDate, List<string> Notes);

public sealed record ForecastItemDto(ForecastKind Kind, long Id, bool IsIn, string Due, string Date, decimal Amount, string Title, string? Person, string? Url, ForecastState State, bool Adjusted, bool Overdue, string? Note)
{
    /// <summary>برآوردها و دریافت و پرداخت‌های ثابت این‌جا تاریخ دستی نمی‌گیرند.</summary>
    public bool CanChange => Id > 0 && Kind != ForecastKind.Plan;
}

public sealed record ForecastKey(ForecastKind Kind, long Id);

public sealed record CashForecastSettingsDto(decimal MinBalance, int ReceivableDays, int PayableDays, int CustomerDelay, int OverdueDays, int DoubtfulDays, int CollectDays, bool UseOrders, bool UsePayroll, int PayDay);

/// <summary>پیش‌بینی نقدینگی: موجودی امروز و آنچه تا یک تاریخ می‌آید و می‌رود. هر بار از داده زنده حساب می‌شود.</summary>
public class CashForecastService(ITreasuryDbContext db, CashForecastSource source, IAccessControl access, IUnitOfWork uow)
{
    public const int ReminderDays = 30;

    public static readonly IReadOnlyList<(string Key, string Title, string Help)> Types =
    [
        ("periods", "دوره به دوره", "روی هر دوره بزنید تا دریافت و پرداخت‌هایش باز شود. «کمترین مانده» روزانه سنجیده می‌شود، پس کسری وسط دوره هم پیداست."),
        ("funds", "به تفکیک حساب بانکی", "چک‌ها و پرداخت‌های ثابتی که حسابشان معلوم است؛ برای این‌که پیش از سررسید هر چک حسابش پر باشد."),
        ("persons", "به تفکیک طرف حساب", "از هر کس چه می‌رسد و به هر کس چه باید داد."),
    ];

    public async Task<CashForecastDto> RunAsync(CashForecastRequest r, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ForecastView);
        if (r.Months is < 1 or > 24) throw new DomainException("افق پیش‌بینی باید بین ۱ و ۲۴ ماه باشد.");
        if (r.DelayDays is < 0 or > 365 || r.CollectPercent is < 0 or > 100) throw new DomainException("دیرکرد باید بین ۰ و ۳۶۵ روز و درصد وصول بین ۰ و ۱۰۰ باشد.");
        var until = CashPlan.AddMonths(source.Today, r.Months);
        var scenario = new ForecastScenario(r.DelayDays, r.CollectPercent);
        var data = await source.LoadAsync(until, scenario, ct);
        var items = data.Items.Where(i => i.State == ForecastState.Counted && i.Date <= until).ToList();
        var daily = CashCurve.Daily(data.Opening, items, data.Today, until);
        var low = daily.MinBy(d => d.Value);
        var min = data.Settings.MinBalance;
        List<string> subtitle = [$"از {PersianDate.ToPersian(data.Today)} تا {PersianDate.ToPersian(until)}، مبالغ به ریال"];
        if (!scenario.IsNormal) subtitle.Add($"آزمایش: {(r.DelayDays > 0 ? $"مشتریان {r.DelayDays} روز دیرتر" : "")}{(r.DelayDays > 0 && r.CollectPercent < 100 ? "، " : "")}{(r.CollectPercent < 100 ? $"وصول {r.CollectPercent}٪ از طلب مشتریان" : "")}");
        var report = r.Type switch
        {
            "funds" => Funds(data, items, until, subtitle),
            "persons" => Persons(data, items, subtitle),
            _ => Periods(data, items, daily, CashCurve.Periods(r.Bucket, data.Today, until), subtitle)
        };
        var first = daily.Where(d => d.Value < min).Select(d => (DateOnly?)d.Key).FirstOrDefault();
        return new(report, PersianDate.ToPersian(until), data.Opening, items.Where(i => i.Direction == CashDirection.In).Sum(i => i.Amount), items.Where(i => i.Direction == CashDirection.Out).Sum(i => i.Amount),
            daily[until], low.Value, PersianDate.ToPersian(low.Key), min, first is { } f ? PersianDate.ToPersian(f) : null, data.Notes);
    }

    private static string Name(ForecastItem i) => $"{PersianDate.ToPersian(i.Date)}  {i.Title}{(i.Person is null ? "" : $"، {i.Person}")}";

    private static ReportTable Periods(CashForecastData data, List<ForecastItem> items, SortedDictionary<DateOnly, decimal> daily, List<ForecastPeriod> periods, List<string> subtitle)
    {
        const string received = "دریافت", paid = "پرداخت";
        var min = data.Settings.MinBalance;
        List<ReportColumn> columns =
        [
            new("title", "دوره"), new("open", "مانده اول", ReportColumnKind.Amount),
            new("in_cheque", "چک", ReportColumnKind.Amount, received), new("in_trade", "فاکتور و سفارش", ReportColumnKind.Amount, received), new("in_plan", "ثابت", ReportColumnKind.Amount, received),
            new("out_cheque", "چک", ReportColumnKind.Amount, paid), new("out_trade", "فاکتور و سفارش", ReportColumnKind.Amount, paid), new("out_payroll", "حقوق و بیمه", ReportColumnKind.Amount, paid), new("out_plan", "ثابت", ReportColumnKind.Amount, paid),
            new("close", "مانده پایان", ReportColumnKind.Amount), new("low", "کمترین مانده", ReportColumnKind.Amount), new("gap", min > 0 ? "کمبود تا حداقل" : "کسری", ReportColumnKind.Amount),
        ];
        static string Key(ForecastItem i) => (i.Direction == CashDirection.In ? "in_" : "out_") + i.Group.ToString().ToLowerInvariant();
        var rows = new List<ReportRow>();
        var open = data.Opening;
        foreach (var p in periods)
        {
            var own = items.Where(i => i.Date >= p.From && i.Date <= p.To).ToList();
            var low = daily.Where(d => d.Key >= p.From && d.Key <= p.To).Min(d => d.Value);
            var cells = own.GroupBy(Key).ToDictionary(g => g.Key, g => (object?)g.Sum(i => i.Amount));
            (cells["title"], cells["label"], cells["open"], cells["close"], cells["low"], cells["gap"]) = (p.Title, p.Label, open, daily[p.To], low, Math.Max(0, min - low));
            rows.Add(new ReportRow(cells, own.Select(i => new ReportRow(new Dictionary<string, object?> { ["title"] = Name(i), [Key(i)] = i.Amount })).ToList()));
            open = daily[p.To];
        }
        var lowest = daily.Values.Min();
        var totals = columns.Skip(2).Where(c => c.Group is not null).ToDictionary(c => c.Key, c => (object?)rows.Sum(r => r[c.Key] as decimal? ?? 0));
        (totals["open"], totals["close"], totals["low"], totals["gap"]) = (data.Opening, open, lowest, Math.Max(0, min - lowest));
        return new ReportTable("پیش‌بینی نقدینگی", subtitle, columns, rows, true, "ریز دریافت و پرداخت", new ReportChart("مانده پایان هر دوره", "label", "close") { Line = true }, totals);
    }

    private static ReportTable Funds(CashForecastData data, List<ForecastItem> items, DateOnly until, List<string> subtitle)
    {
        List<ReportColumn> columns =
        [
            new("title", "حساب"), new("open", "موجودی امروز", ReportColumnKind.Amount), new("in", "دریافت", ReportColumnKind.Amount), new("out", "پرداخت", ReportColumnKind.Amount),
            new("close", "مانده پایان", ReportColumnKind.Amount), new("low", "کمترین مانده", ReportColumnKind.Amount), new("date", "در تاریخ", ReportColumnKind.Code), new("gap", "کسری", ReportColumnKind.Amount),
        ];
        var rows = new List<ReportRow>();
        ReportRow Row(string title, decimal? open, List<ForecastItem> own)
        {
            var running = open ?? 0;
            var children = own.Select(i =>
            {
                running += i.Signed;
                return new ReportRow(new Dictionary<string, object?> { ["title"] = Name(i), [i.Direction == CashDirection.In ? "in" : "out"] = i.Amount, ["close"] = open is null ? null : running });
            }).ToList();
            var cells = new Dictionary<string, object?> { ["title"] = title, ["open"] = open, ["in"] = own.Where(i => i.Direction == CashDirection.In).Sum(i => i.Amount), ["out"] = own.Where(i => i.Direction == CashDirection.Out).Sum(i => i.Amount) };
            if (open is { } o)
            {
                var low = CashCurve.Daily(o, own, data.Today, until).MinBy(d => d.Value);
                (cells["close"], cells["low"], cells["date"], cells["gap"]) = (running, low.Value, PersianDate.ToPersian(low.Key), Math.Max(0, -low.Value));
            }
            return new ReportRow(cells, children);
        }
        var known = data.Funds.Where(f => f.Kind == FundKind.BankAccount).Select(f => f.Id).ToHashSet();
        foreach (var f in data.Funds)
        {
            var own = f.Kind == FundKind.BankAccount ? items.Where(i => i.BankAccountId == f.Id).ToList() : [];
            if (f.Balance != 0 || own.Count > 0) rows.Add(Row(f.Title, f.Balance, own));
        }
        var rest = items.Where(i => i.BankAccountId is not int bank || !known.Contains(bank)).ToList();
        if (rest.Count > 0) rows.Add(Row("حسابش هنوز معلوم نیست", null, rest));
        var totals = new Dictionary<string, object?> { ["open"] = data.Opening, ["in"] = rows.Sum(r => r["in"] as decimal? ?? 0), ["out"] = rows.Sum(r => r["out"] as decimal? ?? 0), ["close"] = data.Opening + items.Sum(i => i.Signed), ["gap"] = rows.Sum(r => r["gap"] as decimal? ?? 0) };
        return new ReportTable("پیش‌بینی نقدینگی به تفکیک حساب بانکی", subtitle, columns, rows, true, "ریز گردش هر حساب", Totals: totals);
    }

    private static ReportTable Persons(CashForecastData data, List<ForecastItem> items, List<string> subtitle)
    {
        List<ReportColumn> columns =
            [new("title", "طرف حساب"), new("in", "می‌رسد", ReportColumnKind.Amount), new("out", "باید داد", ReportColumnKind.Amount), new("net", "خالص", ReportColumnKind.Amount), new("late", "سررسیدگذشته", ReportColumnKind.Amount)];
        Dictionary<string, object?> Cells(string title, List<ForecastItem> own) => new()
        {
            ["title"] = title, ["in"] = own.Where(i => i.Direction == CashDirection.In).Sum(i => i.Amount), ["out"] = own.Where(i => i.Direction == CashDirection.Out).Sum(i => i.Amount),
            ["net"] = own.Sum(i => i.Signed), ["late"] = own.Where(i => i.Due < data.Today).Sum(i => i.Amount)
        };
        var rows = items.GroupBy(i => i.Person ?? (i.Group == ForecastGroup.Payroll ? "حقوق، بیمه و مالیات" : "بدون طرف حساب"))
            .Select(g => (Size: g.Sum(i => i.Amount), Row: new ReportRow(Cells(g.Key, g.ToList()), g.Select(i => new ReportRow(Cells(Name(i), [i]))).ToList())))
            .OrderByDescending(x => x.Size).Select(x => x.Row).ToList();
        return new ReportTable("پیش‌بینی نقدینگی به تفکیک طرف حساب", subtitle, columns, rows, ChildTitle: "ریز دریافت و پرداخت");
    }

    /// <summary>همه اقلام باز تا افق (با حساب‌نشده‌ها)، برای تعیین تاریخ.</summary>
    public async Task<List<ForecastItemDto>> ItemsAsync(int months, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ForecastView);
        var until = CashPlan.AddMonths(source.Today, Math.Clamp(months, 1, 24));
        var data = await source.LoadAsync(until, new ForecastScenario(), ct);
        return data.Items.Where(i => i.Date <= until || i.State != ForecastState.Counted || i.Adjusted)
            .Select(i => new ForecastItemDto(i.Kind, i.Id, i.Direction == CashDirection.In, PersianDate.ToPersian(i.Due), PersianDate.ToPersian(i.Date), i.Amount, i.Title, i.Person, i.Url, i.State, i.Adjusted, i.Due < data.Today, i.Note)).ToList();
    }

    /// <summary>تاریخ مورد انتظار چند قلم با هم.</summary>
    /// <param name="date">شمسی؛ خالی = در پیش‌بینی حساب نشود.</param>
    public async Task SetDatesAsync(IReadOnlyCollection<ForecastKey> keys, string? date, string? note, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ForecastEdit);
        DateOnly? expected = PersianText.NormalizeOrNull(date) is { } text ? PersianDate.TryParse(text, out var d) ? d : throw new DomainException("تاریخ معتبر نیست.") : null;
        if (expected < source.Today) throw new DomainException("تاریخ مورد انتظار نمی‌تواند گذشته باشد؛ اگر پول جابه‌جا شده، دریافت یا پرداختش را ثبت کنید.");
        await ChangeAsync(keys, (row, key) =>
        {
            var entity = row ?? new CashDate(key.Kind, key.Id);
            entity.Set(expected, note);
            if (row is null) db.Add(entity);
        }, ct);
    }

    /// <summary>برگشت به تاریخ خودکار.</summary>
    public Task ClearDatesAsync(IReadOnlyCollection<ForecastKey> keys, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ForecastEdit);
        return ChangeAsync(keys, (row, _) => { if (row is not null) db.Remove(row); }, ct);
    }

    private async Task ChangeAsync(IReadOnlyCollection<ForecastKey> keys, Action<CashDate?, ForecastKey> change, CancellationToken ct)
    {
        if (keys.Count == 0) throw new DomainException("هیچ قلمی انتخاب نشده است.");
        if (keys.Any(k => k.Id <= 0 || k.Kind == ForecastKind.Plan || !Enum.IsDefined(k.Kind))) throw new DomainException("تاریخ برآورد حقوق و دریافت و پرداخت ثابت این‌جا عوض نمی‌شود.");
        await using var tx = await uow.BeginAsync(ct);
        await uow.LockAsync("cash:dates", ct); // هر قلم یک ردیف دارد
        var ids = keys.Select(k => k.Id).Distinct().ToList();
        var rows = (await db.CashDates.Where(d => ids.Contains(d.SourceId)).ToListAsync(ct)).ToDictionary(d => new ForecastKey(d.ForecastKind, d.SourceId));
        foreach (var key in keys.Distinct()) change(rows.GetValueOrDefault(key), key);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<CashForecastSettingsDto> SettingsAsync(CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ForecastView);
        var s = await db.CashForecastSettings.AsNoTracking().FirstAsync(ct);
        return new(s.MinBalance, s.ReceivableDays, s.PayableDays, s.CustomerDelay, s.OverdueDays, s.DoubtfulDays, s.CollectDays, s.UseOrders, s.UsePayroll, s.PayDay);
    }

    public async Task SaveSettingsAsync(CashForecastSettingsDto r, CancellationToken ct)
    {
        access.Demand(TreasuryPermissions.ForecastEdit);
        var s = await db.CashForecastSettings.FirstAsync(ct);
        s.Update(r.MinBalance, r.ReceivableDays, r.PayableDays, r.CustomerDelay, r.OverdueDays, r.DoubtfulDays, r.CollectDays, r.UseOrders, r.UsePayroll, r.PayDay);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>هشدار کمبود نقدینگی تا ۳۰ روز آینده؛ نه برای کاربر محدود به چند حساب، چون موجودی‌اش کامل نیست.</summary>
public class CashForecastReminders(ITreasuryDbContext db, CashForecastSource source, IAccessControl access) : IReminderSource
{
    private const string Kind = "trs.forecast";
    private bool CanSee => access.Has(TreasuryPermissions.ForecastView) && !source.IsLimited;

    public IEnumerable<ReminderKind> Kinds
    {
        get { if (CanSee) yield return new(Kind, "کمبود نقدینگی"); }
    }

    public async Task<List<Reminder>> GetAsync(CancellationToken ct)
    {
        // شرکتی که هنوز سندی در صندوق و بانک ندارد «موجودی صفر» ندارد؛ موجودی‌اش معلوم نیست
        if (!CanSee || !(await db.BankAccounts.AnyAsync(ct) || await db.CashBoxes.AnyAsync(ct))) return [];
        var until = source.Today.AddDays(CashForecastService.ReminderDays);
        var data = await source.LoadAsync(until, new ForecastScenario(), ct);
        if (data.Funds.All(f => f.Balance == 0)) return [];
        var min = data.Settings.MinBalance;
        if (CashCurve.Daily(data.Opening, data.Items, data.Today, until).Values.Min() >= min) return [];
        return [new(Kind, $"پیش‌بینی نقدینگی: تا {CashForecastService.ReminderDays} روز آینده موجودی {(min > 0 ? $"از حداقل {min:#,0} ریال کمتر می‌شود" : "منفی می‌شود")}.", "/treasury/forecast", true)];
    }
}
