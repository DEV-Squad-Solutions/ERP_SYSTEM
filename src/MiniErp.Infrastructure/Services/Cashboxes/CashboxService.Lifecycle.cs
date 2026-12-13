using System.Data;
using static MiniErp.Application.Features.Cashboxes.CashboxErrors;
using Microsoft.EntityFrameworkCore;
using MiniErp.Application.Common.Abstractions;
using MiniErp.Application.Common.Results;
using MiniErp.Application.Features.Cashboxes;
using MiniErp.Domain.Entities.CashManagement;
using MiniErp.Domain.Enums;
using MiniErp.Infrastructure.Persistence;

namespace MiniErp.Infrastructure.Services.Cashboxes;

/// <summary>
/// Lifecycle of a cashbox beyond its editable fields: permanent delete for an
/// unused cashbox, archive for a used one, and the archive screen that can
/// restore or finally remove an archived cashbox.
/// </summary>
public sealed partial class CashboxService
{
    public async Task<Result<CashboxDeletionPreviewResponse>> PreviewDeletionAsync(
        int id,
        CancellationToken cancellationToken = default)
    {
        if (id <= 0)
        {
            return Result<CashboxDeletionPreviewResponse>.Failure(InvalidId());
        }

        var access = await EnsureLifecycleAccessAsync(cancellationToken);
        if (access.IsFailure)
        {
            return Result<CashboxDeletionPreviewResponse>.Failure(access.Errors);
        }

        var cashbox = await dbContext.Cashboxes
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(
                entity => entity.Id == id && entity.CompanyId == companyId,
                cancellationToken);
        if (cashbox is null)
        {
            return Result<CashboxDeletionPreviewResponse>.Failure(NotFound(id));
        }

        var counts = await CountLinkedRecordsAsync(id, cancellationToken);
        var blockers = BuildBlockers(counts);
        var balances = await LoadCurrentFiscalYearBalancesAsync(
            [id],
            cancellationToken,
            includeArchived: true);
        var statement = await CashboxArchiveStatement.BuildAsync(
            dbContext,
            companyId,
            cashbox,
            cancellationToken);

        return Result<CashboxDeletionPreviewResponse>.Success(
            new CashboxDeletionPreviewResponse(
                CashboxId: cashbox.Id,
                Code: cashbox.Code,
                Name: cashbox.Name,
                Currency: cashbox.Currency,
                OpeningBalance: cashbox.OpeningBalance,
                CurrentBalance: balances.GetValueOrDefault(id),
                Counts: counts,
                Blockers: blockers,
                CanDeletePermanently: blockers.Count == 0,
                RecommendedAction: blockers.Count == 0
                    ? CashboxDeletionAction.PermanentDelete
                    : CashboxDeletionAction.Archive,
                StatementRowCount: statement.RowCount));
    }

    public async Task<Result> DeletePermanentlyAsync(
        int id,
        CancellationToken cancellationToken = default)
    {
        if (id <= 0)
        {
            return Result.Failure(InvalidId());
        }

        var access = await EnsureLifecycleAccessAsync(cancellationToken);
        if (access.IsFailure)
        {
            return access;
        }

        await using var transaction = await dbContext.Database
            .BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken);

