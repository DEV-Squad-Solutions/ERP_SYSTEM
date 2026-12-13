using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MiniErp.Domain.Entities.CashManagement;

namespace MiniErp.Infrastructure.Persistence.Configurations;

public sealed class CashboxLifecycleAuditConfiguration
    : AuditableEntityConfiguration<CashboxLifecycleAudit>
{
    public override void Configure(
        EntityTypeBuilder<CashboxLifecycleAudit> builder)
    {
        base.Configure(builder);

        builder.ToTable("CashboxLifecycleAudits");
        builder.HasKey(audit => audit.Id);

        builder.Property(audit => audit.Id)
            .ValueGeneratedOnAdd();

        builder.Property(audit => audit.CompanyId)
            .IsRequired();

        builder.Property(audit => audit.CashboxId)
            .IsRequired();

        builder.Property(audit => audit.CashboxCode)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(audit => audit.CashboxName)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(audit => audit.Currency)
            .HasConversion<int>()
            .IsRequired();

        builder.Property(audit => audit.Action)
            .HasConversion<int>()
            .IsRequired();

        builder.Property(audit => audit.PerformedById)
            .HasMaxLength(450)
            .IsRequired();

        builder.Property(audit => audit.PerformedOn)
            .IsRequired();

        // Amounts are recorded exactly as they were read, including the four
        // decimals the ledger carries for transaction currency amounts.
        builder.Property(audit => audit.OpeningBalance)
            .HasPrecision(19, 4)
            .IsRequired();

        builder.Property(audit => audit.CurrentBalance)
            .HasPrecision(19, 4)
            .IsRequired();

        builder.Property(audit => audit.StatementTotalReceipts)
            .HasPrecision(19, 4)
            .IsRequired();

        builder.Property(audit => audit.StatementTotalPayments)
            .HasPrecision(19, 4)
            .IsRequired();

        builder.Property(audit => audit.StatementClosingBalance)
            .HasPrecision(19, 4)
            .IsRequired();

        // No explicit column type: the provider picks its unbounded string
        // type, which keeps the SQLite test schemas valid.

        builder.HasIndex(audit => new
        {
            audit.CompanyId,
            audit.CashboxId,
            audit.PerformedOn
        });
    }
}
