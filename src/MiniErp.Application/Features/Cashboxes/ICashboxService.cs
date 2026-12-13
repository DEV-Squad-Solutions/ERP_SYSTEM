using MiniErp.Application.Common.Models;
using MiniErp.Application.Common.Results;

namespace MiniErp.Application.Features.Cashboxes;

public interface ICashboxService
{
    Task<Result<PagedResponse<CashboxResponse>>> GetAllAsync(
        PaginationRequest pagination,
        CashboxFilterRequest? filters = null,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<CashboxSelectResponse>>> GetSelectAsync(
        CancellationToken cancellationToken = default);

    Task<Result<CashboxResponse>> GetByIdAsync(
        int id,
        CancellationToken cancellationToken = default);

    Task<Result<CashboxResponse>> AddAsync(
        CashboxRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<CashboxResponse>> UpdateAsync(
        int id,
        CashboxUpdateRequest request,
        CancellationToken cancellationToken = default);

    Task<Result> DeleteAsync(
        int id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Shows what a permanent delete would remove and what blocks it, so the
    /// caller can pick between deleting and archiving before anything happens.
    /// </summary>
    Task<Result<CashboxDeletionPreviewResponse>> PreviewDeletionAsync(
        int id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a cashbox row for good. Refused while any voucher, transfer,
    /// revaluation or live journal line still points at it.
    /// </summary>
    Task<Result> DeletePermanentlyAsync(
        int id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Hides a cashbox from every screen, picker and report while keeping its
    /// ledger history, after capturing its statement.
    /// </summary>
    Task<Result<CashboxArchiveResponse>> ArchiveAsync(
        int id,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the archived cashboxes with who archived them and when.</summary>
    Task<Result<IReadOnlyList<ArchivedCashboxResponse>>> GetArchivedAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Returns an archived cashbox to the active screens and pickers.</summary>
    Task<Result<ArchivedCashboxResponse>> RestoreAsync(
        int id,
        CancellationToken cancellationToken = default);
}
