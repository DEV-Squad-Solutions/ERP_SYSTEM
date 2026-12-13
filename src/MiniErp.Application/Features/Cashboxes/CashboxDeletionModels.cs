using MiniErp.Domain.Enums;

namespace MiniErp.Application.Features.Cashboxes;

/// <summary>The lifecycle action a cashbox is allowed to take.</summary>
public enum CashboxDeletionAction
{
    PermanentDelete = 1,
    Archive = 2
}

/// <summary>
/// Every record linked to a cashbox, counted at the moment of the preview or
/// the action itself. Vouchers, transfers, revaluations and journal lines are
/// ledger history: any of them blocks a permanent delete. Account mappings and
/// user permissions are created with the cashbox and are removed with it.
/// </summary>
public sealed record CashboxLinkedRecordCounts(
    int VoucherCount,
    int JournalEntryLineCount,
    int TransferCount,
    int RevaluationCount,
    int UserPermissionCount,
    int AccountMappingCount);

/// <summary>One reason a permanent delete is refused, with the count behind it.</summary>
public sealed record CashboxDeletionBlocker(
    string Code,
    string Label,
    int Count);

public sealed record CashboxDeletionPreviewResponse(
    int CashboxId,
    string Code,
    string Name,
    CurrencyCode Currency,
    decimal OpeningBalance,
    decimal CurrentBalance,
    CashboxLinkedRecordCounts Counts,
    IReadOnlyList<CashboxDeletionBlocker> Blockers,
    bool CanDeletePermanently,
    CashboxDeletionAction RecommendedAction,
    int StatementRowCount);

public sealed record CashboxArchiveResponse(
    int CashboxId,
    string Code,
    string Name,
    DateTime ArchivedOn,
    int AuditId,
    CashboxLinkedRecordCounts Counts,
    IReadOnlyList<CashboxDeletionBlocker> RetainedRecords,
    int StatementRowCount,
    decimal StatementTotalReceipts,
    decimal StatementTotalPayments,
    decimal StatementClosingBalance,
    string StatementCsv);

/// <summary>
/// One archived cashbox as the archive screen shows it: who archived it and
/// when, its balance, its movement counts, and whether a permanent delete is
/// allowed now.
/// </summary>
public sealed record ArchivedCashboxResponse(
    int CashboxId,
    string Code,
    string Name,
    CurrencyCode Currency,
    decimal OpeningBalance,
    decimal BalanceAtArchive,
    decimal LedgerBalance,
    DateTime ArchivedOn,
    string ArchivedById,
    CashboxLinkedRecordCounts Counts,
    IReadOnlyList<CashboxDeletionBlocker> LiveBlockers,
    bool CanDeletePermanently,
    int StatementRowCount);
