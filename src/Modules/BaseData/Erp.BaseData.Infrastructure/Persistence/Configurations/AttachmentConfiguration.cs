using Erp.BaseData.Domain.Attachments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Erp.BaseData.Infrastructure.Persistence.Configurations;

internal class AttachmentConfiguration : IEntityTypeConfiguration<Attachment>
{
    public void Configure(EntityTypeBuilder<Attachment> b)
    {
        b.ToTable("Attachments", "base");
        b.HasKey(a => a.Id);
        b.Property(a => a.EntityName).HasMaxLength(50).IsUnicode(false);
        b.Property(a => a.FileName).HasMaxLength(260);
        b.Property(a => a.ContentType).HasMaxLength(100).IsUnicode(false);
        b.Property(a => a.UploadedByName).HasMaxLength(50);
    }
}
