using Dealoware.Domain.Ratings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T49 (E10.1, task document 2.2): the ratings, one row per rated subject, keyed by its kind and
/// ID. No foreign key: the ID points at a participant, a bot or a listing by the kind. The kind
/// and the score are checked by the database in the table's own create; the level's name is not,
/// so the names can change without a migration. The API may change the table.
/// </summary>
public class RatingEntityConfiguration : IEntityTypeConfiguration<Rating>
{
    public void Configure(EntityTypeBuilder<Rating> builder)
    {
        builder.ToTable(Rating.TableName, t =>
        {
            t.HasCheckConstraint(Rating.KindCheck, Rating.KindCheckSql);
            t.HasCheckConstraint(Rating.ScoreCheck, Rating.ScoreCheckSql);
        });
        builder.HasKey(r => new { r.Kind, r.SubjectId });
        builder.Property(r => r.Kind).HasMaxLength(Rating.KindMax);
        builder.Property(r => r.SubjectId).ValueGeneratedNever();
        builder.Property(r => r.Score).IsRequired();
        builder.Property(r => r.Level).IsRequired().HasMaxLength(RatingLevels.NameMax);
        builder.Property(r => r.ReasonsJson).IsRequired();
        builder.Property(r => r.CreatedAt).IsRequired();
        builder.Property(r => r.UpdatedAt);
        builder.Property(r => r.Version).IsConcurrencyToken().HasDefaultValue(0u);
        builder.Ignore(r => r.Reasons);
    }
}

/// <summary>
/// T49 (E10.2, task document 2.2): the feedback after a deal, one row per negotiation and side (the
/// key). No foreign key and no participant column, as T63's side goals. The side and the thumb
/// are checked by the database in the table's own create. Read and add only for the API's login.
/// </summary>
public class DealFeedbackEntityConfiguration : IEntityTypeConfiguration<DealFeedback>
{
    public void Configure(EntityTypeBuilder<DealFeedback> builder)
    {
        builder.ToTable(DealFeedback.TableName, t =>
        {
            t.HasCheckConstraint(DealFeedback.SideCheck, DealFeedback.SideCheckSql);
            t.HasCheckConstraint(DealFeedback.ThumbCheck, DealFeedback.ThumbCheckSql);
        });
        builder.HasKey(f => new { f.NegotiationId, f.Side });
        builder.Property(f => f.Side).HasMaxLength(DealFeedback.SideMax);
        builder.Property(f => f.WentThrough).IsRequired();
        builder.Property(f => f.Thumb).IsRequired().HasMaxLength(DealFeedback.ThumbMax);
        builder.Property(f => f.CreatedAt).IsRequired();
    }
}
