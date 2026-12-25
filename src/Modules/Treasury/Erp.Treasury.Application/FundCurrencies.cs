using Erp.Accounting.Contracts;
using Erp.SharedKernel.Domain;
using Erp.Treasury.Domain;
using Microsoft.EntityFrameworkCore;

namespace Erp.Treasury.Application;

/// <summary>ارز صندوق‌ها و حساب‌های یک فرم، و ساختن ردیف‌های سند با مبلغ ارزی.</summary>
public sealed class FundCurrencies
{
    private readonly Dictionary<(FundKind, int), short?> _funds = [];
    private readonly ICurrencies _currencies;

    private FundCurrencies(ICurrencies currencies) => _currencies = currencies;

    public short? this[FundKind kind, int id] => _funds.GetValueOrDefault((kind, id));

    internal static Task<FundCurrencies> LoadAsync(ITreasuryDbContext db, ICurrencies currencies, IEnumerable<TreasuryLineRequest> lines, CancellationToken ct) =>
        LoadAsync(db, currencies, lines.SelectMany(l => new[] { (FundKind.CashBox, l.CashBoxId), (FundKind.BankAccount, l.BankAccountId) }).Where(x => x.Item2 is not null).Select(x => (x.Item1, x.Item2!.Value)), ct);

    internal static async Task<FundCurrencies> LoadAsync(ITreasuryDbContext db, ICurrencies currencies, IEnumerable<(FundKind Kind, int Id)> funds, CancellationToken ct)
    {
        var result = new FundCurrencies(currencies);
        var list = funds.ToList();
        var boxes = list.Where(f => f.Kind == FundKind.CashBox).Select(f => f.Id).Distinct().ToList();
        var banks = list.Where(f => f.Kind == FundKind.BankAccount).Select(f => f.Id).Distinct().ToList();
        foreach (var b in await db.CashBoxes.AsNoTracking().Where(x => boxes.Contains(x.Id)).Select(x => new { x.Id, x.CurrencyId }).ToListAsync(ct)) result._funds[(FundKind.CashBox, b.Id)] = b.CurrencyId;
        foreach (var b in await db.BankAccounts.AsNoTracking().Where(x => banks.Contains(x.Id)).Select(x => new { x.Id, x.CurrencyId }).ToListAsync(ct)) result._funds[(FundKind.BankAccount, b.Id)] = b.CurrencyId;
        return result;
    }

    /// <summary>مبلغ ریالی و ارز ردیف: صندوق ارزی همیشه ارز می‌خواهد؛ صندوق ریالی فقط وقتی حساب طرف مقابل ارزی ثبت می‌شود «معادل ارزی» دارد.</summary>
    internal async Task<(decimal Amount, LineCurrency? Currency)> ResolveAsync(int row, TreasuryLineRequest l, bool partyInCurrency, CancellationToken ct)
    {
        var fund = l.CashBoxId is int box ? this[FundKind.CashBox, box] : l.BankAccountId is int bank ? this[FundKind.BankAccount, bank] : null;
        if (l.Instrument is not (Instrument.Cash or Instrument.Bank))
            return fund is null ? (l.Amount, null) : throw new DomainException($"ردیف {row}: چک در صندوق یا حساب ارزی ثبت نمی‌شود.");
        if (fund is short currency)
        {
            var info = await _currencies.DemandAsync(currency, true, ct);
            if (l.Currency is null || l.Currency.CurrencyId != currency) throw new DomainException($"ردیف {row}: این صندوق یا حساب {info.Title} است؛ مبلغ و نرخ {info.Title} را وارد کنید.");
            new LineCurrency(currency, l.Currency.Amount, l.Currency.Rate).Validate(row, l.Instrument);
            return (CurrencyMath.Rials(l.Currency.Amount, l.Currency.Rate), new LineCurrency(currency, l.Currency.Amount, l.Currency.Rate));
        }
        if (l.Currency is not { } c) return (l.Amount, null);
        if (!partyInCurrency) throw new DomainException($"ردیف {row}: معادل ارزی وقتی لازم است که حساب طرف مقابل ارزی ثبت شود.");
        await _currencies.DemandAsync(c.CurrencyId, true, ct);
        if (c.Amount <= 0) throw new DomainException($"ردیف {row}: مبلغ ارز را وارد کنید.");
        if (l.Amount <= 0) throw new DomainException($"ردیف {row}: مبلغ ریالی باید بزرگتر از صفر باشد.");
        return (l.Amount, new LineCurrency(c.CurrencyId, c.Amount, l.Amount / c.Amount));
    }

    internal static LineCurrencyInput? Input(short? id, decimal? amount, decimal? rate) => id is short c ? new(c, amount!.Value, rate!.Value) : null;
    internal static PostingCurrency? Of(ReceiptLine l) => l.CurrencyId is short c ? new(c, l.CurrencyAmount!.Value, l.ExchangeRate!.Value) : null;
    internal static PostingCurrency? Of(PaymentLine l) => l.CurrencyId is short c ? new(c, l.CurrencyAmount!.Value, l.ExchangeRate!.Value) : null;

    /// <summary>ردیف صندوق یا بانک: ارزی در معین وجوه ارزی و با مبلغ ارز، ریالی مثل همیشه.</summary>
    internal static PostingLine Fund(FundCurrencies funds, FundKind kind, int id, decimal amount, PostingCurrency? currency, string? description, string? refNo)
    {
        var foreign = funds[kind, id] is not null;
        return new PostingLine(TransferService.Key(kind) + (foreign ? "_fx" : ""), amount, [TransferService.Detail(kind, id)], description, FollowUpNo: refNo, Currency: foreign ? currency : null);
    }

    /// <summary>ردیف طرف حساب: جمع ریالی، و اگر حسابش ارزی است جدا برای هر ارز و نرخ.</summary>
    internal static IEnumerable<PostingLine> Counter(IEnumerable<(decimal Amount, PostingCurrency? Currency)> lines, bool partyInCurrency, int personId, string description, int accountId) =>
        lines.GroupBy(l => partyInCurrency && l.Currency is { } c ? (c.CurrencyId, c.Rate) : ((short, decimal)?)null)
            .Select(g => new PostingLine("counter", g.Sum(l => l.Amount), [new PostingDetail(PostingDetailKind.Person, personId)], description, AccountId: accountId,
                Currency: g.Key is { } key ? new PostingCurrency(key.Item1, g.Sum(l => l.Currency!.Amount), key.Item2) : null));
}
