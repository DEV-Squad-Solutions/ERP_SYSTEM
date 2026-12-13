using Microsoft.EntityFrameworkCore;
using MiniErp.Application.Common.Abstractions;
using MiniErp.Application.Common.Mappings;
using MiniErp.Application.Common.Models;
using MiniErp.Application.Common.Results;
using MiniErp.Application.Features.Cashboxes;
using MiniErp.Application.Features.Statements;
using MiniErp.Domain.Enums;
using MiniErp.Infrastructure;
using MiniErp.Infrastructure.Services.Cashboxes;
using MiniErp.Infrastructure.Services.Pagination;

namespace MiniErp.Tests.CashManagement;

public sealed class CashboxLifecycleTests
{
    private static readonly Guid ActorId =
        Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static readonly DateOnly PeriodStart = new(2026, 1, 1);

    private static readonly DateOnly PeriodEnd = new(2026, 12, 31);

    static CashboxLifecycleTests() =>
        MappingConfiguration.Register(typeof(InfrastructureAssemblyMarker).Assembly);

    [Fact]
    public async Task EmptyCashbox_PermanentDelete_RemovesItFromEveryReadPath()
    {
        await using var database = await CashManagementTestDatabase.CreateAsync();
        var service = CreateService(database);
        var created = await service.AddAsync(new CashboxRequest(
            Name: "Empty Box",
            Currency: CurrencyCode.EGP,
            OpeningBalance: 0m,
            IsActive: true,
            Notes: null));
        Assert.True(created.IsSuccess, created.IsFailure ? created.Error.Code : null);
        var cashboxId = created.Value.Id;

        var preview = await service.PreviewDeletionAsync(cashboxId);

        Assert.True(preview.IsSuccess, preview.IsFailure ? preview.Error.Code : null);
        Assert.True(preview.Value.CanDeletePermanently);
        Assert.Empty(preview.Value.Blockers);
        Assert.Equal(CashboxDeletionAction.PermanentDelete, preview.Value.RecommendedAction);
        Assert.Equal(0, preview.Value.Counts.VoucherCount);
        Assert.Equal(0, preview.Value.Counts.JournalEntryLineCount);

        var deleted = await service.DeletePermanentlyAsync(cashboxId);

        Assert.True(deleted.IsSuccess, deleted.IsFailure ? deleted.Error.Code : null);
        Assert.True((await service.GetByIdAsync(cashboxId)).IsFailure);
        var list = await service.GetAllAsync(new PaginationRequest());
        Assert.True(list.IsSuccess);
        Assert.DoesNotContain(list.Value.Items, row => row.Id == cashboxId);
        var select = await service.GetSelectAsync();
        Assert.True(select.IsSuccess);
        Assert.DoesNotContain(select.Value, row => row.Id == cashboxId);
        Assert.False(await database.Context.Cashboxes
            .IgnoreQueryFilters()
            .AnyAsync(row => row.Id == cashboxId));

        var audit = await database.Context.CashboxLifecycleAudits
            .AsNoTracking()
            .SingleAsync(row => row.CashboxId == cashboxId);
        Assert.Equal(CashboxLifecycleAction.PermanentDelete, audit.Action);
        Assert.Equal("Empty Box", audit.CashboxName);
        Assert.Equal(created.Value.Code, audit.CashboxCode);
        Assert.Equal(ActorId.ToString(), audit.PerformedById);
        Assert.Equal(0, audit.VoucherCount);
        Assert.Equal(0, audit.JournalEntryLineCount);
        Assert.Equal(0, audit.TransferCount);
        Assert.Equal(0, audit.RevaluationCount);
        Assert.Equal(0m, audit.CurrentBalance);
    }

