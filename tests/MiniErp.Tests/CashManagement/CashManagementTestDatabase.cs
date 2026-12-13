using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniErp.Application.Common.Abstractions;
using MiniErp.Application.Features.CashVouchers;
using MiniErp.Application.Features.ExchangeRates;
using MiniErp.Infrastructure.Persistence;
using MiniErp.Infrastructure.Persistence.Interceptors;
using MiniErp.Infrastructure.Services.Cashboxes;
using MiniErp.Infrastructure.Services.CashboxTransfers;
using MiniErp.Infrastructure.Services.CashMovementTypes;
using MiniErp.Infrastructure.Services.CashVouchers;
using MiniErp.Infrastructure.Services.AccountMappings;
using MiniErp.Infrastructure.Services.DriverTrips;
using MiniErp.Infrastructure.Services.JournalEntries;
using MiniErp.Infrastructure.Services.Pagination;
using MiniErp.Infrastructure.Services.Statements;
using MiniErp.Infrastructure.Services.CashboxRevaluations;
using MiniErp.Infrastructure.Services.FiscalYears;
using MiniErp.Infrastructure.Services.MonetaryAccountRevaluations;
using MiniErp.Domain.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using MiniErp.Tests.TestDoubles;

namespace MiniErp.Tests.CashManagement;

internal sealed class CashManagementTestDatabase : IAsyncDisposable
{
    private CashManagementTestDatabase(
        SqliteConnection connection,
        DbContextOptions<ApplicationDbContext> options,
        ApplicationDbContext context)
    {
        Connection = connection;
        Options = options;
        Context = context;
    }

    private SqliteConnection Connection { get; }

    private DbContextOptions<ApplicationDbContext> Options { get; }

    public ApplicationDbContext Context { get; }

    public Task ConfigurePaymentPostingAsync() =>
        Context.Database.ExecuteSqlRawAsync(
            """
            UPDATE Accounts SET ParentAccountId = 50 WHERE Id = 2;
            INSERT INTO Accounts (
                Id, CompanyId, Code, Name, ParentAccountId, AccountType,
                NormalBalance, IsPosting, IsActive, IsDeleted)
            VALUES
                (110, 1, '1200', 'Customer Control', 50, 1, 1, 1, 1, 0),
                (111, 1, '2100', 'Supplier Control', 50, 2, 2, 1, 1, 0);
            INSERT INTO AccountMappings (
                CompanyId, FiscalYearId, MappingType, SourceId, AccountId,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 9, NULL, 110, 'test', '2026-01-01', 'test', 0),
                (1, 1, 10, NULL, 111, 'test', '2026-01-01', 'test', 0);
            """);

    public Task ConfigureSeparateFiscalYearsAsync() =>
        Context.Database.ExecuteSqlRawAsync(
            """
            UPDATE FiscalYears
            SET Name = '2025', StartDate = '2025-01-01',
                EndDate = '2025-12-31', Status = 2, IsCurrent = 0
            WHERE Id = 1;

            INSERT INTO FiscalYears (
                Id, CompanyId, Name, StartDate, EndDate, Status,
                IsCurrent, RowVersion, CreatedById, CreatedOn,
                CreatedByPc, IsDeleted)
            VALUES (
                100, 1, '2026', '2026-01-01', '2026-12-31', 1,
                1, randomblob(8), 'test', '2026-01-01', 'test', 0);

            UPDATE DriverTrips
            SET FiscalYearId = 1, TripDate = '2025-07-20'
            WHERE Id = 1;

            UPDATE DriverTrips
            SET FiscalYearId = 100, TripDate = '2026-07-21'
            WHERE Id = 2;
            """);

    public static async Task<CashManagementTestDatabase> CreateAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var interceptor = new AuditableEntityInterceptor(
            new HttpContextAccessor(),
            TimeProvider.System);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(interceptor)
            .Options;
        var context = new ApplicationDbContext(options);

        await CreateSchemaAsync(context);
        await SeedAsync(context);
        await TestFiscalYearSchema.EnsureAsync(context);
        context.ChangeTracker.Clear();

