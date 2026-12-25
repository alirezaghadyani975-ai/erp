using Erp.Accounting.Contracts;
using Erp.SharedKernel.Calendar;
using Erp.SharedKernel.Security;
using Erp.Treasury.Contracts;
using Erp.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Treasury.Application;

public sealed record ForecastFund(FundKind Kind, int Id, string Title, decimal Balance);

/// <param name="Items">همه اقلام باز، با حساب‌نشده‌ها و آن‌هایی که بعد از افق‌اند.</param>
public sealed record CashForecastData(DateOnly Today, CashForecastSetting Settings, List<ForecastFund> Funds, List<ForecastItem> Items, List<string> Notes)
{
    public decimal Opening => Funds.Sum(f => f.Balance);
}

/// <summary>
/// جمع‌کننده اقلام پیش‌بینی از داده زنده: چک‌ها، فاکتورهای باز، سفارش‌های فاکتورنشده، بدهی ارزی، حقوق و دریافت و پرداخت‌های ثابت.
/// چیزی ذخیره نمی‌کند و مجوز نمی‌خواهد (سرویس‌ها کنترل می‌کنند)؛ محدوده صندوق و بانک کاربر رعایت می‌شود.
/// </summary>
public class CashForecastSource(ITreasuryDbContext db, ITreasuryDetailLinks links, ICurrencies currencies, IWorkCalendar calendars, IAccessControl access, TimeProvider clock)
{
    /// <summary>حقوقی که بیش از این از روز پرداختش گذشته، بیرون از این فرم پرداخت شده فرض می‌شود.</summary>
    private const int OldSalaryDays = 90;

    /// <summary>کارگاهی که این چند ماه حقوق قطعی ندارد، برآورد نمی‌شود.</summary>
    private const int IdleMonths = 3;

    public bool IsLimited => access.Allowed(ScopeKind.CashBox) is not null || access.Allowed(ScopeKind.BankAccount) is not null;

    public DateOnly Today => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    public async Task<CashForecastData> LoadAsync(DateOnly until, ForecastScenario scenario, CancellationToken ct)
    {
        var today = Today;
        var settings = await db.CashForecastSettings.AsNoTracking().FirstAsync(ct);
        var rules = new ForecastRules(settings, await calendars.GetAsync(ct), today, scenario);
        var dates = await db.CashDates.AsNoTracking().ToDictionaryAsync(d => (d.ForecastKind, d.SourceId), ct);
        var items = new List<ForecastItem>();
        var notes = new List<string>();
        var rates = (await currencies.ListAsync(ct)).ToDictionary(c => c.Id);

        void Add(ForecastItem item)
        {
            if (item.Amount <= 0) return;
            var own = dates.GetValueOrDefault((item.Kind, item.Id));
            items.Add(own is null ? item : item with { Adjusted = true, Note = own.Note ?? item.Note, State = own.Excluded ? ForecastState.Excluded : item.State });
        }
        DateOnly? Chosen(ForecastKind kind, long id) => dates.GetValueOrDefault((kind, id))?.ExpectedDate;

        var funds = await FundsAsync(today, notes, ct);
        await ChequesAsync(rules, Chosen, Add, notes, ct);
        var free = await FreeMoneyAsync(ct);
        var terms = await db.CustomerTerms.ToDictionaryAsync(t => t.PersonId, t => (int)t.TermDays, ct);
        await InvoicesAsync(rules, settings, terms, free, Chosen, Add, ct);
        if (settings.UseOrders) await OrdersAsync(rules, settings, today, terms, free, Chosen, Add, ct);
        await CurrencyDebtsAsync(rules, settings, today, rates, Chosen, Add, notes, ct);
        if (settings.UsePayroll) await PayrollAsync(rules, today, until, Chosen, Add, ct);
        foreach (var p in await db.CashPlans.AsNoTracking().Where(p => p.IsActive).ToListAsync(ct))
            if (p.BankAccountId is not int bank || access.CanUse(ScopeKind.BankAccount, bank))
                foreach (var date in p.Between(today, until)) Add(new(ForecastKind.Plan, p.Id, p.Direction, date, date, p.Amount, p.Title, p.PersonId, null, p.BankAccountId, "/treasury/forecast/plans", Note: p.Description));

        var ids = items.Where(i => i.PersonId is not null).Select(i => i.PersonId!.Value).Distinct().ToList();
        var names = ids.Count == 0 ? [] : await db.Persons.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct);
        items = items.Select(i => i.PersonId is int id ? i with { Person = names.GetValueOrDefault(id) } : i).OrderBy(i => i.Date).ThenBy(i => i.Direction).ThenBy(i => i.Kind).ThenBy(i => i.Id).ToList();