    [Fact]
    public async Task UsedCashbox_PermanentDelete_IsRefusedWithItsBlockersAndKeepsTheLedger()
    {
        await using var database = await CashManagementTestDatabase.CreateAsync();
        await SeedPostedVoucherAsync(
            database,
            voucherId: 9001,
            cashboxId: 1,
            direction: CashDirection.Receipt,
            amount: 250m);
        await SeedManualEntryAsync(database, journalEntryId: 9002, cashboxId: 1, debit: 100m);
        var service = CreateService(database);
        var journalLinesBefore = await database.Context.JournalEntryLines
            .IgnoreQueryFilters()
            .CountAsync();

        var preview = await service.PreviewDeletionAsync(1);

        Assert.True(preview.IsSuccess, preview.IsFailure ? preview.Error.Code : null);
        Assert.False(preview.Value.CanDeletePermanently);
        Assert.Equal(CashboxDeletionAction.Archive, preview.Value.RecommendedAction);
        Assert.Contains(
            preview.Value.Blockers,
            blocker => blocker.Code == "Cashboxes.Blockers.Vouchers" && blocker.Count == 1);
        Assert.Contains(
            preview.Value.Blockers,
            blocker => blocker.Code == "Cashboxes.Blockers.JournalEntries" && blocker.Count == 2);

        var refused = await service.DeletePermanentlyAsync(1);

        Assert.True(refused.IsFailure);
        Assert.Equal("Cashboxes.HasLinkedRecords", refused.Error.Code);
        Assert.Equal(ErrorType.Conflict, refused.Error.Type);
        Assert.Contains("سندات نقدية", refused.Error.Description);
        Assert.Contains("قيود محاسبية", refused.Error.Description);
        Assert.Contains("أرشِف", refused.Error.Description);

        database.Context.ChangeTracker.Clear();
        var retained = await service.GetByIdAsync(1);
        Assert.True(retained.IsSuccess);
        Assert.Equal(1, await database.Context.CashVouchers.CountAsync(row => row.Id == 9001));
        Assert.Equal(
            journalLinesBefore,
            await database.Context.JournalEntryLines.IgnoreQueryFilters().CountAsync());
        // The cashbox opening row, the voucher row and the manual row all
        // still resolve after the refusal.
        Assert.Equal(
            3,
            await database.Context.JournalEntryLines
                .CountAsync(line => line.PartyId == 1 && line.PartyType == JournalPartyType.Cashbox));
    }

