using Erp.Costing.Application.Abstractions;
using Erp.Costing.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Erp.Costing.Infrastructure.Persistence.Configurations;

internal class LaborRateRunConfiguration : IEntityTypeConfiguration<LaborRateRun>
{
    public void Configure(EntityTypeBuilder<LaborRateRun> b)
    {
        b.ToTable("LaborRateRuns", "cost", t => t.HasTrigger("trg_LaborRateRuns_CostRuns"));
        b.HasKey(r => r.Id);
        b.Property(r => r.Notes).HasMaxLength(500);
        b.HasMany(r => r.Rates).WithOne().HasForeignKey(r => r.RunId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(r => r.Rates).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(r => r.DomainEvents);
    }
}

internal class LaborRateConfiguration : IEntityTypeConfiguration<LaborRate>
{
    public void Configure(EntityTypeBuilder<LaborRate> b)
    {
        b.ToTable("LaborRates", "cost", t => t.HasTrigger("trg_LaborRates_CostRuns"));
        b.HasKey(r => new { r.RunId, r.EmployeeId });
        b.Property(r => r.ProductionShare).HasPrecision(5, 2);
        b.Property(r => r.Cost).HasPrecision(18, 0);
        b.Property(r => r.PayrollHours).HasPrecision(12, 2);
        b.Property(r => r.PresenceHours).HasPrecision(12, 2);
        b.Property(r => r.ProductionHours).HasPrecision(12, 2);
        b.Property(r => r.PayrollRate).HasPrecision(18, 2);
        b.Property(r => r.PresenceRate).HasPrecision(18, 2);
        b.Property(r => r.ProductionRate).HasPrecision(18, 2);
    }
}

internal class ServiceBaseConfiguration : IEntityTypeConfiguration<ServiceBase>
{
    public void Configure(EntityTypeBuilder<ServiceBase> b)
    {
        b.ToTable("ServiceBases", "cost");
        b.HasKey(s => s.Id);
        b.Property(s => s.Notes).HasMaxLength(500);
        b.HasMany(s => s.Lines).WithOne().HasForeignKey(l => l.ServiceBaseId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(s => s.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(s => s.DomainEvents);
    }
}

internal class ServiceBaseLineConfiguration : IEntityTypeConfiguration<ServiceBaseLine>
{
    public void Configure(EntityTypeBuilder<ServiceBaseLine> b)
    {
        b.ToTable("ServiceBaseLines", "cost");
        b.HasKey(l => new { l.ServiceBaseId, l.TargetCenterId });
        b.Property(l => l.Quantity).HasPrecision(18, 4);
    }
}

internal class AllocationSheetConfiguration : IEntityTypeConfiguration<AllocationSheet>
{
    public void Configure(EntityTypeBuilder<AllocationSheet> b)
    {
        b.ToTable("AllocationSheets", "cost");
        b.HasKey(s => s.Id);
        b.Property(s => s.Title).HasMaxLength(200);
        b.Property(s => s.Notes).HasMaxLength(500);
        b.HasMany(s => s.Centers).WithOne().HasForeignKey(c => c.SheetId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(s => s.Flows).WithOne().HasForeignKey(f => f.SheetId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(s => s.Centers).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Navigation(s => s.Flows).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(s => s.DomainEvents);
    }
}

internal class AllocationSheetCenterConfiguration : IEntityTypeConfiguration<AllocationSheetCenter>
{
    public void Configure(EntityTypeBuilder<AllocationSheetCenter> b)
    {
        b.ToTable("AllocationSheetCenters", "cost");
        b.HasKey(c => new { c.SheetId, c.CenterId });
        b.Property(c => c.DirectCost).HasPrecision(18, 0);
        b.Property(c => c.ReceivedCost).HasPrecision(18, 0);
        b.Property(c => c.AllocatedCost).HasPrecision(18, 0);
        b.Property(c => c.BaseQuantity).HasPrecision(18, 4);
        b.Property(c => c.Rate).HasPrecision(18, 4);
        b.Ignore(c => c.Remaining);
    }
}

internal class AllocationSheetFlowConfiguration : IEntityTypeConfiguration<AllocationSheetFlow>
{
    public void Configure(EntityTypeBuilder<AllocationSheetFlow> b)
    {
        b.ToTable("AllocationSheetFlows", "cost");
        b.HasKey(f => new { f.SheetId, f.FromCenterId, f.ToCenterId });
        b.Property(f => f.SharePercent).HasPrecision(9, 4);
        b.Property(f => f.Amount).HasPrecision(18, 0);
    }
}

internal class OverheadRateConfiguration : IEntityTypeConfiguration<OverheadRate>
{
    public void Configure(EntityTypeBuilder<OverheadRate> b)
    {
        b.ToTable("OverheadRates", "cost", t => t.HasTrigger("trg_OverheadRates_CostRuns"));
        b.HasKey(r => new { r.FiscalPeriodId, r.CenterId });
        b.Property(r => r.Rate).HasPrecision(18, 4);
    }
}

/// <summary>نمای فقط‌خواندنی جدول‌های ماژول‌های دیگر (ToSqlQuery).</summary>
internal class AbsorptionRefsConfiguration :
    IEntityTypeConfiguration<CostPeriodRef>, IEntityTypeConfiguration<CostEmployeeRef>, IEntityTypeConfiguration<ProdReportRef>,
    IEntityTypeConfiguration<ProdOperationRef>, IEntityTypeConfiguration<ProdOperatorRef>, IEntityTypeConfiguration<ProdScrapRef>,
    IEntityTypeConfiguration<PayAttendanceRef>, IEntityTypeConfiguration<PayAttendanceCenterRef>, IEntityTypeConfiguration<PayCostRef>,
    IEntityTypeConfiguration<PayParamRef>, IEntityTypeConfiguration<CenterCostRef>
{
    public void Configure(EntityTypeBuilder<CostPeriodRef> b)
    {
        b.HasKey(x => x.Id);
        b.ToSqlQuery("SELECT Id, FiscalYearId, Title, StartDate, EndDate FROM fin.FiscalPeriods");
    }

    public void Configure(EntityTypeBuilder<CostEmployeeRef> b)
    {
        b.HasKey(x => x.Id);
        b.ToSqlQuery("SELECT e.Id, e.PersonnelNo, p.DisplayName FROM hr.Employees e JOIN base.Persons p ON p.Id = e.PersonId");
    }

    public void Configure(EntityTypeBuilder<ProdReportRef> b)
    {
        b.HasKey(x => x.Id);
        b.ToSqlQuery("SELECT Id, DocNo, ReportDate, ProductId, Quantity FROM prd.ProductionReports");
    }

    public void Configure(EntityTypeBuilder<ProdOperationRef> b)
    {
        b.HasNoKey();
        b.ToSqlQuery("SELECT ReportId, CostCenterId, ActualManSeconds, ActualMachineSeconds FROM prd.ProductionOperations");
    }

    public void Configure(EntityTypeBuilder<ProdOperatorRef> b)
    {
        b.HasNoKey();
        b.ToSqlQuery("SELECT ReportId, EmployeeId, CostCenterId, Hours FROM prd.ProductionOperators");
    }

    public void Configure(EntityTypeBuilder<ProdScrapRef> b)
    {
        b.HasKey(x => x.Id);
        b.ToSqlQuery("SELECT Id, ReportId, ItemId, ActualQty, ScrapType FROM prd.ProductionScraps");
    }

    public void Configure(EntityTypeBuilder<PayAttendanceRef> b)
    {
        b.HasKey(x => x.Id);
        b.ToSqlQuery("""
            SELECT a.Id, a.RunId, r.[Year], r.[Month], r.[Status] AS RunStatus, a.EmployeeId, a.WorkDays, a.OtHours, a.PresenceHours, t.GroupId
            FROM pay.Attendance a JOIN pay.Runs r ON r.Id = a.RunId LEFT JOIN pay.CalcTemplates t ON t.Id = a.TemplateId
            """);
    }

    public void Configure(EntityTypeBuilder<PayAttendanceCenterRef> b)
    {
        b.HasNoKey();
        b.ToSqlQuery("SELECT AttendanceId, CostCenterId, [Percent] FROM pay.AttendanceCenters");
    }

    public void Configure(EntityTypeBuilder<PayCostRef> b)
    {
        b.HasNoKey();
        // مزایای پرداخت از محل ذخیره (AccountId دارد) هزینه این ماه نیست؛ ذخیره ماهانه‌اش قبلاً هزینه شده است
        b.ToSqlQuery("""
            SELECT l.RunId, l.EmployeeId, SUM(l.Amount) AS Cost
            FROM pay.RunLines l JOIN pay.PayItems i ON i.Id = l.PayItemId
            WHERE (i.Kind = 1 AND i.AccountId IS NULL) OR i.Kind IN (3, 4)
            GROUP BY l.RunId, l.EmployeeId
            """);
    }

    public void Configure(EntityTypeBuilder<PayParamRef> b)
    {
        b.HasNoKey();
        b.Ignore(x => x.Id);
        b.ToSqlQuery("""
            SELECT [Year], CAST(NULL AS INT) AS GroupId, Code, [Value] FROM pay.YearParams
            UNION ALL SELECT CAST(NULL AS SMALLINT), GroupId, Code, [Value] FROM pay.GroupParams
            """);
    }

    public void Configure(EntityTypeBuilder<CenterCostRef> b)
    {
        b.HasNoKey();
        b.Ignore(x => x.Id);
        // سندهای موقت و دائم عادی (نه افتتاحیه و بستن)؛ معین‌های گروه ۸؛ «حقوق و دستمزد» = ماهیت ۱ روی معین یا کل
        b.ToSqlQuery("""
            SELECT v.VoucherDate, CAST(d.SourceEntityId AS INT) AS CenterId,
                   CAST(CASE WHEN COALESCE(a.CostNature, k.CostNature) = 1 THEN 1 ELSE 0 END AS BIT) AS IsPayroll,
                   SUM(l.Debit - l.Credit) AS Amount
            FROM fin.VoucherLines l
            JOIN fin.Vouchers v ON v.Id = l.VoucherId
            JOIN fin.Accounts a ON a.Id = l.AccountId
            LEFT JOIN fin.Accounts k ON k.Id = a.ParentId
            CROSS APPLY (VALUES (l.Detail1Id), (l.Detail2Id), (l.Detail3Id), (l.Detail4Id), (l.Detail5Id), (l.Detail6Id)) x(DetailId)
            JOIN fin.DetailAccounts d ON d.Id = x.DetailId AND d.SourceModule = 'costing'
            JOIN fin.DetailTypes t ON t.Id = d.DetailTypeId AND t.OwnerModule = 'cost_centers'
            WHERE v.[Status] IN (2, 3) AND v.VoucherType = 2 AND a.Code LIKE '8%'
            GROUP BY v.VoucherDate, d.SourceEntityId, CASE WHEN COALESCE(a.CostNature, k.CostNature) = 1 THEN 1 ELSE 0 END
            """);
    }
}
