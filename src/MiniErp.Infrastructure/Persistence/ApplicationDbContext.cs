using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MiniErp.Domain.Entities.BusinessPartners;
using MiniErp.Domain.Entities.Accounting;
using MiniErp.Domain.Entities.CashManagement;
using MiniErp.Domain.Entities.Catalog;
using MiniErp.Domain.Entities.Companies;
using MiniErp.Domain.Entities.Containers;
using MiniErp.Domain.Entities.Employees;
using MiniErp.Domain.Entities.Inventory;
using MiniErp.Domain.Entities.Invoicing;
using MiniErp.Domain.Entities.Logistics;
using MiniErp.Domain.Entities.Payroll;
using MiniErp.Domain.Entities.ReferenceData;
using MiniErp.Infrastructure.Identity;

namespace MiniErp.Infrastructure.Persistence;

public sealed partial class ApplicationDbContext
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>
{
    public ApplicationDbContext(
        DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    public DbSet<Company> Companies => Set<Company>();

    public DbSet<CompanySettings> CompanySettings => Set<CompanySettings>();

    public DbSet<FiscalYear> FiscalYears => Set<FiscalYear>();

    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<FinancialStatementLine> FinancialStatementLines =>
        Set<FinancialStatementLine>();

    public DbSet<AccountStatementMapping> AccountStatementMappings =>
        Set<AccountStatementMapping>();

    public DbSet<AccountMapping> AccountMappings =>
        Set<AccountMapping>();

    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();

    public DbSet<JournalEntryLine> JournalEntryLines =>
        Set<JournalEntryLine>();

    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();

    public DbSet<BusinessPartner> BusinessPartners => Set<BusinessPartner>();

    public DbSet<Cashbox> Cashboxes => Set<Cashbox>();

    public DbSet<CashMovementType> CashMovementTypes =>
        Set<CashMovementType>();

    public DbSet<CashVoucher> CashVouchers => Set<CashVoucher>();

    public DbSet<CashboxTransfer> CashboxTransfers =>
        Set<CashboxTransfer>();

    public DbSet<CashboxRevaluation> CashboxRevaluations =>
        Set<CashboxRevaluation>();

    public DbSet<CashboxLifecycleAudit> CashboxLifecycleAudits =>
        Set<CashboxLifecycleAudit>();

    public DbSet<MonetaryAccountRevaluation> MonetaryAccountRevaluations =>
        Set<MonetaryAccountRevaluation>();

    public DbSet<PartnerOpeningBalance> PartnerOpeningBalances =>
        Set<PartnerOpeningBalance>();

    public DbSet<Driver> Drivers => Set<Driver>();

    public DbSet<Item> Items => Set<Item>();

    public DbSet<ItemUnit> ItemUnits => Set<ItemUnit>();

    public DbSet<ItemsCategory> ItemsCategories => Set<ItemsCategory>();

    public DbSet<Store> Stores => Set<Store>();

    public DbSet<Country> Countries => Set<Country>();

    public DbSet<Container> Containers => Set<Container>();

    public DbSet<StoreContainer> StoreContainers => Set<StoreContainer>();

    public DbSet<StockOpeningBalance> StockOpeningBalances =>
        Set<StockOpeningBalance>();

    public DbSet<StockOpeningBalanceLine> StockOpeningBalanceLines =>
        Set<StockOpeningBalanceLine>();

    public DbSet<StockAdjustment> StockAdjustments =>
        Set<StockAdjustment>();

    public DbSet<StockAdjustmentLine> StockAdjustmentLines =>
        Set<StockAdjustmentLine>();

    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();

    public DbSet<StockTransferLine> StockTransferLines =>
        Set<StockTransferLine>();

    public DbSet<InventoryCount> InventoryCounts =>
        Set<InventoryCount>();

    public DbSet<InventoryCountLine> InventoryCountLines =>
        Set<InventoryCountLine>();

    public DbSet<Invoice> Invoices => Set<Invoice>();

    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();

    public DbSet<ItemPricingExpense> ItemPricingExpenses =>
        Set<ItemPricingExpense>();

    public DbSet<InvoiceContainerLine> InvoiceContainerLines =>
        Set<InvoiceContainerLine>();

    public DbSet<InvoicePayment> InvoicePayments => Set<InvoicePayment>();

    public DbSet<ItemMovement> ItemMovements => Set<ItemMovement>();

    public DbSet<InventoryCostAllocation> InventoryCostAllocations =>
        Set<InventoryCostAllocation>();

    public DbSet<ItemStoreBalance> ItemStoreBalances =>
        Set<ItemStoreBalance>();

    public DbSet<ContainerMovement> ContainerMovements =>
        Set<ContainerMovement>();

    public DbSet<BusinessPartnerMovement> BusinessPartnerMovements =>
        Set<BusinessPartnerMovement>();

    public DbSet<DriverTrip> DriverTrips => Set<DriverTrip>();

    public DbSet<UserCompany> UserCompanies => Set<UserCompany>();

    public DbSet<UserCashboxPermission> UserCashboxPermissions => Set<UserCashboxPermission>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PayrollEntry> PayrollEntries => Set<PayrollEntry>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<EmployeeAttendance> EmployeeAttendances => Set<EmployeeAttendance>();
    public DbSet<EmployeeMovement> EmployeeMovements => Set<EmployeeMovement>();
    public DbSet<EmployeeOpeningBalance> EmployeeOpeningBalances => Set<EmployeeOpeningBalance>();
    public DbSet<DriverOpeningBalance> DriverOpeningBalances => Set<DriverOpeningBalance>();
    public DbSet<EntityIdentifierSequence> EntityIdentifierSequences =>Set<EntityIdentifierSequence>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);

        ConfigureTransactionFiscalYears(builder);

        var isSqlite = Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";
        builder.ApplyConfiguration(new Configurations.EmployeeConfiguration(isSqlite));

        if (isSqlite)
        {
            builder.Entity<RefreshToken>()
                .Property(token => token.RowVersion)
                .HasDefaultValueSql("randomblob(8)");
        }

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(user => user.CreatedOn)
                .HasDefaultValueSql(
                    isSqlite ? "CURRENT_TIMESTAMP" : "SYSUTCDATETIME()")
                .IsRequired();

            entity.HasIndex(user => new { user.CreatedOn, user.Id })
                .IsDescending(true, true);

            entity.Property(user => user.FirstName)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(user => user.LastName)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(user => user.ProfileImage)
                .IsRequired();
        });
    }
}