    [Fact]
    public async Task Archive_HidesTheCashboxEverywhereAndCapturesItsStatement()
    {
        await using var database = await CashManagementTestDatabase.CreateAsync();
        await SeedPostedVoucherAsync(
            database,
            voucherId: 9101,
            cashboxId: 2,
            direction: CashDirection.Payment,
            amount: 300m);
        var service = CreateService(database);
        var statementService = database.CreateStatementService(companyId: 1);
        var trialBalanceBefore = await statementService.GetOperationalTrialBalanceAsync(
            new OperationalTrialBalanceFilterRequest(
                FromDate: PeriodStart,
                ToDate: PeriodEnd,
                Category: OperationalTrialBalanceCategory.Cashbox));
        Assert.True(
            trialBalanceBefore.IsSuccess,
            trialBalanceBefore.IsFailure ? trialBalanceBefore.Error.Code : null);
        var balanceBefore = await service.GetByIdAsync(2);
        Assert.Equal(200m, balanceBefore.Value.CurrentBalance);

        var archived = await service.ArchiveAsync(2);

        Assert.True(archived.IsSuccess, archived.IsFailure ? archived.Error.Code : null);
        Assert.Equal(2, archived.Value.StatementRowCount);
        Assert.Equal(500m, archived.Value.StatementTotalReceipts);
        Assert.Equal(300m, archived.Value.StatementTotalPayments);
        Assert.Equal(200m, archived.Value.StatementClosingBalance);
        Assert.Contains("JE-OPEN-CB-2", archived.Value.StatementCsv);
        Assert.Contains("2026-08-01", archived.Value.StatementCsv);
        Assert.Equal(1, archived.Value.Counts.VoucherCount);
        Assert.Equal(1, archived.Value.Counts.JournalEntryLineCount);

        Assert.True((await service.GetByIdAsync(2)).IsFailure);
        var list = await service.GetAllAsync(new PaginationRequest());
        Assert.DoesNotContain(list.Value.Items, row => row.Id == 2);
        var select = await service.GetSelectAsync();
        Assert.DoesNotContain(select.Value, row => row.Id == 2);

        var archivedList = await service.GetArchivedAsync();
        Assert.True(archivedList.IsSuccess);
        var row = Assert.Single(archivedList.Value, item => item.CashboxId == 2);
        Assert.Equal("Second Cashbox", row.Name);
        Assert.Equal(200m, row.BalanceAtArchive);
        Assert.Equal(200m, row.LedgerBalance);
        Assert.Equal(ActorId.ToString(), row.ArchivedById);
        Assert.Equal(1, row.Counts.VoucherCount);
        Assert.Equal(2, row.StatementRowCount);
        Assert.False(row.CanDeletePermanently);

        // The ledger is untouched: the same report totals come back after the
        // cashbox left every screen.
        var trialBalanceAfter = await statementService.GetOperationalTrialBalanceAsync(
            new OperationalTrialBalanceFilterRequest(
                FromDate: PeriodStart,
                ToDate: PeriodEnd,
                Category: OperationalTrialBalanceCategory.Cashbox));
        Assert.True(trialBalanceAfter.IsSuccess);
        Assert.Equal(
            trialBalanceBefore.Value.Totals.ClosingDebit,
            trialBalanceAfter.Value.Totals.ClosingDebit);
        Assert.Equal(
            trialBalanceBefore.Value.Totals.ClosingCredit,
            trialBalanceAfter.Value.Totals.ClosingCredit);
        Assert.Equal(
            2,
            await database.Context.JournalEntryLines
                .CountAsync(line => line.PartyId == 2 && line.PartyType == JournalPartyType.Cashbox));

        var audit = await database.Context.CashboxLifecycleAudits
            .AsNoTracking()
            .SingleAsync(entry => entry.CashboxId == 2);
        Assert.Equal(CashboxLifecycleAction.Archive, audit.Action);
        Assert.Equal(archived.Value.AuditId, audit.Id);
        Assert.Equal(200m, audit.CurrentBalance);
        Assert.Equal(200m, audit.StatementClosingBalance);
        Assert.Equal(1, audit.VoucherCount);
        Assert.Equal(1, audit.JournalEntryLineCount);
        Assert.Contains("JE-OPEN-CB-2", audit.StatementCsv);
    }

    [Fact]
    public async Task Restore_ReturnsTheCashboxToPickersWithItsBalance()
    {
        await using var database = await CashManagementTestDatabase.CreateAsync();
        await SeedPostedVoucherAsync(
            database,
            voucherId: 9201,
            cashboxId: 2,
            direction: CashDirection.Payment,
            amount: 300m);
        var service = CreateService(database);
        var archived = await service.ArchiveAsync(2);
        Assert.True(archived.IsSuccess, archived.IsFailure ? archived.Error.Code : null);
        Assert.DoesNotContain((await service.GetSelectAsync()).Value, row => row.Id == 2);

        var restored = await service.RestoreAsync(2);

        Assert.True(restored.IsSuccess, restored.IsFailure ? restored.Error.Code : null);
        Assert.Equal(200m, restored.Value.LedgerBalance);
        var select = await service.GetSelectAsync();
        Assert.Contains(select.Value, row => row.Id == 2 && row.CurrentBalance == 200m);
        var reloaded = await service.GetByIdAsync(2);
        Assert.True(reloaded.IsSuccess);
        Assert.True(reloaded.Value.IsActive);
        Assert.Equal(200m, reloaded.Value.CurrentBalance);
        Assert.DoesNotContain(
            (await service.GetArchivedAsync()).Value,
            row => row.CashboxId == 2);

        var actions = await database.Context.CashboxLifecycleAudits
            .AsNoTracking()
            .Where(entry => entry.CashboxId == 2)
            .OrderBy(entry => entry.Id)
            .Select(entry => entry.Action)
            .ToListAsync();
        Assert.Equal(
            new[] { CashboxLifecycleAction.Archive, CashboxLifecycleAction.Restore },
            actions);
    }