        // An archived cashbox is hidden by the soft-delete filter, so the row
        // has to be read with the filter off: the archive screen deletes from
        // the same guarded path as the cashbox list.
        var cashbox = await dbContext.Cashboxes
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                entity => entity.Id == id && entity.CompanyId == companyId,
                cancellationToken);
        if (cashbox is null)
        {
            return Result.Failure(NotFound(id));
        }

        var counts = await CountLinkedRecordsAsync(id, cancellationToken);
        var blockers = BuildBlockers(counts);
        if (blockers.Count > 0)
        {
            return Result.Failure(HasLinkedRecords(blockers));
        }

        var balances = await LoadCurrentFiscalYearBalancesAsync(
            [id],
            cancellationToken,
            includeArchived: true);

        // The cashbox's own opening-balance journal entry is part of the
        // cashbox, not a movement on it: it goes through the same posting
        // workflow the existing delete uses, so closed-year rules still apply.
        if (openingBalancePostingService is not null)
        {
            var postingResult = await openingBalancePostingService.DeleteAsync(
                JournalEntrySourceType.CashboxOpeningBalance,
                cashbox.Id,
                cancellationToken);
            if (postingResult.IsFailure)
            {
                await transaction.RollbackAsync(cancellationToken);
                dbContext.ChangeTracker.Clear();
                return Result.Failure(postingResult.Errors);
            }
        }

        // Rows created with the cashbox and meaningless without it. None of
        // them carries ledger history; the blockers above already excluded
        // every row that does.
        await dbContext.AccountMappings
            .IgnoreQueryFilters()
            .Where(mapping =>
                mapping.CompanyId == companyId &&
                mapping.MappingType == AccountingMappingType.Cashbox &&
                mapping.SourceId == cashbox.Id)
            .ExecuteDeleteAsync(cancellationToken);
        await dbContext.UserCashboxPermissions
            .IgnoreQueryFilters()
            .Where(permission =>
                permission.CompanyId == companyId &&
                permission.CashboxId == cashbox.Id)
            .ExecuteDeleteAsync(cancellationToken);

        var audit = BuildAudit(
            cashbox,
            CashboxLifecycleAction.PermanentDelete,
            counts,
            statement: null,
            balance: balances.GetValueOrDefault(id),
            performedOn: timeProvider.GetUtcNow().UtcDateTime);
        dbContext.CashboxLifecycleAudits.Add(audit);
        await dbContext.SaveChangesAsync(cancellationToken);

        dbContext.Entry(cashbox).State = EntityState.Detached;
        // The soft-delete interceptor rewrites EntityState.Deleted into a soft
        // delete, so a real row removal has to bypass the change tracker.
        var removed = await dbContext.Cashboxes
            .IgnoreQueryFilters()
            .Where(entity =>
                entity.CompanyId == companyId && entity.Id == cashbox.Id)
            .ExecuteDeleteAsync(cancellationToken);
        if (removed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();
            return Result.Failure(NotFound(id));
        }

        await transaction.CommitAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<CashboxArchiveResponse>> ArchiveAsync(
        int id,
        CancellationToken cancellationToken = default)
    {
        if (id <= 0)
        {
            return Result<CashboxArchiveResponse>.Failure(InvalidId());
        }

        var access = await EnsureLifecycleAccessAsync(cancellationToken);
        if (access.IsFailure)
        {
            return Result<CashboxArchiveResponse>.Failure(access.Errors);
        }

        await using var transaction = await dbContext.Database
            .BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken);

        var cashbox = await dbContext.Cashboxes.FirstOrDefaultAsync(
            entity => entity.Id == id && entity.CompanyId == companyId,
            cancellationToken);
        if (cashbox is null)
        {
            return Result<CashboxArchiveResponse>.Failure(NotFound(id));
        }

        var counts = await CountLinkedRecordsAsync(id, cancellationToken);
        var blockers = BuildBlockers(counts);
        var balances = await LoadCurrentFiscalYearBalancesAsync(
            [id],
            cancellationToken);
        var balance = balances.GetValueOrDefault(id);

        // The statement is captured before the cashbox leaves every screen,
        // because after the archive its own statement is no longer reachable.
        var statement = await CashboxArchiveStatement.BuildAsync(
            dbContext,
            companyId,
            cashbox,
            cancellationToken);
        var archivedOn = timeProvider.GetUtcNow().UtcDateTime;

        cashbox.IsActive = false;
        cashbox.IsDeleted = true;

        var audit = BuildAudit(
            cashbox,
            CashboxLifecycleAction.Archive,
            counts,
            statement,
            balance,
            archivedOn);
        dbContext.CashboxLifecycleAudits.Add(audit);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Result<CashboxArchiveResponse>.Success(
            new CashboxArchiveResponse(
                CashboxId: cashbox.Id,
                Code: cashbox.Code,
                Name: cashbox.Name,
                ArchivedOn: archivedOn,
                AuditId: audit.Id,
                Counts: counts,
                RetainedRecords: blockers,
                StatementRowCount: statement.RowCount,
                StatementTotalReceipts: statement.TotalReceipts,
                StatementTotalPayments: statement.TotalPayments,
                StatementClosingBalance: statement.ClosingBalance,
                StatementCsv: statement.Csv));
    }

    public async Task<Result<IReadOnlyList<ArchivedCashboxResponse>>> GetArchivedAsync(
        CancellationToken cancellationToken = default)
    {
        var access = await EnsureLifecycleAccessAsync(cancellationToken);
        if (access.IsFailure)
        {
            return Result<IReadOnlyList<ArchivedCashboxResponse>>.Failure(
                access.Errors);
        }

        var archived = await dbContext.Cashboxes
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(entity => entity.CompanyId == companyId && entity.IsDeleted)
            .OrderByDescending(entity => entity.DeletedOn)
            .ThenByDescending(entity => entity.Id)
            .ToListAsync(cancellationToken);

        var response = new List<ArchivedCashboxResponse>(archived.Count);
        foreach (var cashbox in archived)
        {
            response.Add(
                await BuildArchivedResponseAsync(cashbox, cancellationToken));
        }

        return Result<IReadOnlyList<ArchivedCashboxResponse>>.Success(response);
    }

    public async Task<Result<ArchivedCashboxResponse>> RestoreAsync(
        int id,
        CancellationToken cancellationToken = default)
    {
        if (id <= 0)
        {
            return Result<ArchivedCashboxResponse>.Failure(InvalidId());
        }

        var access = await EnsureLifecycleAccessAsync(cancellationToken);
        if (access.IsFailure)
        {
            return Result<ArchivedCashboxResponse>.Failure(access.Errors);
        }

        await using var transaction = await dbContext.Database
            .BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken);

        var cashbox = await dbContext.Cashboxes
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                entity => entity.Id == id && entity.CompanyId == companyId,
                cancellationToken);
        if (cashbox is null || !cashbox.IsDeleted)
        {
            return Result<ArchivedCashboxResponse>.Failure(NotFound(id));
        }

        // A live cashbox may have taken the name while this one was archived;
        // the unique index would otherwise reject the restore at save time.
        var duplicateErrors = await FindDuplicateAsync(
            cashbox,
            excludedId: cashbox.Id,
            cancellationToken);
        if (duplicateErrors.Count > 0)
        {
            return Result<ArchivedCashboxResponse>.Failure(duplicateErrors);
        }

        var counts = await CountLinkedRecordsAsync(id, cancellationToken);
        var balances = await LoadCurrentFiscalYearBalancesAsync(
            [id],
            cancellationToken,
            includeArchived: true);
        var balance = balances.GetValueOrDefault(id);

        // The archived row was updated by the archive itself, and the stored
        // row version is the only value an update can match.
        var storedRowVersion = await dbContext.Cashboxes
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(entity => entity.Id == cashbox.Id && entity.CompanyId == companyId)
            .Select(entity => entity.RowVersion)
            .SingleAsync(cancellationToken);
        var entry = dbContext.Entry(cashbox);
        entry.Property(entity => entity.RowVersion).OriginalValue = storedRowVersion;

        cashbox.IsDeleted = false;
        cashbox.IsActive = true;
        cashbox.DeletedById = null;
        cashbox.DeletedOn = null;
        cashbox.DeletedByPc = null;

        var audit = BuildAudit(
            cashbox,
            CashboxLifecycleAction.Restore,
            counts,
            statement: null,
            balance: balance,
            performedOn: timeProvider.GetUtcNow().UtcDateTime);
        dbContext.CashboxLifecycleAudits.Add(audit);
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Result<ArchivedCashboxResponse>.Success(
            await BuildArchivedResponseAsync(cashbox, cancellationToken));
    }

    private async Task<Result> EnsureLifecycleAccessAsync(
        CancellationToken cancellationToken)
    {
        var access = await CashboxPermissionGuard.ScopeAsync(
            cashboxAccessService,
            cancellationToken);
        if (access.IsFailure)
        {
            return Result.Failure(access.Errors);
        }

        // Deleting, archiving and restoring are whole-company operations: a
        // cashbox-scoped user cannot reach them.
        return access.Value.HasAllCashboxes
            ? Result.Success()
            : Result.Failure(CashboxPermissionGuard.Forbidden());
    }

    private async Task<ArchivedCashboxResponse> BuildArchivedResponseAsync(
        Cashbox cashbox,
        CancellationToken cancellationToken)
    {
        var counts = await CountLinkedRecordsAsync(
            cashbox.Id,
            cancellationToken);
        var balances = await LoadCurrentFiscalYearBalancesAsync(
            [cashbox.Id],
            cancellationToken,
            includeArchived: true);
        var archiveAudit = await dbContext.CashboxLifecycleAudits
            .AsNoTracking()
            .Where(audit =>
                audit.CompanyId == companyId &&
                audit.CashboxId == cashbox.Id &&
                audit.Action == CashboxLifecycleAction.Archive)
            .OrderByDescending(audit => audit.PerformedOn)
            .ThenByDescending(audit => audit.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return new ArchivedCashboxResponse(
            CashboxId: cashbox.Id,
            Code: cashbox.Code,
            Name: cashbox.Name,
            Currency: cashbox.Currency,
            OpeningBalance: cashbox.OpeningBalance,
            BalanceAtArchive: archiveAudit?.CurrentBalance ?? 0m,
            LedgerBalance: balances.GetValueOrDefault(cashbox.Id),
            ArchivedOn: archiveAudit?.PerformedOn ?? cashbox.DeletedOn ?? default,
            ArchivedById: archiveAudit?.PerformedById
                ?? cashbox.DeletedById
                ?? string.Empty,
            Counts: counts,
            LiveBlockers: BuildBlockers(counts),
            CanDeletePermanently: BuildBlockers(counts).Count == 0,
            StatementRowCount: archiveAudit?.StatementRowCount ?? 0);
    }

    private async Task<CashboxLinkedRecordCounts> CountLinkedRecordsAsync(
        int cashboxId,
        CancellationToken cancellationToken)
    {
        // Soft-deleted vouchers, transfers and revaluations still hold the
        // foreign key to the cashbox, so every row counts, deleted or not.
        var voucherCount = await dbContext.CashVouchers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(
                voucher =>
                    voucher.CompanyId == companyId &&
                    voucher.CashboxId == cashboxId,
                cancellationToken);

        // The cashbox's own opening-balance entry is removed with it, so it is
        // not counted as a blocking journal entry. Both halves are counted
        // separately so the subtraction stays obvious.
        var liveJournalLineCount = await dbContext.JournalEntryLines
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(
                line =>
                    line.CompanyId == companyId &&
                    !line.IsDeleted &&
                    line.PartyType == JournalPartyType.Cashbox &&
                    line.PartyId == cashboxId,
                cancellationToken);
        var ownOpeningLineCount = await dbContext.JournalEntryLines
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(
                line =>
                    line.CompanyId == companyId &&
                    !line.IsDeleted &&
                    line.PartyType == JournalPartyType.Cashbox &&
                    line.PartyId == cashboxId &&
                    line.JournalEntry.SourceType ==
                        JournalEntrySourceType.CashboxOpeningBalance &&
                    line.JournalEntry.SourceId == cashboxId,
                cancellationToken);
        var journalEntryLineCount = liveJournalLineCount - ownOpeningLineCount;

        var transferCount = await dbContext.CashboxTransfers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(
                transfer =>
                    transfer.CompanyId == companyId &&
                    (transfer.SourceCashboxId == cashboxId ||
                     transfer.DestinationCashboxId == cashboxId),
                cancellationToken);

        var revaluationCount = await dbContext.CashboxRevaluations
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(
                revaluation =>
                    revaluation.CompanyId == companyId &&
                    revaluation.CashboxId == cashboxId,
                cancellationToken);

        var userPermissionCount = await dbContext.UserCashboxPermissions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(
                permission =>
                    permission.CompanyId == companyId &&
                    permission.CashboxId == cashboxId,
                cancellationToken);

        var accountMappingCount = await dbContext.AccountMappings
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(
                mapping =>
                    mapping.CompanyId == companyId &&
                    mapping.MappingType == AccountingMappingType.Cashbox &&
                    mapping.SourceId == cashboxId,
                cancellationToken);

        return new CashboxLinkedRecordCounts(
            VoucherCount: voucherCount,
            JournalEntryLineCount: journalEntryLineCount,
            TransferCount: transferCount,
            RevaluationCount: revaluationCount,
            UserPermissionCount: userPermissionCount,
            AccountMappingCount: accountMappingCount);
    }

    private static IReadOnlyList<CashboxDeletionBlocker> BuildBlockers(
        CashboxLinkedRecordCounts counts)
    {
        var blockers = new List<CashboxDeletionBlocker>();
        if (counts.VoucherCount > 0)
        {
            blockers.Add(new CashboxDeletionBlocker(
                Code: "Cashboxes.Blockers.Vouchers",
                Label: "سندات نقدية",
                Count: counts.VoucherCount));
        }

        if (counts.JournalEntryLineCount > 0)
        {
            blockers.Add(new CashboxDeletionBlocker(
                Code: "Cashboxes.Blockers.JournalEntries",
                Label: "قيود محاسبية",
                Count: counts.JournalEntryLineCount));
        }

        if (counts.TransferCount > 0)
        {
            blockers.Add(new CashboxDeletionBlocker(
                Code: "Cashboxes.Blockers.Transfers",
                Label: "تحويلات بين الخزائن",
                Count: counts.TransferCount));
        }

        if (counts.RevaluationCount > 0)
        {
            blockers.Add(new CashboxDeletionBlocker(
                Code: "Cashboxes.Blockers.Revaluations",
                Label: "عمليات إعادة تقييم",
                Count: counts.RevaluationCount));
        }

        return blockers;
    }

    private CashboxLifecycleAudit BuildAudit(
        Cashbox cashbox,
        CashboxLifecycleAction action,
        CashboxLinkedRecordCounts counts,
        CashboxArchiveStatement.Snapshot? statement,
        decimal balance,
        DateTime performedOn)
    {
        var user = currentUserService?.GetUserId();

        return new CashboxLifecycleAudit
        {
            CompanyId = companyId,
            CashboxId = cashbox.Id,
            CashboxCode = cashbox.Code,
            CashboxName = cashbox.Name,
            Currency = cashbox.Currency,
            Action = action,
            PerformedById = user is { IsSuccess: true }
                ? user.Value.ToString()
                : "system",
            PerformedOn = performedOn,
            OpeningBalance = cashbox.OpeningBalance,
            CurrentBalance = balance,
            VoucherCount = counts.VoucherCount,
            JournalEntryLineCount = counts.JournalEntryLineCount,
            TransferCount = counts.TransferCount,
            RevaluationCount = counts.RevaluationCount,
            UserPermissionCount = counts.UserPermissionCount,
            AccountMappingCount = counts.AccountMappingCount,
            StatementRowCount = statement?.RowCount ?? 0,
            StatementTotalReceipts = statement?.TotalReceipts ?? 0m,
            StatementTotalPayments = statement?.TotalPayments ?? 0m,
            StatementClosingBalance = statement?.ClosingBalance ?? 0m,
            StatementCsv = statement?.Csv
        };
    }
}
