using Erp.SharedKernel.Domain;
using Erp.SharedKernel.Text;

namespace Erp.Inventory.Domain;

/// <summary>واحد سنجش (base.Units): واحد اصلی یا فرعی کالاها.</summary>
public class MeasureUnit : Entity<short>
{
    private MeasureUnit() { } // EF

    public MeasureUnit(string title) => Update(title, true);

    public string Title { get; private set; } = null!;
    public bool IsActive { get; private set; }

    public void Update(string title, bool active)
    {
        var t = PersianText.NormalizeOrNull(title) ?? throw new DomainException("نام واحد الزامی است.");
        if (t.Length > 50) throw new DomainException("نام واحد حداکثر ۵۰ نویسه است.");
        (Title, IsActive) = (t, active);
    }
}
