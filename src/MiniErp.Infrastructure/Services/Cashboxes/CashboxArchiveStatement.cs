using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniErp.Domain.Entities.CashManagement;
using MiniErp.Domain.Enums;
using MiniErp.Infrastructure.Persistence;

namespace MiniErp.Infrastructure.Services.Cashboxes;

/// <summary>
/// Builds the closing statement of one cashbox from its posted ledger lines.
/// The ledger is the single source, so a voucher, a transfer and a manual
/// entry that share a document cannot be counted twice, and the closing
/// balance is the same figure the books carry for that cashbox.
/// </summary>
internal static class CashboxArchiveStatement
{
    internal sealed record Snapshot(
        int RowCount,
        decimal TotalReceipts,
        decimal TotalPayments,
        decimal ClosingBalance,
        string Csv);

    internal static async Task<Snapshot> BuildAsync(
        ApplicationDbContext dbContext,
        int companyId,
        Cashbox cashbox,
        CancellationToken cancellationToken)
    {
        var rows = await dbContext.JournalEntryLines
            .AsNoTracking()
            .Where(line =>
                line.CompanyId == companyId &&
                !line.IsDeleted &&
                line.JournalEntry.CompanyId == companyId &&
                !line.JournalEntry.IsDeleted &&
                line.JournalEntry.Status == JournalEntryStatus.Posted &&
                line.JournalEntry.ReversalOfEntryId == null &&
                line.JournalEntry.ReversedOn == null &&
                line.PartyType == JournalPartyType.Cashbox &&
                line.PartyId == cashbox.Id &&
                // Revaluation lines are carried in the base currency and are not
                // cashbox currency units, so they stay out of this statement.
                line.Currency == cashbox.Currency)
            .OrderBy(line => line.JournalEntry.EntryDate)
            .ThenBy(line => line.JournalEntry.Id)
            .ThenBy(line => line.Id)
            .Select(line => new
            {
                line.JournalEntry.EntryDate,
                line.JournalEntry.EntryNumber,
                line.JournalEntry.Description,
                line.JournalEntry.SourceType,
                line.TransactionDebit,
                line.TransactionCredit
            })
            .ToListAsync(cancellationToken);

        var csv = new StringBuilder();
        csv.Append("Date,EntryNumber,Description,SourceType,Debit,Credit,Balance,Currency\r\n");
        var running = 0m;
        var receipts = 0m;
        var payments = 0m;
        foreach (var row in rows)
        {
            running += row.TransactionDebit - row.TransactionCredit;
            receipts += row.TransactionDebit;
            payments += row.TransactionCredit;
            csv.Append(row.EntryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                .Append(',')
                .Append(Escape(row.EntryNumber))
                .Append(',')
                .Append(Escape(row.Description))
                .Append(',')
                .Append(Escape(row.SourceType?.ToString() ?? string.Empty))
                .Append(',')
                .Append(Money(row.TransactionDebit))
                .Append(',')
                .Append(Money(row.TransactionCredit))
                .Append(',')
                .Append(Money(running))
                .Append(',')
                .Append(cashbox.Currency.ToString())
                .Append("\r\n");
        }

        return new Snapshot(
            RowCount: rows.Count,
            TotalReceipts: receipts,
            TotalPayments: payments,
            ClosingBalance: running,
            Csv: csv.ToString());
    }

    // Journal amounts carry up to four decimals; formatting must never round a
    // stored figure away.
    private static string Money(decimal value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string Escape(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
}
