using Dealoware.Domain.FieldChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class FieldTermEntityConfiguration : IEntityTypeConfiguration<FieldTerm>
{
    public void Configure(EntityTypeBuilder<FieldTerm> builder)
    {
        builder.ToTable(FieldTerm.TableName);
        builder.HasKey(term => term.Id);
        builder.Property(term => term.FieldKind).IsRequired().HasMaxLength(20);
        builder.Property(term => term.Word).IsRequired().HasMaxLength(100);
        builder.Property(term => term.Verdict).IsRequired().HasMaxLength(20);
        builder.Property(term => term.CreatedAt).IsRequired();
        builder.HasIndex(term => new { term.FieldKind, term.Word }).IsUnique();
    }
}

public class FieldCheckChainEntityConfiguration : IEntityTypeConfiguration<FieldCheckChain>
{
    public void Configure(EntityTypeBuilder<FieldCheckChain> builder)
    {
        builder.ToTable(FieldCheckChain.TableName);
        builder.HasKey(chain => chain.FieldKind);
        builder.Property(chain => chain.FieldKind).HasMaxLength(20);
        builder.Property(chain => chain.UnsureOutcome).IsRequired().HasMaxLength(20);
        builder.Property(chain => chain.JevEnabled).IsRequired();
        builder.Property(chain => chain.LlmEnabled).IsRequired();
        builder.Property(chain => chain.CreatedAt).IsRequired();
        builder.Property(chain => chain.UpdatedAt).IsRequired();
    }
}

public class FieldCheckProposalEntityConfiguration : IEntityTypeConfiguration<FieldCheckProposal>
{
    public void Configure(EntityTypeBuilder<FieldCheckProposal> builder)
    {
        builder.ToTable(FieldCheckProposal.TableName);
        builder.HasKey(proposal => proposal.Id);
        builder.Property(proposal => proposal.FieldKind).IsRequired().HasMaxLength(20);
        builder.Property(proposal => proposal.Word).IsRequired().HasMaxLength(100);
        builder.Property(proposal => proposal.Verdict).IsRequired().HasMaxLength(20);
        builder.Property(proposal => proposal.Status).IsRequired().HasMaxLength(20);
        builder.Property(proposal => proposal.CreatedAt).IsRequired();
        builder.Property(proposal => proposal.DecidedAt);
    }
}
