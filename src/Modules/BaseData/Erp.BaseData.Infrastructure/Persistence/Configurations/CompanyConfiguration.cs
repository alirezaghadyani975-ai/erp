using Erp.BaseData.Domain.Companies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Erp.BaseData.Infrastructure.Persistence.Configurations;

internal class CompanyProfileConfiguration : IEntityTypeConfiguration<CompanyProfile>
{
    public void Configure(EntityTypeBuilder<CompanyProfile> b)
    {
        b.ToTable("CompanyProfile", "base");
        b.HasKey(c => c.Id);
        b.Property(c => c.Id).ValueGeneratedNever();
        b.Property(c => c.Name).HasMaxLength(200);
        b.Property(c => c.NationalId).HasMaxLength(11).IsUnicode(false);
        b.Property(c => c.EconomicCode).HasMaxLength(14).IsUnicode(false);
        b.Property(c => c.RegistrationNo).HasMaxLength(20);
        b.Property(c => c.Address).HasMaxLength(500);
        b.Property(c => c.PostalCode).HasMaxLength(10).IsUnicode(false);
        b.Property(c => c.Phone).HasMaxLength(20).IsUnicode(false);
        b.Property(c => c.InvoiceNote).HasMaxLength(500);
    }
}
