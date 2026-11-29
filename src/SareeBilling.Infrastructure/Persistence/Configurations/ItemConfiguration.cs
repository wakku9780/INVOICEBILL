using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SareeBilling.Domain.Entities;

namespace SareeBilling.Infrastructure.Persistence.Configurations;

internal sealed class ItemConfiguration : IEntityTypeConfiguration<Item>
{
    public void Configure(EntityTypeBuilder<Item> builder)
    {
        builder.ToTable("Items", t =>
        {
            t.HasCheckConstraint("CK_Items_GstRate", "CAST(\"GstRate\" AS REAL) BETWEEN 0 AND 100");
            t.HasCheckConstraint("CK_Items_UseCount", "\"UseCount\" >= 0");
            t.HasCheckConstraint("CK_Items_NameKey", "length(\"NameKey\") > 0");
        });

        builder.HasKey(i => i.Id);
        builder.Property(i => i.Name).HasMaxLength(FieldLengths.Description).IsRequired();
        builder.Property(i => i.NameKey).HasMaxLength(FieldLengths.Description).IsRequired();
        builder.Property(i => i.HsnCode).HasMaxLength(FieldLengths.HsnCode).IsRequired();
        builder.Property(i => i.GstRate).HasPrecision(5, 2);
        builder.Property(i => i.Unit).HasMaxLength(FieldLengths.Unit).IsRequired();
        builder.Property(i => i.LastRate).HasPrecision(18, 2);

        // One item per name, whatever the case or spacing: the database itself refuses duplicates.
        builder.HasIndex(i => i.NameKey).IsUnique();
        builder.HasIndex(i => new { i.IsActive, i.UseCount });
        builder.HasIndex(i => i.LastUsedOn);
    }
}
