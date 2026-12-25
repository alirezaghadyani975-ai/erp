using Erp.Treasury.Application;
using Erp.Treasury.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Erp.Treasury.Infrastructure.Persistence;

internal class CashPlanConfiguration : IEntityTypeConfiguration<CashPlan>
{
    public void Configure(EntityTypeBuilder<CashPlan> b)
    {
        b.ToTable("CashPlans", "trs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Title).HasMaxLength(150);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Money(x => x.Amount);
        b.Ignore(x => x.LastDate);
    }
}

internal class CashDateConfiguration : IEntityTypeConfiguration<CashDate>
{
    public void Configure(EntityTypeBuilder<CashDate> b)
    {
        b.ToTable("CashDates", "trs");
        b.HasKey(x => x.Id);
        b.Property(x => x.ForecastKind).HasColumnName("SourceKind");
        b.Property(x => x.Note).HasMaxLength(200);
    }
}

internal class CashForecastSettingConfiguration : IEntityTypeConfiguration<CashForecastSetting>
{
    public void Configure(EntityTypeBuilder<CashForecastSetting> b)
    {
        b.ToTable("CashForecastSettings", "trs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Money(x => x.MinBalance);
    }
}

internal class ForecastOrderRefConfiguration : IEntityTypeConfiguration<ForecastOrderRef>
{
    public void Configure(EntityTypeBuilder<ForecastOrderRef> b)
    {
        b.ToView("vForecastOrders", "trs");
        b.HasKey(x => new { x.Kind, x.Id });
        b.Money(x => x.Amount);
    }
}

internal class ForecastPayrollRefConfiguration : IEntityTypeConfiguration<ForecastPayrollRef>
{
    public void Configure(EntityTypeBuilder<ForecastPayrollRef> b)
    {
        b.ToView("vForecastPayroll", "trs");
        b.HasKey(x => x.Id);
        b.Money(x => x.Net);
        b.Money(x => x.Insurance);
        b.Money(x => x.Tax);
        b.Money(x => x.Paid);
    }
}

internal class CustomerTermRefConfiguration : IEntityTypeConfiguration<CustomerTermRef>
{
    public void Configure(EntityTypeBuilder<CustomerTermRef> b)
    {
        b.HasKey(x => x.PersonId);
        b.ToSqlQuery("SELECT PersonId, TermDays FROM sls.CustomerTerms WHERE TermDays IS NOT NULL");
    }
}
