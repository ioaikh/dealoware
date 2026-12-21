using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T16 (E3.4): the receipts of deal actions sent with an <c>Idempotency-Key</c>. A new table, the
/// new code's alone, so its unique index narrows nothing the previous release writes. The API may
/// change it (<see cref="DatabaseTableGrants.MayChange"/>): a claim is filled in before its commit.
/// </summary>
public class RequestReceiptEntityConfiguration : IEntityTypeConfiguration<RequestReceipt>
{
    public void Configure(EntityTypeBuilder<RequestReceipt> builder)
    {
        builder.ToTable(RequestReceipt.TableName);

        builder.HasKey(r => r.Id);

        builder.Property(r => r.CallerSub).IsRequired().HasMaxLength(RequestReceipt.MaxCallerLength);
        builder.Property(r => r.Key).IsRequired().HasMaxLength(RequestReceipt.MaxKeyLength);
        builder.Property(r => r.RouteName).IsRequired().HasMaxLength(RequestReceipt.MaxRouteNameLength);
        builder.Property(r => r.RouteValues).IsRequired().HasMaxLength(RequestReceipt.MaxRouteValuesLength);
        builder.Property(r => r.BodyHash).IsRequired().HasMaxLength(RequestReceipt.BodyHashLength);
        builder.Property(r => r.NegotiationId);
        builder.Property(r => r.OfferId);
        builder.Property(r => r.StatusCode).IsRequired();
        builder.Property(r => r.Body).IsRequired();
        builder.Property(r => r.Location).HasMaxLength(RequestReceipt.MaxLocationLength);
        builder.Property(r => r.CreatedAt).IsRequired();

        builder.HasIndex(r => new { r.CallerSub, r.Key })
            .HasDatabaseName(RequestReceipt.HoldingIndexName)
            .IsUnique();
    }
}
