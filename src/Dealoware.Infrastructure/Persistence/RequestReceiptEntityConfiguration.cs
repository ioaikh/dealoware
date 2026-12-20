using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class RequestReceiptEntityConfiguration : IEntityTypeConfiguration<RequestReceipt>
{
    public void Configure(EntityTypeBuilder<RequestReceipt> builder)
    {
        builder.ToTable(RequestReceipt.TableName);
        builder.HasKey(r => r.Id);
        builder.Property(r => r.CallerSub).IsRequired().HasMaxLength(200);
        builder.Property(r => r.Key).IsRequired().HasMaxLength(RequestReceipt.MaxKeyLength);
        builder.Property(r => r.Path).IsRequired().HasMaxLength(300);
        builder.Property(r => r.StatusCode).IsRequired();
        builder.Property(r => r.Body).IsRequired();
        builder.Property(r => r.Location).HasMaxLength(300);
        builder.Property(r => r.CreatedAt).IsRequired();
        builder.HasIndex(r => new { r.CallerSub, r.Key })
            .HasDatabaseName(RequestReceipt.HoldingIndexName)
            .IsUnique();
    }
}