    [Fact]
    public async Task DeleteFromArchive_IsRefusedWhileTheLedgerStillReferencesIt()
    {
        await using var database = await CashManagementTestDatabase.CreateAsync();
        await SeedPostedVoucherAsync(
            database,
            voucherId: 9301,
            cashboxId: 2,
            direction: CashDirection.Receipt,
            amount: 100m);
        var service = CreateService(database);
        Assert.True((await service.ArchiveAsync(2)).IsSuccess);

        var refused = await service.DeletePermanentlyAsync(2);

        Assert.True(refused.IsFailure);
        Assert.Equal("Cashboxes.HasLinkedRecords", refused.Error.Code);
        Assert.Contains("سندات نقدية", refused.Error.Description);
        database.Context.ChangeTracker.Clear();
        var archivedList = await service.GetArchivedAsync();
        Assert.Contains(archivedList.Value, row => row.CashboxId == 2);
        Assert.False(await database.Context.Cashboxes.AnyAsync(row => row.Id == 2));
        Assert.True(await database.Context.Cashboxes
            .IgnoreQueryFilters()
            .AnyAsync(row => row.Id == 2 && row.IsDeleted));
        Assert.Equal(1, await database.Context.CashVouchers.CountAsync(row => row.CashboxId == 2));
    }

    [Fact]
    public async Task DeleteFromArchive_WithoutLiveEntries_RemovesItAndRecordsBothActions()
    {
        await using var database = await CashManagementTestDatabase.CreateAsync();
        var service = CreateService(database);
        var created = await service.AddAsync(new CashboxRequest(
            Name: "Archived Then Removed",
            Currency: CurrencyCode.EGP,
            OpeningBalance: 0m,
            IsActive: true,
            Notes: null));
        Assert.True(created.IsSuccess, created.IsFailure ? created.Error.Code : null);
        var cashboxId = created.Value.Id;
        Assert.True((await service.ArchiveAsync(cashboxId)).IsSuccess);
        Assert.Contains(
            (await service.GetArchivedAsync()).Value,
            row => row.CashboxId == cashboxId);

        var deleted = await service.DeletePermanentlyAsync(cashboxId);

        Assert.True(deleted.IsSuccess, deleted.IsFailure ? deleted.Error.Code : null);
        Assert.DoesNotContain(
            (await service.GetArchivedAsync()).Value,
            row => row.CashboxId == cashboxId);
        Assert.False(await database.Context.Cashboxes
            .IgnoreQueryFilters()
            .AnyAsync(row => row.Id == cashboxId));
        var actions = await database.Context.CashboxLifecycleAudits
            .AsNoTracking()
            .Where(entry => entry.CashboxId == cashboxId)
            .OrderBy(entry => entry.Id)
            .Select(entry => entry.Action)
            .ToListAsync();
        Assert.Equal(
            new[]
            {
                CashboxLifecycleAction.Archive,
                CashboxLifecycleAction.PermanentDelete
            },
            actions);
    }

    [Fact]
    public async Task CashboxScopedUser_CannotDeleteOrArchive()
    {
        await using var database = await CashManagementTestDatabase.CreateAsync();
        var service = database.CreateCashboxService(
            companyId: 1,
            cashboxAccessService: new ScopedCashboxAccess([1]),
            currentUserService: new FixedCurrentUserService(ActorId));

        var preview = await service.PreviewDeletionAsync(1);
        var refusedDelete = await service.DeletePermanentlyAsync(1);
        var refusedArchive = await service.ArchiveAsync(1);
        var refusedList = await service.GetArchivedAsync();

        Assert.True(preview.IsFailure);
        Assert.Equal("Cashboxes.AccessDenied", preview.Error.Code);
        Assert.Equal("Cashboxes.AccessDenied", refusedDelete.Error.Code);
        Assert.Equal("Cashboxes.AccessDenied", refusedArchive.Error.Code);
        Assert.True(refusedList.IsFailure);
        Assert.True(await database.Context.Cashboxes.AnyAsync(row => row.Id == 1));
    }

