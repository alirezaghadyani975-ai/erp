using Erp.Accounting.Application.Budgets;
using Erp.Accounting.Domain.Budgets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Erp.Accounting.Infrastructure.Persistence.Configurations;

internal class BudgetConfiguration : IEntityTypeConfiguration<Budget>
{
    public void Configure(EntityTypeBuilder<Budget> b)
    {
        b.ToTable("Budgets", "fin");
        b.HasKey(x => x.Id);
        b.Property(x => x.Title).HasMaxLength(100);
        b.Property(x => x.Description).HasMaxLength(500);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.BudgetId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(x => x.DomainEvents);
    }
}

internal class BudgetLineConfiguration : IEntityTypeConfiguration<BudgetLine>
{
    public void Configure(EntityTypeBuilder<BudgetLine> b)
    {
        b.ToTable("BudgetLines", "fin", t => t.HasTrigger("trg_BudgetLines_Check"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Description).HasMaxLength(200);
        b.Ignore(x => x.Key);
        b.Ignore(x => x.Amounts);
        for (var m = 1; m <= Budget.Months; m++) b.Property($"M{m}").HasPrecision(19, 0);
    }
}

internal class BudgetChangeConfiguration : IEntityTypeConfiguration<BudgetChange>
{
    public void Configure(EntityTypeBuilder<BudgetChange> b)
    {
        b.ToTable("BudgetChanges", "fin");
        b.HasKey(x => x.Id);
        b.Property(x => x.Description).HasMaxLength(500);
        b.HasOne<Budget>().WithMany().HasForeignKey(x => x.BudgetId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(l => l.ChangeId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(x => x.DomainEvents);
    }
}

internal class BudgetChangeLineConfiguration : IEntityTypeConfiguration<BudgetChangeLine>
{
    public void Configure(EntityTypeBuilder<BudgetChangeLine> b)
    {
        b.ToTable("BudgetChangeLines", "fin");
        b.HasKey(x => x.Id);
        b.Property(x => x.Amount).HasPrecision(19, 0);
    }
}

internal class BudgetMoveConfiguration : IEntityTypeConfiguration<BudgetMoveRef>
{
    public void Configure(EntityTypeBuilder<BudgetMoveRef> b)
    {
        b.HasNoKey().ToView("vBudgetMoves", "fin");
        b.Property(x => x.Net).HasPrecision(19, 4);
    }
}
