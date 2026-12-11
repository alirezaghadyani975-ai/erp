using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.Accounting.Domain.Vouchers;

/// <summary>
/// سند الگو (fin.VoucherTemplates): ردیف‌های آماده برای سندهای تکراری (اجاره، استهلاک، ...). مبلغ ردیف اختیاری است؛
/// سند از روی الگو پیش‌نویس است و همه قواعد سند هنگام ذخیره کنترل می‌شود.
/// </summary>
public class VoucherTemplate : AggregateRoot<int>
{
    private readonly List<VoucherTemplateLine> _lines = [];

    private VoucherTemplate() { } // EF

    public VoucherTemplate(int by, DateTime at) => (CreatedBy, CreatedAt) = (by, at);

    public string Title { get; private set; } = null!;
    public string? Description { get; private set; }
    public bool IsActive { get; private set; } = true;
    public int CreatedBy { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public IReadOnlyList<VoucherTemplateLine> Lines => _lines.AsReadOnly();

    public void Update(string? title, string? description, bool isActive)
    {
        Title = PersianText.NormalizeOrNull(title) ?? throw new DomainException("عنوان الگو الزامی است.");
        if (Title.Length > 150) throw new DomainException("عنوان الگو حداکثر ۱۵۰ نویسه است.");
        Description = PersianText.NormalizeOrNull(description);
        if (Description?.Length > 500) throw new DomainException("شرح الگو حداکثر ۵۰۰ نویسه است.");
        IsActive = isActive;
    }

    public void SetLines(IReadOnlyList<(int AccountId, int?[] Details, string? Description, decimal Debit, decimal Credit)> lines)
    {
        if (lines.Count == 0) throw new DomainException("الگو دست‌کم یک ردیف لازم دارد.");
        var rows = new List<VoucherTemplateLine>();
        short row = 0;
        foreach (var l in lines)
        {
            row++;
            if (l.Debit < 0 || l.Credit < 0) throw new DomainException($"ردیف {row}: مبلغ منفی نمی‌شود.");
            if (l.Debit > 0 && l.Credit > 0) throw new DomainException($"ردیف {row}: فقط بدهکار یا بستانکار.");
            var desc = PersianText.NormalizeOrNull(l.Description);
            if (desc?.Length > 500) throw new DomainException($"ردیف {row}: شرح حداکثر ۵۰۰ نویسه است.");
            rows.Add(new VoucherTemplateLine(row, l.AccountId, l.Details, desc, Math.Round(l.Debit, 0), Math.Round(l.Credit, 0)));
        }
        _lines.Clear();
        _lines.AddRange(rows);
    }
}

public class VoucherTemplateLine
{
    private VoucherTemplateLine() { } // EF

    internal VoucherTemplateLine(short rowNo, int accountId, int?[] details, string? description, decimal debit, decimal credit)
    {
        (RowNo, AccountId, Description, Debit, Credit) = (rowNo, accountId, description, debit, credit);
        (Detail1Id, Detail2Id, Detail3Id) = (At(details, 0), At(details, 1), At(details, 2));
        (Detail4Id, Detail5Id, Detail6Id) = (At(details, 3), At(details, 4), At(details, 5));
    }

    public long Id { get; private set; }
    public int TemplateId { get; private set; }
    public short RowNo { get; private set; }
    public int AccountId { get; private set; }
    public int? Detail1Id { get; private set; }
    public int? Detail2Id { get; private set; }
    public int? Detail3Id { get; private set; }
    public int? Detail4Id { get; private set; }
    public int? Detail5Id { get; private set; }
    public int? Detail6Id { get; private set; }
    public string? Description { get; private set; }
    public decimal Debit { get; private set; }
    public decimal Credit { get; private set; }

    public int?[] Details => [Detail1Id, Detail2Id, Detail3Id, Detail4Id, Detail5Id, Detail6Id];

    private static int? At(int?[] values, int i) => i < values.Length ? values[i] : null;
}