    private static CashboxService CreateService(
        CashManagementTestDatabase database) =>
        database.CreateCashboxService(
            companyId: 1,
            currentUserService: new FixedCurrentUserService(ActorId));

    private static Task SeedManualEntryAsync(
        CashManagementTestDatabase database,
        int journalEntryId,
        int cashboxId,
        decimal debit) =>
        database.SeedPostedJournalEntryAsync(
            journalEntryId: journalEntryId,
            entryNumber: "MANUAL-" + journalEntryId,
            entryDate: new DateOnly(2026, 8, 1),
            entryType: JournalEntryType.Manual,
            sourceType: null,
            sourceId: null,
            sourceNumber: null,
            lines:
            [
                new CashManagementTestDatabase.JournalEntryLineSeed(
                    AccountId: 100,
                    PartyType: JournalPartyType.Cashbox,
                    PartyId: cashboxId,
                    Debit: debit,
                    Credit: 0m,
                    Currency: CurrencyCode.EGP,
                    ExchangeRate: 1m,
                    TransactionDebit: debit,
                    TransactionCredit: 0m,
                    Description: "Manual adjustment")
            ]);

    private static async Task SeedPostedVoucherAsync(
        CashManagementTestDatabase database,
        int voucherId,
        int cashboxId,
        CashDirection direction,
        decimal amount)
    {
        await database.Context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO CashVouchers (
                Id, CompanyId, FiscalYearId, VoucherNumber, VoucherDate,
                Direction, CashboxId, PartyType, Amount, Currency, ExchangeRate,
                BaseAmount, IsPosted, LastModifiedAt, CreatedById, CreatedOn,
                CreatedByPc, IsDeleted)
            VALUES (
                {voucherId}, 1, 1, {"CV-" + voucherId}, '2026-08-01',
                {(int)direction}, {cashboxId}, 1, {amount}, 1, 1, {amount}, 1,
                '2026-08-01', 'test', '2026-08-01', 'test', 0);
            """);

        var debit = direction == CashDirection.Receipt ? amount : 0m;
        var credit = direction == CashDirection.Receipt ? 0m : amount;
        await database.SeedPostedJournalEntryAsync(
            journalEntryId: voucherId + 100_000,
            entryNumber: "JV-" + voucherId,
            entryDate: new DateOnly(2026, 8, 1),
            entryType: JournalEntryType.Manual,
            sourceType: JournalEntrySourceType.CashVoucher,
            sourceId: voucherId,
            sourceNumber: "CV-" + voucherId,
            lines:
            [
                new CashManagementTestDatabase.JournalEntryLineSeed(
                    AccountId: 100,
                    PartyType: JournalPartyType.Cashbox,
                    PartyId: cashboxId,
                    Debit: debit,
                    Credit: credit,
                    Currency: CurrencyCode.EGP,
                    ExchangeRate: 1m,
                    TransactionDebit: debit,
                    TransactionCredit: credit,
                    Description: "Cash voucher " + voucherId)
            ]);
    }

    private sealed class FixedCurrentUserService(Guid userId) : ICurrentUserService
    {
        public Result<Guid> GetUserId() => Result<Guid>.Success(userId);
    }

    private sealed class ScopedCashboxAccess(int[] cashboxIds) : ICashboxAccessService
    {
        public Task<Result<CashboxAccessScope>> GetScopeAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<CashboxAccessScope>.Success(
                new CashboxAccessScope(
                    HasAllCashboxes: false,
                    ViewCashboxIds: cashboxIds,
                    ExecuteCashboxIds: cashboxIds)));

        public Task<Result> EnsureViewAsync(
            int cashboxId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> EnsureExecuteAsync(
            int cashboxId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success());
    }
}

