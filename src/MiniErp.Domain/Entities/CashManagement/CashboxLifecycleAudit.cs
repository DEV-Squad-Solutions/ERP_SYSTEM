using MiniErp.Domain.Common.Entities;
using MiniErp.Domain.Enums;

namespace MiniErp.Domain.Entities.CashManagement;

/// <summary>
/// One row per permanent delete or archive of a cashbox. It carries the
/// identity of the cashbox, who did it and when, the counts that were read at
/// that moment, and (for an archive) the statement captured before the cashbox
/// left every screen. It deliberately holds no foreign key to
/// <see cref="Cashbox"/> so the record survives a permanent delete.
/// </summary>
public sealed class CashboxLifecycleAudit : AuditableEntity
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    public int CashboxId { get; set; }

    public string CashboxCode { get; set; } = string.Empty;

    public string CashboxName { get; set; } = string.Empty;

    public CurrencyCode Currency { get; set; }

    public CashboxLifecycleAction Action { get; set; }

    public string PerformedById { get; set; } = string.Empty;

    public DateTime PerformedOn { get; set; }

    public decimal OpeningBalance { get; set; }

    public decimal CurrentBalance { get; set; }

    public int VoucherCount { get; set; }

    public int JournalEntryLineCount { get; set; }

    public int TransferCount { get; set; }

    public int RevaluationCount { get; set; }

    public int UserPermissionCount { get; set; }

    public int AccountMappingCount { get; set; }

    public int StatementRowCount { get; set; }

    public decimal StatementTotalReceipts { get; set; }

    public decimal StatementTotalPayments { get; set; }

    public decimal StatementClosingBalance { get; set; }

    public string? StatementCsv { get; set; }
}