        void Note(ForecastState state, string text)
        {
            var list = items.Where(i => i.State == state).ToList();
            if (list.Count > 0) notes.Add($"{list.Count} {text} (جمع {list.Sum(i => i.Amount):#,0} ریال).");
        }
        Note(ForecastState.Doubtful, $"طلب بیش از {settings.DoubtfulDays} روز از سررسیدش گذشته و حساب نشده است؛ اگر می‌رسد تاریخش را وارد کنید");
        Note(ForecastState.Excluded, "قلم به خواست کاربر حساب نشده است");
        if (items.Any(i => i is { Kind: ForecastKind.Salary, Id: 0 } && i.Date <= until))
            notes.Add("حقوق ماه‌های بعد برآورد شده ولی فروشی که هنوز سفارش ندارد نه؛ پس مانده ماه‌های دور کمتر از واقعیت است. فروش مورد انتظار را در «دریافت و پرداخت‌های ثابت» بیاورید.");
        if (IsLimited) notes.Add("موجودی و چک‌ها فقط از صندوق‌ها و حساب‌هایی است که شما به آن‌ها دسترسی دارید؛ فاکتورها، سفارش‌ها و حقوق همه شرکت است.");
        return new(today, settings, funds, items, notes);
    }

    private async Task<List<ForecastFund>> FundsAsync(DateOnly today, List<string> notes, CancellationToken ct)
    {
        var result = new List<ForecastFund>();
        async Task AddAsync(FundKind kind, TreasuryDetailKind detail, List<(int Id, string Title, short? Currency)> funds)
        {
            var balances = await links.GetBalancesAsync(detail, null, ct);
            var foreign = await links.GetCurrencyBalancesAsync(detail, null, ct);
            foreach (var f in funds.Where(f => access.CanUse(TreasuryScopes.Of(kind), f.Id)))
            {
                var balance = balances.GetValueOrDefault(f.Id);
                if (f.Currency is short currency && foreign.GetValueOrDefault(f.Id) is not 0 and var amount)
                {
                    if (await currencies.RateAsync(currency, today, ct) is { } rate) balance = CurrencyMath.Rials(amount, rate);
                    else notes.Add($"نرخ روز برای «{f.Title}» ثبت نشده و مانده‌اش به ارزش دفتری آمده است.");
                }
                result.Add(new(kind, f.Id, f.Title, balance));
            }
        }
        await AddAsync(FundKind.BankAccount, TreasuryDetailKind.BankAccount, (await db.BankAccounts.AsNoTracking().OrderBy(b => b.Title).Select(b => new { b.Id, b.Title, b.CurrencyId }).ToListAsync(ct)).Select(b => (b.Id, b.Title, b.CurrencyId)).ToList());
        await AddAsync(FundKind.CashBox, TreasuryDetailKind.CashBox, (await db.CashBoxes.AsNoTracking().OrderBy(b => b.Title).Select(b => new { b.Id, b.Title, b.CurrencyId }).ToListAsync(ct)).Select(b => (b.Id, b.Title, b.CurrencyId)).ToList());
        return result;
    }

    private async Task ChequesAsync(ForecastRules rules, Func<ForecastKind, long, DateOnly?> chosen, Action<ForecastItem> add, List<string> notes, CancellationToken ct)
    {
        var received = db.ReceivedCheques.AsNoTracking();
        if (access.Ids(ScopeKind.CashBox) is { } boxes) received = received.Where(c => c.CashBoxId == null || boxes.Contains(c.CashBoxId.Value));
        if (access.Ids(ScopeKind.BankAccount) is { } banks) received = received.Where(c => c.BankAccountId == null || banks.Contains(c.BankAccountId.Value));
        var open = await received.Where(c => c.Status == ReceivedChequeStatus.InBox || c.Status == ReceivedChequeStatus.InCollection)
            .Select(c => new { c.Id, c.SerialNo, c.DueDate, c.Amount, c.PersonId, c.BankAccountId, ReceiptId = db.ReceiptLines.Where(l => l.Id == c.ReceiptLineId).Select(l => l.ReceiptId).FirstOrDefault() }).ToListAsync(ct);
        foreach (var c in open)
        {
            var (date, state) = rules.ReceivedCheque(c.DueDate, chosen(ForecastKind.ReceivedCheque, c.Id));
            add(new(ForecastKind.ReceivedCheque, c.Id, CashDirection.In, c.DueDate, date, rules.Collected(c.Amount), $"چک دریافتنی {c.SerialNo}{(c.BankAccountId is null ? "" : " (در جریان وصول)")}", c.PersonId, null,
                c.BankAccountId, $"/treasury/receipts/{c.ReceiptId}", state));
        }
        var bounced = await received.Where(c => c.Status == ReceivedChequeStatus.Bounced || c.Status == ReceivedChequeStatus.Legal).Select(c => c.Amount).ToListAsync(ct);
        if (bounced.Count > 0) notes.Add($"{bounced.Count} چک برگشتی یا حقوقی حساب نشده است (جمع {bounced.Sum():#,0} ریال)؛ اگر قرار است پولش برسد در «دریافت و پرداخت‌های ثابت» وارد کنید.");

        var issued = db.IssuedCheques.AsNoTracking().Where(c => c.Status == IssuedChequeStatus.Issued);
        if (access.Ids(ScopeKind.BankAccount) is { } own) issued = issued.Where(c => own.Contains(c.BankAccountId));
        foreach (var c in await issued.Select(c => new { c.Id, c.SerialNo, c.DueDate, c.Amount, c.PersonId, c.BankAccountId, PaymentId = db.PaymentLines.Where(l => l.Id == c.PaymentLineId).Select(l => l.PaymentId).FirstOrDefault() }).ToListAsync(ct))
            add(new(ForecastKind.IssuedCheque, c.Id, CashDirection.Out, c.DueDate, rules.IssuedCheque(c.DueDate, chosen(ForecastKind.IssuedCheque, c.Id)), c.Amount, $"چک پرداختنی {c.SerialNo}", c.PersonId, null, c.BankAccountId, $"/treasury/payments/{c.PaymentId}"));
    }

    /// <summary>دریافت و پرداخت‌هایی که هنوز به فاکتوری وصل نشده‌اند، به تفکیک طرف و معین.</summary>
    private async Task<Dictionary<(SettlementSource Kind, int Person, int Account), decimal>> FreeMoneyAsync(CancellationToken ct) =>
        (await db.SettlementSources.Where(s => s.Total - s.Voided > s.Settled).GroupBy(s => new { s.Kind, s.PersonId, s.AccountId })
            .Select(g => new { g.Key, Free = g.Sum(s => s.Total - s.Voided - s.Settled) }).ToListAsync(ct))
        .ToDictionary(x => ((SettlementSource)x.Key.Kind, x.Key.PersonId, x.Key.AccountId), x => x.Free);

    private async Task InvoicesAsync(ForecastRules rules, CashForecastSetting settings, Dictionary<int, int> terms, Dictionary<(SettlementSource Kind, int Person, int Account), decimal> free,
        Func<ForecastKind, long, DateOnly?> chosen, Action<ForecastItem> add, CancellationToken ct)
    {
        var open = (await db.Invoices.Where(i => i.Total - i.Returned > i.Settled).ToListAsync(ct))
            .Select(i =>
            {
                var kind = (InvoiceKind)i.Kind;
                var customer = kind is InvoiceKind.Sales or InvoiceKind.AssetSale;
                return (Invoice: i, Kind: kind, Customer: customer, Due: i.DueDate ?? i.DocDate.AddDays(customer ? terms.GetValueOrDefault(i.PersonId, settings.ReceivableDays) : settings.PayableDays));
            });
        foreach (var g in open.GroupBy(x => (x.Customer, x.Invoice.PersonId, x.Invoice.AccountId)))
        {
            var rows = g.OrderBy(x => x.Due).ThenBy(x => x.Invoice.DocDate).ThenBy(x => x.Invoice.Id).ToList();
            var amounts = rows.Select(x => x.Invoice.Total - x.Invoice.Returned - x.Invoice.Settled).ToList();
            var key = (g.Key.Customer ? SettlementSource.Receipt : SettlementSource.Payment, g.Key.PersonId, g.Key.AccountId ?? 0);
            if (free.TryGetValue(key, out var money)) free[key] = CashCurve.Offset(amounts, money);
            for (var n = 0; n < rows.Count; n++)
            {
                var (i, kind, customer, due) = rows[n];
                var date = chosen((ForecastKind)i.Kind, i.Id);
                var (when, state) = customer ? rules.FromCustomer(due, date) : (rules.Payment(due, date), ForecastState.Counted);
                add(new((ForecastKind)i.Kind, i.Id, customer ? CashDirection.In : CashDirection.Out, due, when, customer ? rules.Collected(amounts[n]) : amounts[n],
                    $"{SettlementTitles.Of(kind)} {i.DocNo:000000}{(i.Reference is null ? "" : $" ({i.Reference})")}", i.PersonId, null, null, SettlementTitles.Url(kind, i.Id), state,
                    Note: amounts[n] < i.Total - i.Returned - i.Settled ? "بخشی از آن با پول تسویه‌نشده همین طرف پوشیده شده" : null));
            }
        }
    }

    /// <summary>سفارش: تحویل + مهلت پرداخت. پول تسویه‌نشده‌ای که از فاکتورها مانده پیش‌پرداخت سفارش حساب می‌شود، از هر معینی.</summary>
    private async Task OrdersAsync(ForecastRules rules, CashForecastSetting settings, DateOnly today, Dictionary<int, int> terms, Dictionary<(SettlementSource Kind, int Person, int Account), decimal> free,
        Func<ForecastKind, long, DateOnly?> chosen, Action<ForecastItem> add, CancellationToken ct)
    {
        foreach (var g in (await db.ForecastOrders.ToListAsync(ct)).GroupBy(o => (Sales: o.Kind == (byte)ForecastKind.SalesOrder, o.PersonId)))
        {
            var side = g.Key.Sales ? SettlementSource.Receipt : SettlementSource.Payment;
            var rows = g.OrderBy(o => o.DeliveryDate ?? o.DocDate).ThenBy(o => o.Id).ToList();
            var amounts = rows.Select(o => Math.Round(o.Amount, 0)).ToList();
            CashCurve.Offset(amounts, free.Where(f => f.Key.Kind == side && f.Key.Person == g.Key.PersonId).Sum(f => f.Value));
            for (var n = 0; n < rows.Count; n++)
            {
                var o = rows[n];
                var delivery = o.DeliveryDate ?? o.DocDate;
                var due = (delivery < today ? today : delivery).AddDays(g.Key.Sales ? terms.GetValueOrDefault(o.PersonId, settings.ReceivableDays) : settings.PayableDays);
                var kind = (ForecastKind)o.Kind;
                var date = chosen(kind, o.Id);
                add(new(kind, o.Id, g.Key.Sales ? CashDirection.In : CashDirection.Out, due, g.Key.Sales ? rules.FromCustomer(due, date).Date : rules.Payment(due, date), g.Key.Sales ? rules.Collected(amounts[n]) : amounts[n],
                    $"{(g.Key.Sales ? "سفارش فروش" : "سفارش خرید")} {o.DocNo:000000} (فاکتورنشده)", o.PersonId, null, null, $"/{(g.Key.Sales ? "sales" : "purchases")}/orders/{o.Id}"));
            }
        }
    }

    private async Task CurrencyDebtsAsync(ForecastRules rules, CashForecastSetting settings, DateOnly today, Dictionary<short, CurrencyInfo> infos, Func<ForecastKind, long, DateOnly?> chosen, Action<ForecastItem> add,
        List<string> notes, CancellationToken ct)
    {
        if (infos.Count == 0) return;
        foreach (var b in (await currencies.PartyBalancesAsync(today, ct)).Where(b => b.Amount < 0))
        {
            var title = infos.GetValueOrDefault(b.CurrencyId)?.Title ?? "ارز";
            var rate = await currencies.RateAsync(b.CurrencyId, today, ct);
            if (rate is null) notes.Add($"نرخ روز {title} ثبت نشده و بدهی ارزی به ارزش دفتری آمده است.");
            var id = CurrencyKey(b.PersonId, b.CurrencyId);
            var due = b.LastDate.AddDays(settings.PayableDays);
            add(new(ForecastKind.CurrencyDebt, id, CashDirection.Out, due, rules.Payment(due, chosen(ForecastKind.CurrencyDebt, id)), rate is { } r ? CurrencyMath.Rials(-b.Amount, r) : Math.Max(0, -b.Rials),
                $"بدهی ارزی {-b.Amount:#,0.##} {title}", b.PersonId, null, null, "/reports/currency"));
        }
    }

    public static long CurrencyKey(int personId, short currencyId) => personId * 1000L + currencyId;

    /// <summary>حقوق قطعی پرداخت‌نشده و بیمه و مالیاتش؛ ماه‌های بعد برآورد از آخرین ماه قطعی (نه اسفند، چون عیدی دارد).</summary>
    private async Task PayrollAsync(ForecastRules rules, DateOnly today, DateOnly until, Func<ForecastKind, long, DateOnly?> chosen, Action<ForecastItem> add, CancellationToken ct)
    {
        var runs = await db.ForecastPayroll.ToListAsync(ct);
        var several = runs.Select(r => r.WorkshopId).Distinct().Count() > 1;
        var (year, month, _) = CashCurve.Parts(today);
        foreach (var shop in runs.GroupBy(r => r.WorkshopId))
        {
            var ordered = shop.OrderByDescending(r => r.Year * 12 + r.Month).ToList();
            void Month(int y, int m, int id, decimal net, decimal insurance, decimal tax)
            {
                var of = $"{CashCurve.MonthTitle(y, m)}{(several ? $"، {ordered[0].Workshop}" : "")}{(id == 0 ? " (برآورد)" : "")}";
                var url = id == 0 ? null : $"/payroll/runs/{id}";
                var pay = rules.Salary(y, m);
                if (pay >= today.AddDays(-OldSalaryDays)) add(new(ForecastKind.Salary, id, CashDirection.Out, pay, rules.Payment(pay, chosen(ForecastKind.Salary, id)), net, $"حقوق {of}", null, null, null, url));
                var due = ForecastRules.PayrollDues(y, m);
                void Dues(ForecastKind kind, decimal amount, string title)
                {
                    var date = chosen(kind, id);
                    // پرداخت بیمه و مالیات در برنامه به ماهش وصل نیست؛ مهلتِ گذشته یعنی پرداخت شده
                    if (due >= today || date >= today) add(new(kind, id, CashDirection.Out, due, rules.Payment(due, date), amount, $"{title} {of}", null, null, null, url));
                }
                Dues(ForecastKind.Insurance, insurance, "بیمه حقوق");
                Dues(ForecastKind.PayrollTax, tax, "مالیات حقوق");
            }
            foreach (var r in ordered) Month(r.Year, r.Month, r.Id, r.Net - r.Paid, r.Insurance, r.Tax);

            var last = ordered[0];
            if (year * 12 + month - (last.Year * 12 + last.Month) > IdleMonths) continue;
            var basis = ordered.FirstOrDefault(r => r.Month != 12) ?? last;
            for (var (y, m) = ForecastRules.Next(last.Year, last.Month); rules.Salary(y, m) <= until; (y, m) = ForecastRules.Next(y, m)) Month(y, m, 0, basis.Net, basis.Insurance, basis.Tax);
        }
    }
}