        return new CashManagementTestDatabase(
            connection,
            options,
            context);
    }

    public ApplicationDbContext CreateAdditionalContext() => new(Options);

    public CashboxService CreateCashboxService(
        int companyId,
        ApplicationDbContext? context = null,
        ICashboxAccessService? cashboxAccessService = null,
        ICurrentUserService? currentUserService = null) =>
        new(
            context ?? Context,
            new PaginationService(),
            new TestCurrentCompanyContext(companyId),
            new MiniErp.Tests.TestExchangeRateResolver(),
            TimeProvider.System,
            cashboxAccessService: cashboxAccessService,
            currentUserService: currentUserService);

    public CashMovementTypeService CreateMovementTypeService(
        int companyId,
        ApplicationDbContext? context = null) =>
        new(
            context ?? Context,
            new PaginationService(),
            new TestCurrentCompanyContext(companyId));

    public CashboxTransferService CreateCashboxTransferService(
        int companyId,
        ApplicationDbContext? context = null,
        bool postToLedger = false,
        ICashboxAccessService? cashboxAccessService = null)
    {
        var serviceContext = context ?? Context;
        var companyContext = new TestCurrentCompanyContext(companyId);
        return new CashboxTransferService(
            serviceContext,
            new PaginationService(),
            companyContext,
            new MiniErp.Tests.TestExchangeRateResolver(),
            TimeProvider.System,
            new FiscalYearQueryScopeResolver(
                serviceContext,
                companyContext),
            new FiscalYearPeriodGuard(
                serviceContext,
                companyContext),
            cashboxTransferPostingService: postToLedger
                ? new CashboxTransferPostingService(
                    serviceContext,
                    companyContext,
                    new AccountMappingResolver(serviceContext, companyContext),
                    new AutomaticPostingService(
                        serviceContext,
                        companyContext,
                        TimeProvider.System,
                        NullLogger<AutomaticPostingService>.Instance))
                : null,
            cashboxAccessService: cashboxAccessService);
    }

    public CashVoucherService CreateVoucherService(
        int companyId,
        ApplicationDbContext? context = null,
        ICashVoucherPostingService? postingService = null,
        IExchangeRateResolver? exchangeRateResolver = null,
        ICashboxAccessService? cashboxAccessService = null)
    {
        var serviceContext = context ?? Context;
        var companyContext = new TestCurrentCompanyContext(companyId);
        return new CashVoucherService(
            serviceContext,
            new PaginationService(),
            companyContext,
            exchangeRateResolver ?? new MiniErp.Tests.TestExchangeRateResolver(),
            TimeProvider.System,
            postingService ?? new NoOpCashVoucherPostingService(),
            new FiscalYearQueryScopeResolver(
                serviceContext,
                companyContext),
            new FiscalYearPeriodGuard(
                serviceContext,
                companyContext),
            cashboxAccessService: cashboxAccessService);
    }

    public CashVoucherService CreatePostingVoucherService(
        int companyId,
        ApplicationDbContext? context = null,
        IExchangeRateResolver? exchangeRateResolver = null)
    {
        var serviceContext = context ?? Context;
        var companyContext = new TestCurrentCompanyContext(companyId);
        var automaticPosting = new AutomaticPostingService(
            serviceContext,
            companyContext,
            TimeProvider.System,
            NullLogger<AutomaticPostingService>.Instance);
        var mappingResolver = new AccountMappingResolver(
            serviceContext,
            companyContext);
        var postingService = new CashVoucherPostingService(
            serviceContext,
            companyContext,
            mappingResolver,
            automaticPosting);

        return new CashVoucherService(
            serviceContext,
            new PaginationService(),
            companyContext,
            exchangeRateResolver ?? new MiniErp.Tests.TestExchangeRateResolver(),
            TimeProvider.System,
            postingService,
            new FiscalYearQueryScopeResolver(
                serviceContext,
                companyContext),
            new FiscalYearPeriodGuard(
                serviceContext,
                companyContext));
    }

    public DriverTripService CreateDriverTripService(
        int companyId,
        ApplicationDbContext? context = null)
    {
        var serviceContext = context ?? Context;
        var companyContext = new TestCurrentCompanyContext(companyId);
        serviceContext.Database.ExecuteSqlRaw("""
            INSERT OR IGNORE INTO Accounts (Id,CompanyId,Code,Name,ParentAccountId,AccountType,NormalBalance,IsPosting,IsActive,IsDeleted)
            VALUES (150,1,'2399','Driver Control',50,2,2,1,1,0),(151,1,'5199','Trip Expense',50,5,1,1,1,0);
            INSERT INTO AccountMappings (CompanyId,FiscalYearId,MappingType,AccountId,CreatedById,CreatedOn,CreatedByPc,IsDeleted)
            SELECT 1,Id,12,150,'test','2026-01-01','test',0 FROM FiscalYears
            WHERE CompanyId=1 AND NOT EXISTS (SELECT 1 FROM AccountMappings WHERE CompanyId=1 AND FiscalYearId=FiscalYears.Id AND MappingType=12 AND IsDeleted=0);
            INSERT INTO AccountMappings (CompanyId,FiscalYearId,MappingType,AccountId,CreatedById,CreatedOn,CreatedByPc,IsDeleted)
            SELECT 1,Id,19,151,'test','2026-01-01','test',0 FROM FiscalYears
            WHERE CompanyId=1 AND NOT EXISTS (SELECT 1 FROM AccountMappings WHERE CompanyId=1 AND FiscalYearId=FiscalYears.Id AND MappingType=19 AND IsDeleted=0);
            """);
        return new DriverTripService(
            serviceContext,
            new PaginationService(),
            companyContext,
            new FiscalYearQueryScopeResolver(
                serviceContext,
                companyContext),
            new FiscalYearPeriodGuard(
                serviceContext,
                companyContext),
            new DriverTripPostingService(serviceContext, companyContext, new AccountMappingResolver(serviceContext, companyContext),
                new AutomaticPostingService(serviceContext, companyContext, TimeProvider.System, NullLogger<AutomaticPostingService>.Instance)));
    }

    public FinancialStatementService CreateStatementService(
        int companyId,
        ApplicationDbContext? context = null,
        ICashboxAccessService? cashboxAccessService = null) =>
        new(
            context ?? Context,
            new TestCurrentCompanyContext(companyId),
            cashboxAccessService);

    public CashboxRevaluationService CreateCashboxRevaluationService(
        int companyId,
        ApplicationDbContext? context = null,
        ICashboxAccessService? cashboxAccessService = null)
    {
        var serviceContext = context ?? Context;
        var companyContext = new TestCurrentCompanyContext(companyId);
        var resolver = new AccountMappingResolver(serviceContext, companyContext);
        var posting = new AutomaticPostingService(
            serviceContext,
            companyContext,
            TimeProvider.System,
            NullLogger<AutomaticPostingService>.Instance);
        return new CashboxRevaluationService(
            serviceContext,
            companyContext,
            new FiscalYearQueryScopeResolver(serviceContext, companyContext),
            resolver,
            posting,
            TimeProvider.System,
            cashboxAccessService: cashboxAccessService);
    }

    public MonetaryAccountRevaluationService CreateMonetaryAccountRevaluationService(
        int companyId,
        ApplicationDbContext? context = null,
        ICashboxAccessService? cashboxAccessService = null)
    {
        var serviceContext = context ?? Context;
        var companyContext = new TestCurrentCompanyContext(companyId);
        var resolver = new AccountMappingResolver(serviceContext, companyContext);
        var posting = new AutomaticPostingService(
            serviceContext,
            companyContext,
            TimeProvider.System,
            NullLogger<AutomaticPostingService>.Instance);
        return new MonetaryAccountRevaluationService(
            serviceContext,
            companyContext,
            new FiscalYearQueryScopeResolver(serviceContext, companyContext),
            resolver,
            posting,
            TimeProvider.System,
            cashboxAccessService: cashboxAccessService);
    }

    public async Task SeedPostedJournalEntryAsync(
        int journalEntryId,
        string entryNumber,
        DateOnly entryDate,
        JournalEntryType entryType,
        JournalEntrySourceType? sourceType,
        int? sourceId,
        string? sourceNumber,
        IReadOnlyList<JournalEntryLineSeed> lines,
        JournalEntryStatus status = JournalEntryStatus.Posted,
        int? reversalOfEntryId = null,
        bool isDeleted = false,
        int companyId = 1,
        int fiscalYearId = 1)
    {
        var entryDateText = entryDate.ToString("yyyy-MM-dd");
        var timestamp = entryDate.ToDateTime(TimeOnly.MinValue)
            .ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ");
        await Context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO JournalEntries (
                Id, CompanyId, FiscalYearId, EntryNumber, EntryDate,
                Description, EntryType, SourceType, SourceId, SourceNumber,
                Status, PostedOn, ReversalOfEntryId, CreatedById, CreatedOn,
                CreatedByPc, IsDeleted)
            VALUES (
                {journalEntryId}, {companyId}, {fiscalYearId}, {entryNumber}, {entryDateText},
                {entryNumber}, {(int)entryType},
                {(int?)sourceType}, {sourceId}, {sourceNumber},
                {(int)status}, {timestamp}, {reversalOfEntryId}, 'test',
                {timestamp}, 'test', {(isDeleted ? 1 : 0)});
            """);

        foreach (var line in lines)
        {
            await Context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO JournalEntryLines (
                    CompanyId, JournalEntryId, AccountId, PartyType, PartyId,
                    Description, Debit, Credit, Currency, ExchangeRate,
                    TransactionDebit, TransactionCredit, CreatedById,
                    CreatedOn, CreatedByPc, IsDeleted)
                VALUES (
                    {companyId}, {journalEntryId}, {line.AccountId},
                    {(int?)line.PartyType}, {line.PartyId}, {line.Description},
                    {line.Debit}, {line.Credit}, {(int)line.Currency},
                    {line.ExchangeRate}, {line.TransactionDebit},
                    {line.TransactionCredit}, 'test', {timestamp}, 'test',
                    {(line.IsDeleted ? 1 : 0)});
                """);
        }
    }

    public sealed record JournalEntryLineSeed(
        int AccountId,
        JournalPartyType? PartyType,
        int? PartyId,
        decimal Debit,
        decimal Credit,
        CurrencyCode Currency,
        decimal ExchangeRate,
        decimal TransactionDebit,
        decimal TransactionCredit,
        string? Description = null,
        bool IsDeleted = false);

    public async ValueTask DisposeAsync()
    {
        await Context.DisposeAsync();
        await Connection.DisposeAsync();
    }

    private static async Task CreateSchemaAsync(
        ApplicationDbContext context)
    {
        await context.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE Companies (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL,
                Address TEXT NOT NULL,
                CommercialRegister TEXT NOT NULL,
                TaxNumber TEXT NOT NULL,
                ManagerName TEXT NOT NULL,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE CompanySettings (
                CompanyId INTEGER NOT NULL PRIMARY KEY,
                BaseCurrency INTEGER NOT NULL DEFAULT 1,
                StockBalanceCheckMode INTEGER NOT NULL DEFAULT 1,
                FOREIGN KEY (CompanyId) REFERENCES Companies(Id) ON DELETE CASCADE
            );

            CREATE TABLE FiscalYears (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                Name TEXT NOT NULL,
                StartDate TEXT NOT NULL,
                EndDate TEXT NOT NULL,
                Status INTEGER NOT NULL,
                IsCurrent INTEGER NOT NULL,
                ClosedOn TEXT NULL,
                RowVersion BLOB NOT NULL DEFAULT (randomblob(8)),
                CreatedById TEXT NOT NULL DEFAULT 'test',
                CreatedOn TEXT NOT NULL DEFAULT '2026-01-01',
                CreatedByPc TEXT NOT NULL DEFAULT 'test',
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE Accounts (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                Code TEXT NOT NULL,
                Name TEXT NOT NULL,
                ParentAccountId INTEGER NULL,
                AccountType INTEGER NOT NULL,
                NormalBalance INTEGER NOT NULL,
                IsPosting INTEGER NOT NULL,
                IsActive INTEGER NOT NULL,
                RowVersion BLOB NOT NULL DEFAULT (randomblob(8)),
                CreatedById TEXT NOT NULL DEFAULT 'test',
                CreatedOn TEXT NOT NULL DEFAULT '2026-01-01',
                CreatedByPc TEXT NOT NULL DEFAULT 'test',
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE AccountMappings (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                FiscalYearId INTEGER NOT NULL,
                MappingType INTEGER NOT NULL,
                SourceId INTEGER NULL,
                AccountId INTEGER NOT NULL,
                RowVersion BLOB NOT NULL DEFAULT (randomblob(8)),
                CreatedById TEXT NOT NULL DEFAULT 'test',
                CreatedOn TEXT NOT NULL DEFAULT '2026-01-01',
                CreatedByPc TEXT NOT NULL DEFAULT 'test',
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE JournalEntries (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                FiscalYearId INTEGER NOT NULL,
                EntryNumber TEXT NOT NULL,
                EntryDate TEXT NOT NULL,
                Description TEXT NOT NULL,
                EntryType INTEGER NOT NULL,
                SourceType INTEGER NULL,
                SourceId INTEGER NULL,
                SourceNumber TEXT NULL,
                Status INTEGER NOT NULL,
                PostedOn TEXT NOT NULL,
                ReversedOn TEXT NULL,
                ReversalOfEntryId INTEGER NULL,
                RowVersion BLOB NOT NULL DEFAULT (randomblob(8)),
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE JournalEntryLines (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                JournalEntryId INTEGER NOT NULL,
                AccountId INTEGER NOT NULL,
                PartyType INTEGER NULL,
                PartyId INTEGER NULL,
                Description TEXT NULL,
                Debit NUMERIC NOT NULL,
                Credit NUMERIC NOT NULL,
                Currency INTEGER NOT NULL,
                ExchangeRate NUMERIC NOT NULL,
                TransactionDebit NUMERIC NOT NULL,
                TransactionCredit NUMERIC NOT NULL,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE CashboxRevaluations (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                CashboxId INTEGER NOT NULL,
                RevaluationDate TEXT NOT NULL,
                ClosingRate NUMERIC NOT NULL,
                ForeignAmount NUMERIC NOT NULL,
                CarryingBaseAmount NUMERIC NOT NULL,
                TargetBaseAmount NUMERIC NOT NULL,
                DeltaBaseAmount NUMERIC NOT NULL,
                JournalEntryId INTEGER NULL,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL DEFAULT 0
            );
            CREATE UNIQUE INDEX IX_CashboxRevaluations_Company_Cashbox_Date
            ON CashboxRevaluations (CompanyId, CashboxId, RevaluationDate)
            WHERE IsDeleted = 0;

            CREATE TABLE MonetaryAccountRevaluations (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                AccountId INTEGER NOT NULL,
                Currency INTEGER NOT NULL,
                PartyType INTEGER NULL,
                PartyId INTEGER NULL,
                RevaluationDate TEXT NOT NULL,
                ClosingRate NUMERIC NOT NULL,
                ForeignAmount NUMERIC NOT NULL,
                CarryingBaseAmount NUMERIC NOT NULL,
                TargetBaseAmount NUMERIC NOT NULL,
                DeltaBaseAmount NUMERIC NOT NULL,
                JournalEntryId INTEGER NULL,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL DEFAULT 0
            );
            CREATE UNIQUE INDEX UX_MonetaryAccountRevaluations_Target_Date
            ON MonetaryAccountRevaluations (
                CompanyId, AccountId, Currency, PartyType, PartyId,
                RevaluationDate)
            WHERE IsDeleted = 0;

            CREATE TABLE BusinessPartners (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                Code TEXT NOT NULL,
                Name TEXT NOT NULL,
                PhoneNumber TEXT NULL,
                Email TEXT NULL,
                Address TEXT NULL,
                TaxNumber TEXT NULL,
                Currency INTEGER NOT NULL,
                CreditLimit NUMERIC NOT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                Special INTEGER NOT NULL DEFAULT 0,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE Drivers (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                Code TEXT NOT NULL,
                Name TEXT NOT NULL,
                PhoneNumber TEXT NULL,
                NationalId TEXT NULL,
                LicenseNumber TEXT NOT NULL,
                LicenseExpiryDate TEXT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE Employees (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                Code TEXT NOT NULL,
                Name TEXT NOT NULL,
                JobTitle TEXT NULL,
                PhoneNumber TEXT NULL,
                Email TEXT NULL,
                Address TEXT NULL,
                Type INTEGER NOT NULL,
                DailySalary NUMERIC NULL,
                MonthlySalary NUMERIC NULL,
                RequiredWorkingDaysPerMonth INTEGER NULL,
                LastDayOfReceivingSalary TEXT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE Countries (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Code TEXT NOT NULL,
                Name TEXT NOT NULL,
                EnglishName TEXT NOT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE Invoices (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                InvoiceNumber TEXT NOT NULL,
                PartnerInvoiceNo TEXT NULL,
                InvoiceType INTEGER NOT NULL DEFAULT 1,
                ContentType INTEGER NOT NULL DEFAULT 1,
                CountryId INTEGER NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE Stores (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                BusinessPartnerId INTEGER NULL,
                Code TEXT NOT NULL,
                Name TEXT NOT NULL,
                Address TEXT NULL,
                IsContainerStore INTEGER NOT NULL DEFAULT 0,
                IsActive INTEGER NOT NULL DEFAULT 1,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE Containers (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                Code TEXT NOT NULL,
                Name TEXT NOT NULL,
                Description TEXT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE StoreContainers (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                StoreId INTEGER NOT NULL,
                ContainerId INTEGER NOT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE ContainerMovements (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                BusinessPartnerId INTEGER NOT NULL,
                ContainerStoreId INTEGER NOT NULL,
                ContainerId INTEGER NOT NULL,
                InvoiceId INTEGER NOT NULL,
                InvoiceNumber TEXT NOT NULL,
                MovementDate TEXT NOT NULL,
                OutgoingUnits INTEGER NOT NULL,
                IncomingUnits INTEGER NOT NULL,
                Description TEXT NULL,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE PartnerOpeningBalances (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                BusinessPartnerId INTEGER NOT NULL,
                DocumentNumber TEXT NOT NULL,
                DocumentDate TEXT NOT NULL,
                Currency INTEGER NOT NULL,
                ExchangeRateId INTEGER NULL,
                ExchangeRate NUMERIC NOT NULL DEFAULT 1,
                BalanceType INTEGER NOT NULL,
                Amount NUMERIC NOT NULL,
                BaseAmount NUMERIC NOT NULL DEFAULT 0,
                Notes TEXT NULL,
                RowVersion BLOB NOT NULL DEFAULT (randomblob(8)),
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE Cashboxes (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                Code TEXT NOT NULL COLLATE NOCASE,
                Name TEXT NOT NULL COLLATE NOCASE,
                Currency INTEGER NOT NULL,
                OpeningBalance NUMERIC NOT NULL,
                OpeningBalanceDate TEXT NOT NULL DEFAULT '2026-01-01',
                OpeningExchangeRateId INTEGER NULL,
                OpeningExchangeRate NUMERIC NOT NULL DEFAULT 1,
                BaseOpeningBalance NUMERIC NOT NULL DEFAULT 0,
                IsActive INTEGER NOT NULL DEFAULT 1,
                Notes TEXT NULL,
                RowVersion BLOB NOT NULL DEFAULT (randomblob(8)),
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE CashboxLifecycleAudits (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                CashboxId INTEGER NOT NULL,
                CashboxCode TEXT NOT NULL,
                CashboxName TEXT NOT NULL,
                Currency INTEGER NOT NULL,
                Action INTEGER NOT NULL,
                PerformedById TEXT NOT NULL,
                PerformedOn TEXT NOT NULL,
                OpeningBalance NUMERIC NOT NULL,
                CurrentBalance NUMERIC NOT NULL,
                VoucherCount INTEGER NOT NULL,
                JournalEntryLineCount INTEGER NOT NULL,
                TransferCount INTEGER NOT NULL,
                RevaluationCount INTEGER NOT NULL,
                UserPermissionCount INTEGER NOT NULL,
                AccountMappingCount INTEGER NOT NULL,
                StatementRowCount INTEGER NOT NULL,
                StatementTotalReceipts NUMERIC NOT NULL,
                StatementTotalPayments NUMERIC NOT NULL,
                StatementClosingBalance NUMERIC NOT NULL,
                StatementCsv TEXT NULL,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE UNIQUE INDEX UX_Cashboxes_Company_Code
            ON Cashboxes (CompanyId, Code) WHERE IsDeleted = 0;
            CREATE UNIQUE INDEX UX_Cashboxes_Company_Name
            ON Cashboxes (CompanyId, Name) WHERE IsDeleted = 0;

            CREATE TABLE UserCashboxPermissions (
                UserId TEXT NOT NULL,
                CompanyId INTEGER NOT NULL,
                CashboxId INTEGER NOT NULL,
                CanView INTEGER NOT NULL,
                CanExecute INTEGER NOT NULL,
                PRIMARY KEY (UserId, CompanyId, CashboxId)
            );

            CREATE TABLE CashMovementTypes (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                Name TEXT NOT NULL COLLATE NOCASE,
                Direction INTEGER NOT NULL,
                Classification INTEGER NOT NULL,
                PartnerEffect INTEGER NOT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                IsDefaultForSales INTEGER NOT NULL DEFAULT 0,
                IsDefaultForPurchase INTEGER NOT NULL DEFAULT 0,
                IsDefaultForSalesReturn INTEGER NOT NULL DEFAULT 0,
                IsDefaultForPurchaseReturn INTEGER NOT NULL DEFAULT 0,
                Notes TEXT NULL,
                RowVersion BLOB NOT NULL DEFAULT (randomblob(8)),
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL,
                CONSTRAINT CK_CashMovementTypes_InvoiceDefaults
                    CHECK (
                        ((IsDefaultForSales = 0 AND
                          IsDefaultForPurchaseReturn = 0) OR
                         (IsActive = 1 AND Direction = 1 AND Classification = 1 AND PartnerEffect = 2))
                        AND
                        ((IsDefaultForPurchase = 0 AND
                          IsDefaultForSalesReturn = 0) OR
                         (IsActive = 1 AND Direction = 2 AND Classification = 1 AND PartnerEffect = 1))),
                CONSTRAINT CK_CashMovementTypes_Classification
                    CHECK (Classification IN (1, 2, 3, 4)),
                CONSTRAINT CK_CashMovementTypes_PartnerSettlement
                    CHECK (Classification <> 1 OR PartnerEffect <> 0)
            );

            CREATE UNIQUE INDEX UX_CashMovementTypes_Company_Direction_Name
            ON CashMovementTypes (CompanyId, Direction, Name)
            WHERE IsDeleted = 0;

            CREATE UNIQUE INDEX IX_CashMovementTypes_Company_DefaultForSales
            ON CashMovementTypes (CompanyId, IsDefaultForSales)
            WHERE IsDeleted = 0 AND IsDefaultForSales = 1;

            CREATE UNIQUE INDEX IX_CashMovementTypes_Company_DefaultForPurchase
            ON CashMovementTypes (CompanyId, IsDefaultForPurchase)
            WHERE IsDeleted = 0 AND IsDefaultForPurchase = 1;

            CREATE UNIQUE INDEX IX_CashMovementTypes_Company_DefaultForSalesReturn
            ON CashMovementTypes (CompanyId, IsDefaultForSalesReturn)
            WHERE IsDeleted = 0 AND IsDefaultForSalesReturn = 1;

            CREATE UNIQUE INDEX IX_CashMovementTypes_Company_DefaultForPurchaseReturn
            ON CashMovementTypes (CompanyId, IsDefaultForPurchaseReturn)
            WHERE IsDeleted = 0 AND IsDefaultForPurchaseReturn = 1;

            CREATE TABLE DriverTrips (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                DriverId INTEGER NOT NULL,
                ActualDriverName TEXT NULL,
                InvoiceId INTEGER NULL,
                BusinessPartnerId INTEGER NULL,
                InvoiceNumber TEXT NULL,
                ExportInvoiceCode TEXT NULL,
                TripDate TEXT NOT NULL,
                Price NUMERIC NULL,
                Cost NUMERIC NULL,
                CostNotes TEXT NULL,
                RowVersion BLOB NOT NULL DEFAULT (randomblob(8)),
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE CashboxTransfers (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                TransferNumber TEXT NOT NULL COLLATE NOCASE,
                TransferDate TEXT NOT NULL,
                SourceCashboxId INTEGER NOT NULL,
                DestinationCashboxId INTEGER NOT NULL,
                Description TEXT NULL,
                Notes TEXT NULL,
                LastModifiedAt TEXT NOT NULL,
                RowVersion BLOB NOT NULL DEFAULT (randomblob(8)),
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL,
                CONSTRAINT CK_CashboxTransfers_DifferentCashboxes CHECK (
                    SourceCashboxId <> DestinationCashboxId)
            );

            CREATE UNIQUE INDEX IX_CashboxTransfers_Company_Number
            ON CashboxTransfers (CompanyId, TransferNumber)
            WHERE IsDeleted = 0;

            CREATE TABLE CashVouchers (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                InvoiceId INTEGER NULL,
                CashboxTransferId INTEGER NULL,
                VoucherNumber TEXT NOT NULL COLLATE NOCASE,
                VoucherDate TEXT NOT NULL,
                Direction INTEGER NOT NULL,
                CashboxId INTEGER NULL,
                CashMovementTypeId INTEGER NULL,
                Classification INTEGER NULL,
                AccountId INTEGER NULL,
                PartyType INTEGER NOT NULL,
                EmployeeId INTEGER NULL,
                BusinessPartnerId INTEGER NULL,
                DriverId INTEGER NULL,
                DriverTripId INTEGER NULL,
                ExternalPartyName TEXT NULL,
                Amount NUMERIC NOT NULL,
                Currency INTEGER NOT NULL,
                ExchangeRateId INTEGER NULL,
                ExchangeRate NUMERIC NOT NULL DEFAULT 1,
                BaseAmount NUMERIC NOT NULL DEFAULT 0,
                IsPosted INTEGER NOT NULL DEFAULT 0,
                ReferenceNumber TEXT NULL,
                Description TEXT NULL,
                Notes TEXT NULL,
                LastModifiedAt TEXT NOT NULL,
                RowVersion BLOB NOT NULL DEFAULT (randomblob(8)),
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL,
                CONSTRAINT CK_CashVouchers_PartyType CHECK (
                    PartyType IN (1, 2, 3, 4, 5)),
                CONSTRAINT CK_CashVouchers_PartyShape CHECK (
                    (PartyType = 1 AND EmployeeId IS NULL AND BusinessPartnerId IS NULL AND
                     DriverId IS NULL AND DriverTripId IS NULL AND ExternalPartyName IS NULL) OR
                    (PartyType = 2 AND EmployeeId IS NULL AND BusinessPartnerId IS NOT NULL AND
                     DriverId IS NULL AND DriverTripId IS NULL AND ExternalPartyName IS NULL) OR
                    (PartyType = 3 AND EmployeeId IS NULL AND BusinessPartnerId IS NULL AND
                     DriverId IS NOT NULL AND ExternalPartyName IS NULL) OR
                    (PartyType = 4 AND EmployeeId IS NULL AND BusinessPartnerId IS NULL AND
                     DriverId IS NULL AND DriverTripId IS NULL AND ExternalPartyName IS NOT NULL) OR
                    (PartyType = 5 AND EmployeeId IS NOT NULL AND BusinessPartnerId IS NULL AND
                     DriverId IS NULL AND DriverTripId IS NULL AND ExternalPartyName IS NULL)),
                CONSTRAINT CK_CashVouchers_PostingReferencesTogether CHECK (
                    CashMovementTypeId IS NULL OR CashboxId IS NOT NULL),
                CONSTRAINT CK_CashVouchers_AccountTargetShape CHECK (
                    AccountId IS NULL OR (PartyType = 1 AND InvoiceId IS NULL AND CashboxTransferId IS NULL)),
                CONSTRAINT CK_CashVouchers_TransferShape CHECK (
                    CashboxTransferId IS NULL OR
                    (CashboxId IS NOT NULL AND
                     CashMovementTypeId IS NULL AND
                     InvoiceId IS NULL AND PartyType = 1))
            );

            CREATE INDEX IX_CashVouchers_Company_Number
            ON CashVouchers (CompanyId, VoucherNumber)
            WHERE IsDeleted = 0;

            CREATE UNIQUE INDEX IX_CashVouchers_Company_Transfer_Direction
            ON CashVouchers (CompanyId, CashboxTransferId, Direction)
            WHERE CashboxTransferId IS NOT NULL AND IsDeleted = 0;

            CREATE INDEX IX_CashVouchers_Company_Employee_Date
            ON CashVouchers (CompanyId, EmployeeId, VoucherDate, Id);

            CREATE INDEX IX_CashVouchers_Company_Account_Date
            ON CashVouchers (CompanyId, AccountId, VoucherDate, Id);

            CREATE TABLE EmployeeMovements (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                EmployeeId INTEGER NOT NULL,
                CashVoucherId INTEGER NULL,
                Type INTEGER NOT NULL,
                MovementDate TEXT NOT NULL,
                Currency INTEGER NOT NULL,
                Debit NUMERIC NOT NULL,
                Credit NUMERIC NOT NULL,
                ExchangeRate NUMERIC NOT NULL DEFAULT 1,
                BaseDebit NUMERIC NOT NULL DEFAULT 0,
                BaseCredit NUMERIC NOT NULL DEFAULT 0,
                Notes TEXT NULL,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL,
                CONSTRAINT CK_EmployeeMovements_Amounts_NonNegative CHECK (
                    Debit >= 0 AND Credit >= 0),
                CONSTRAINT CK_EmployeeMovements_ExactlyOneAmount CHECK (
                    (Debit > 0 AND Credit = 0) OR
                    (Debit = 0 AND Credit > 0))
            );

            CREATE UNIQUE INDEX UX_EmployeeMovements_Voucher
            ON EmployeeMovements (CompanyId, CashVoucherId)
            WHERE CashVoucherId IS NOT NULL AND IsDeleted = 0;

            CREATE INDEX IX_EmployeeMovements_Company_Employee_Date
            ON EmployeeMovements (CompanyId, EmployeeId, Currency, MovementDate, Id);

            CREATE TABLE EmployeeTransactions (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                EmployeeId INTEGER NOT NULL,
                Type INTEGER NOT NULL,
                Amount NUMERIC NOT NULL,
                TransactionDate TEXT NOT NULL,
                Notes TEXT NULL,
                RunningBalance NUMERIC NOT NULL,
                SourceType INTEGER NOT NULL,
                SourceId INTEGER NULL,
                CashVoucherId INTEGER NOT NULL,
                CashBoxId INTEGER NOT NULL,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE InvoicePayments (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                InvoiceId INTEGER NOT NULL,
                CashVoucherId INTEGER NOT NULL,
                InvoiceCurrency INTEGER NOT NULL,
                AppliedAmount NUMERIC NOT NULL,
                CashboxCurrency INTEGER NOT NULL,
                CashboxAmount NUMERIC NOT NULL,
                InvoiceToBaseRate NUMERIC NOT NULL,
                CashboxToBaseRate NUMERIC NOT NULL,
                AppliedBaseAmount NUMERIC NOT NULL,
                CashboxBaseAmount NUMERIC NOT NULL,
                RealizedExchangeDifference NUMERIC NOT NULL,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE TABLE BusinessPartnerMovements (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CompanyId INTEGER NOT NULL,
                BusinessPartnerId INTEGER NOT NULL,
                InvoiceId INTEGER NULL,
                CashVoucherId INTEGER NULL,
                MovementType INTEGER NOT NULL,
                MovementDate TEXT NOT NULL,
                Currency INTEGER NOT NULL,
                Debit NUMERIC NOT NULL,
                Credit NUMERIC NOT NULL,
                ExchangeRate NUMERIC NOT NULL DEFAULT 1,
                BaseDebit NUMERIC NOT NULL DEFAULT 0,
                BaseCredit NUMERIC NOT NULL DEFAULT 0,
                Description TEXT NULL,
                CreatedById TEXT NOT NULL,
                CreatedOn TEXT NOT NULL,
                CreatedByPc TEXT NOT NULL,
                UpdatedById TEXT NULL,
                UpdatedOn TEXT NULL,
                UpdatedByPc TEXT NULL,
                DeletedById TEXT NULL,
                DeletedOn TEXT NULL,
                DeletedByPc TEXT NULL,
                IsDeleted INTEGER NOT NULL
            );

            CREATE UNIQUE INDEX UX_PartnerMovements_Voucher
            ON BusinessPartnerMovements (CompanyId, CashVoucherId)
            WHERE CashVoucherId IS NOT NULL AND IsDeleted = 0;

            CREATE TRIGGER AdvanceCashboxRowVersion
            AFTER UPDATE ON Cashboxes
            BEGIN
                UPDATE Cashboxes SET RowVersion = randomblob(8)
                WHERE Id = NEW.Id;
            END;

            CREATE TRIGGER AdvanceCashMovementTypeRowVersion
            AFTER UPDATE ON CashMovementTypes
            BEGIN
                UPDATE CashMovementTypes SET RowVersion = randomblob(8)
                WHERE Id = NEW.Id;
            END;

            CREATE TRIGGER AdvanceCashVoucherRowVersion
            AFTER UPDATE ON CashVouchers
            BEGIN
                UPDATE CashVouchers SET RowVersion = randomblob(8)
                WHERE Id = NEW.Id;
            END;

            CREATE TRIGGER AdvanceCashboxTransferRowVersion
            AFTER UPDATE ON CashboxTransfers
            BEGIN
                UPDATE CashboxTransfers SET RowVersion = randomblob(8)
                WHERE Id = NEW.Id;
            END;

            CREATE TRIGGER AdvanceDriverTripRowVersion
            AFTER UPDATE ON DriverTrips
            BEGIN
                UPDATE DriverTrips SET RowVersion = randomblob(8)
                WHERE Id = NEW.Id;
            END;
            """);
    }

    private static async Task SeedAsync(ApplicationDbContext context)
    {
        await context.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO Companies (
                Id, Name, Address, CommercialRegister, TaxNumber, ManagerName,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 'Company A', '', 'CR-A', 'TX-A', 'Manager',
                 'test', '2026-01-01', 'test', 0),
                (2, 'Company B', '', 'CR-B', 'TX-B', 'Manager',
                 'test', '2026-01-01', 'test', 0);

            INSERT INTO Accounts (
                Id, CompanyId, Code, Name, ParentAccountId, AccountType,
                NormalBalance, IsPosting, IsActive, IsDeleted)
            VALUES
                (1, 1, '4200', 'Other Revenue', 50, 4, 2, 1, 1, 0),
                (2, 1, '5200', 'Operating Expenses', NULL, 5, 1, 1, 1, 0),
                (3, 2, '4200', 'Other Company Revenue', NULL, 4, 2, 1, 1, 0),
                (50, 1, '1000', 'Posting Test Root', NULL, 1, 1, 0, 1, 0),
                (100, 1, '1100', 'Cashbox', 50, 1, 1, 1, 1, 0);

            INSERT INTO FiscalYears (
                Id, CompanyId, Name, StartDate, EndDate, Status, IsCurrent,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, '2026', '2026-01-01', '2026-12-31', 1, 1,
                 'test', '2026-01-01', 'test', 0),
                (2, 2, '2026', '2026-01-01', '2026-12-31', 1, 1,
                 'test', '2026-01-01', 'test', 0);

            INSERT INTO BusinessPartners (
                Id, CompanyId, Code, Name, Currency, CreditLimit, IsActive,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 'BP-1', 'Customer One', 1, 10000, 1,
                 'test', '2026-01-01', 'test', 0),
                (2, 1, 'BP-2', 'Supplier One', 1, 10000, 1,
                 'test', '2026-01-01', 'test', 0),
                (3, 2, 'BP-3', 'Other Company Partner', 1, 10000, 1,
                 'test', '2026-01-01', 'test', 0),
                (4, 1, 'BP-4', 'Inactive Partner', 1, 10000, 0,
                 'test', '2026-01-01', 'test', 0),
                (5, 1, 'BP-USD', 'USD Partner', 2, 10000, 1,
                 'test', '2026-01-01', 'test', 0);

            INSERT INTO Drivers (
                Id, CompanyId, Code, Name, LicenseNumber, IsActive,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 'DRV-1', 'Driver One', 'LIC-1', 1,
                 'test', '2026-01-01', 'test', 0),
                (2, 1, 'DRV-2', 'Driver Two', 'LIC-2', 1,
                 'test', '2026-01-01', 'test', 0),
                (3, 2, 'DRV-3', 'Other Company Driver', 'LIC-3', 1,
                 'test', '2026-01-01', 'test', 0);

            INSERT INTO Employees (
                Id, CompanyId, Code, Name, Type, IsActive,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 'EMP-1', 'Employee One', 1, 1,
                 'test', '2026-01-01', 'test', 0),
                (2, 1, 'EMP-2', 'Inactive Employee', 1, 0,
                 'test', '2026-01-01', 'test', 0),
                (3, 2, 'EMP-3', 'Other Company Employee', 1, 1,
                 'test', '2026-01-01', 'test', 0);

            INSERT INTO Countries (
                Id, Code, Name, EnglishName, IsActive,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 'EG', 'Egypt', 'Egypt', 1,
                 'test', '2026-01-01', 'test', 0);

            INSERT INTO Invoices (
                Id, CompanyId, InvoiceNumber, InvoiceType, CountryId,
                IsDeleted)
            VALUES
                (1, 1, 'INV-1', 1, 1, 0),
                (2, 1, 'INV-2', 2, NULL, 0),
                (3, 2, 'INV-3', 1, NULL, 0);

            INSERT INTO Stores (
                Id, CompanyId, BusinessPartnerId, Code, Name, Address,
                IsContainerStore, IsActive,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 1, 'CSTORE-1', 'Customer One Containers',
                 'Container yard', 1, 1,
                 'test', '2026-01-01', 'test', 0),
                (2, 2, 3, 'CSTORE-OTHER', 'Other Company Containers',
                 NULL, 1, 1,
                 'test', '2026-01-01', 'test', 0);

            INSERT INTO Containers (
                Id, CompanyId, Code, Name, Description, IsActive,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 'CONT-1', 'Large Crate', 'Large reusable crate', 1,
                 'test', '2026-01-01', 'test', 0),
                (2, 1, 'CONT-2', 'Old Crate', 'Historical crate', 0,
                 'test', '2026-01-01', 'test', 0),
                (3, 1, 'CONT-3', 'Spare Crate', 'No movements', 1,
                 'test', '2026-01-01', 'test', 0),
                (4, 2, 'CONT-4', 'Other Company Crate', NULL, 1,
                 'test', '2026-01-01', 'test', 0),
                (5, 1, 'CONT-5', 'Archived Crate',
                 'Historical assignment without movements', 0,
                 'test', '2026-01-01', 'test', 0);

            INSERT INTO StoreContainers (
                Id, CompanyId, StoreId, ContainerId, IsActive,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 1, 1, 1,
                 'test', '2026-01-01', 'test', 0),
                (2, 1, 1, 2, 0,
                 'test', '2026-01-01', 'test', 0),
                (3, 1, 1, 3, 1,
                 'test', '2026-01-01', 'test', 0),
                (4, 2, 2, 4, 1,
                 'test', '2026-01-01', 'test', 0),
                (5, 1, 1, 5, 0,
                 'test', '2026-01-01', 'test', 0);

            INSERT INTO Cashboxes (
                Id, CompanyId, Code, Name, Currency, OpeningBalance, IsActive,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 'MAIN', 'Main Cashbox', 1, 1000, 1,
                 'test', '2026-01-01', 'test', 0),
                (2, 1, 'SECOND', 'Second Cashbox', 1, 500, 1,
                 'test', '2026-01-01', 'test', 0),
                (3, 1, 'INACTIVE', 'Inactive Cashbox', 1, 500, 0,
                 'test', '2026-01-01', 'test', 0),
                (4, 2, 'MAIN', 'Other Company Cashbox', 1, 1000, 1,
                 'test', '2026-01-01', 'test', 0),
                (5, 1, 'USD', 'USD Cashbox', 2, 100, 1,
                 'test', '2026-01-01', 'test', 0),
                (6, 1, 'EUR', 'EUR Cashbox', 3, 100, 1,
                 'test', '2026-01-01', 'test', 0);

            INSERT INTO AccountMappings (
                CompanyId, FiscalYearId, MappingType, SourceId, AccountId,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 1, 1, 100, 'test', '2026-01-01', 'test', 0),
                (1, 1, 1, 2, 100, 'test', '2026-01-01', 'test', 0),
                (1, 1, 1, 3, 100, 'test', '2026-01-01', 'test', 0),
                (1, 1, 1, 5, 100, 'test', '2026-01-01', 'test', 0),
                (1, 1, 1, 6, 100, 'test', '2026-01-01', 'test', 0),
                (2, 2, 1, 4, 100, 'test', '2026-01-01', 'test', 0);

            INSERT INTO AccountMappings (
                CompanyId, FiscalYearId, MappingType, SourceId, AccountId,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 13, NULL, 1, 'test', '2026-01-01', 'test', 0),
                (1, 1, 14, NULL, 1, 'test', '2026-01-01', 'test', 0);

            INSERT INTO CashMovementTypes (
                Id, CompanyId, Name, Direction, Classification, PartnerEffect, IsActive,
                IsDefaultForSales, IsDefaultForPurchase,
                IsDefaultForSalesReturn, IsDefaultForPurchaseReturn,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 'Customer Collection', 1, 1, 2, 1, 1, 0, 0, 0,
                 'test', '2026-01-01', 'test', 0),
                (2, 1, 'Supplier Payment', 2, 1, 1, 1, 0, 1, 0, 0,
                 'test', '2026-01-01', 'test', 0),
                (3, 1, 'Other Receipt', 1, 4, 0, 1, 0, 0, 0, 0,
                 'test', '2026-01-01', 'test', 0),
                (4, 1, 'Driver Advance', 2, 4, 0, 1, 0, 0, 0, 0,
                 'test', '2026-01-01', 'test', 0),
                (5, 1, 'Inactive Payment', 2, 4, 0, 0, 0, 0, 0, 0,
                 'test', '2026-01-01', 'test', 0),
                (6, 2, 'Other Receipt', 1, 4, 0, 1, 0, 0, 0, 0,
                 'test', '2026-01-01', 'test', 0),
                (7, 1, 'Supplier Refund', 1, 1, 2, 1, 0, 0, 0, 1,
                 'test', '2026-01-01', 'test', 0),
                (8, 1, 'Customer Refund', 2, 1, 1, 1, 0, 0, 1, 0,
                 'test', '2026-01-01', 'test', 0),
                (9, 1, 'Consulting Revenue', 1, 3, 0, 1, 0, 0, 0, 0,
                 'test', '2026-01-01', 'test', 0),
                (10, 1, 'Office Expense', 2, 2, 0, 1, 0, 0, 0, 0,
                 'test', '2026-01-01', 'test', 0);

            INSERT INTO DriverTrips (
                Id, CompanyId, DriverId, InvoiceId, BusinessPartnerId,
                InvoiceNumber, TripDate, Cost, CostNotes,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 1, 1, 1, 'INV-1', '2026-07-20', NULL, NULL,
                 'test', '2026-07-20', 'test', 0),
                (2, 1, 2, 2, 1, 'INV-2', '2026-07-21', 40, 'Fuel',
                 'test', '2026-07-21', 'test', 0),
                (3, 2, 3, 3, 3, 'INV-3', '2026-07-22', NULL, NULL,
                 'test', '2026-07-22', 'test', 0);

            INSERT INTO PartnerOpeningBalances (
                Id, CompanyId, BusinessPartnerId, DocumentNumber, DocumentDate,
                Currency, BalanceType, Amount, Notes,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 1, 'OPEN-1', '2026-07-01', 1, 1, 200, 'Opening',
                 'test', '2026-07-01', 'test', 0);

            INSERT INTO BusinessPartnerMovements (
                Id, CompanyId, BusinessPartnerId, InvoiceId, CashVoucherId,
                MovementType, MovementDate, Currency, Debit, Credit, Description,
                CreatedById, CreatedOn, CreatedByPc, IsDeleted)
            VALUES
                (1, 1, 1, 1, NULL, 1, '2026-07-10', 1, 100, 0,
                'Invoice movement', 'test', '2026-07-10', 'test', 0);

            INSERT INTO JournalEntries (
                Id, CompanyId, FiscalYearId, EntryNumber, EntryDate,
                Description, EntryType, SourceType, SourceId, SourceNumber,
                Status, PostedOn, CreatedById, CreatedOn, CreatedByPc,
                IsDeleted)
            VALUES
                (1001, 1, 1, 'JE-OPEN-CB-1', '2026-01-01', 'Cashbox opening', 3, 11, 1, 'MAIN', 1, '2026-01-01', 'test', '2026-01-01', 'test', 0),
                (1002, 1, 1, 'JE-OPEN-CB-2', '2026-01-01', 'Cashbox opening', 3, 11, 2, 'SECOND', 1, '2026-01-01', 'test', '2026-01-01', 'test', 0),
                (1003, 1, 1, 'JE-OPEN-CB-3', '2026-01-01', 'Cashbox opening', 3, 11, 3, 'INACTIVE', 1, '2026-01-01', 'test', '2026-01-01', 'test', 0),
                (1004, 2, 1, 'JE-OPEN-CB-4', '2026-01-01', 'Cashbox opening', 3, 11, 4, 'MAIN', 1, '2026-01-01', 'test', '2026-01-01', 'test', 0),
                (1005, 1, 1, 'JE-OPEN-CB-5', '2026-01-01', 'Cashbox opening', 3, 11, 5, 'USD', 1, '2026-01-01', 'test', '2026-01-01', 'test', 0),
                (1006, 1, 1, 'JE-OPEN-CB-6', '2026-01-01', 'Cashbox opening', 3, 11, 6, 'EUR', 1, '2026-01-01', 'test', '2026-01-01', 'test', 0),
                (1010, 1, 1, 'JE-OPEN-BP-1', '2026-07-01', 'Partner opening', 3, 9, 1, 'OPEN-1', 1, '2026-07-01', 'test', '2026-07-01', 'test', 0),
                (1011, 1, 1, 'JE-INV-1', '2026-07-10', 'Invoice posting', 4, 1, 1, 'INV-1', 1, '2026-07-10', 'test', '2026-07-10', 'test', 0);

            INSERT INTO JournalEntryLines (
                Id, CompanyId, JournalEntryId, AccountId, PartyType, PartyId,
                Description, Debit, Credit, Currency, ExchangeRate,
                TransactionDebit, TransactionCredit, CreatedById, CreatedOn,
                CreatedByPc, IsDeleted)
            VALUES
                (1001, 1, 1001, 1, 5, 1, 'Cashbox opening', 1000, 0, 1, 1, 1000, 0, 'test', '2026-01-01', 'test', 0),
                (1002, 1, 1002, 1, 5, 2, 'Cashbox opening', 500, 0, 1, 1, 500, 0, 'test', '2026-01-01', 'test', 0),
                (1003, 1, 1003, 1, 5, 3, 'Cashbox opening', 500, 0, 1, 1, 500, 0, 'test', '2026-01-01', 'test', 0),
                (1004, 2, 1004, 1, 5, 4, 'Cashbox opening', 1000, 0, 1, 1, 1000, 0, 'test', '2026-01-01', 'test', 0),
                (1005, 1, 1005, 1, 5, 5, 'Cashbox opening', 100, 0, 2, 1, 100, 0, 'test', '2026-01-01', 'test', 0),
                (1006, 1, 1006, 1, 5, 6, 'Cashbox opening', 100, 0, 3, 1, 100, 0, 'test', '2026-01-01', 'test', 0),
                (1010, 1, 1010, 1, 1, 1, 'Partner opening', 200, 0, 1, 1, 200, 0, 'test', '2026-07-01', 'test', 0),
                (1011, 1, 1011, 1, 1, 1, 'Invoice posting', 100, 0, 1, 1, 100, 0, 'test', '2026-07-10', 'test', 0);
            """);
    }

    private sealed record TestCurrentCompanyContext(int CompanyId)
        : ICurrentCompanyContext;
}
