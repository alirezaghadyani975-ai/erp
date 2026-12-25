using Erp.BaseData.Domain.Taxes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Erp.BaseData.Infrastructure.Persistence.Configurations;

internal class WorkYearConfiguration : IEntityTypeConfiguration<WorkYear>
{
    public void Configure(EntityTypeBuilder<WorkYear> b)
    {
        b.ToTable("WorkCalendars", "base");
        b.Ignore(x => x.WeekendDays);
        b.HasMany(x => x.Days).WithOne().HasForeignKey(d => d.CalendarId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Days).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal class WorkYearDayConfiguration : IEntityTypeConfiguration<WorkYearDay>
{
    public void Configure(EntityTypeBuilder<WorkYearDay> b)
    {
        b.ToTable("CalendarDays", "base");
        b.Property(x => x.Title).HasMaxLength(150);
        b.HasIndex(x => x.Date).IsUnique();
    }
}
