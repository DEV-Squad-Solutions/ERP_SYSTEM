using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MiniErp.Api.Extensions;
using MiniErp.Api.Features.Cashboxes.Jobs;
using MiniErp.Api.Features.ExchangeRates.Jobs;
using MiniErp.Application.Common.Authentication;
using MiniErp.Application.Common.Models;
using MiniErp.Application.Features.Cashboxes;

namespace MiniErp.Api.Controllers;

[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
public sealed class CashboxesController(ICashboxService cashboxService)
    : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType<PagedResponse<CashboxResponse>>(
        StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAll(
        [FromQuery] PaginationRequest pagination,
        [FromQuery] CashboxFilterRequest filters,
        CancellationToken cancellationToken)
    {
        var result = await cashboxService.GetAllAsync(
            pagination,
            filters,
            cancellationToken);
        return this.ToActionResult(result);
    }

    [HttpGet("select")]
    [ProducesResponseType<IReadOnlyList<CashboxSelectResponse>>(
        StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSelect(
        CancellationToken cancellationToken)
    {
        var result = await cashboxService.GetSelectAsync(cancellationToken);
        return this.ToActionResult(result);
    }

    [HttpGet("{id:int}")]
    [ProducesResponseType<CashboxResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(
        int id,
        CancellationToken cancellationToken)
    {
        var result = await cashboxService.GetByIdAsync(
            id,
            cancellationToken);
        return this.ToActionResult(result);
    }

    [HttpPost]
    [ProducesResponseType<CashboxResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        CashboxRequest request,
        CancellationToken cancellationToken)
    {
        var result = await cashboxService.AddAsync(
            request,
            cancellationToken);
        if (result.IsSuccess)
        {
            var operationId = Guid.NewGuid();
            TryEnqueueRealtime<CashboxesRealtimeJob>(
                "Added",
                result.Value.Id,
                realtime => job => job.ExecuteAsync(realtime),
                operationId: operationId);
            if (request.OpeningExchangeRate.HasValue)
            {
                TryEnqueueRealtime<ExchangeRatesRealtimeJob>(
                    "Updated",
                    $"{result.Value.Currency}:{result.Value.OpeningBalanceDate}",
                    realtime => job => job.ExecuteAsync(realtime),
                    operationId: operationId);
            }
        }
        return result.IsFailure
            ? this.ToProblem(result.Errors)
            : CreatedAtAction(
                nameof(GetById),
                new { id = result.Value.Id },
                result.Value);
    }

    [HttpPut("{id:int}")]
    [ProducesResponseType<CashboxResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        int id,
        CashboxUpdateRequest request,
        CancellationToken cancellationToken)
    {
        var result = await cashboxService.UpdateAsync(
            id,
            request,
            cancellationToken);
        if (result.IsSuccess)
        {
            var operationId = Guid.NewGuid();
            TryEnqueueRealtime<CashboxesRealtimeJob>(
                "Updated",
                id,
                realtime => job => job.ExecuteAsync(realtime),
                operationId: operationId);
            if (request.OpeningExchangeRate.HasValue)
            {
                TryEnqueueRealtime<ExchangeRatesRealtimeJob>(
                    "Updated",
                    $"{result.Value.Currency}:{result.Value.OpeningBalanceDate}",
                    realtime => job => job.ExecuteAsync(realtime),
                    operationId: operationId);
            }
        }
        return this.ToActionResult(result);
    }

    [HttpDelete("{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(
        int id,
        CancellationToken cancellationToken)
    {
        var result = await cashboxService.DeleteAsync(
            id,
            cancellationToken);
        if (result.IsSuccess)
        {
            TryEnqueueRealtime<CashboxesRealtimeJob>(
                "Deleted",
                id,
                realtime => job => job.ExecuteAsync(realtime));
        }
        return this.ToActionResult(result);
    }

    [HttpGet("{id:int}/deletion-preview")]
    [Authorize(Roles = ApplicationRoles.Admin)]
    [ProducesResponseType<CashboxDeletionPreviewResponse>(
        StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDeletionPreview(
        int id,
        CancellationToken cancellationToken)
    {
        var result = await cashboxService.PreviewDeletionAsync(
            id,
            cancellationToken);
        return this.ToActionResult(result);
    }

    [HttpDelete("{id:int}/permanent")]
    [Authorize(Roles = ApplicationRoles.Admin)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeletePermanently(
        int id,
        CancellationToken cancellationToken)
    {
        var result = await cashboxService.DeletePermanentlyAsync(
            id,
            cancellationToken);
        if (result.IsSuccess)
        {
            TryEnqueueRealtime<CashboxesRealtimeJob>(
                "Deleted",
                id,
                realtime => job => job.ExecuteAsync(realtime));
        }
        return this.ToActionResult(result);
    }

    [HttpPost("{id:int}/archive")]
    [Authorize(Roles = ApplicationRoles.Admin)]
    [ProducesResponseType<CashboxArchiveResponse>(
        StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Archive(
        int id,
        CancellationToken cancellationToken)
    {
        var result = await cashboxService.ArchiveAsync(
            id,
            cancellationToken);
        if (result.IsSuccess)
        {
            TryEnqueueRealtime<CashboxesRealtimeJob>(
                "Updated",
                id,
                realtime => job => job.ExecuteAsync(realtime));
        }
        return this.ToActionResult(result);
    }

    [HttpGet("archived")]
    [Authorize(Roles = ApplicationRoles.Admin)]
    [ProducesResponseType<IReadOnlyList<ArchivedCashboxResponse>>(
        StatusCodes.Status200OK)]
    public async Task<IActionResult> GetArchived(
        CancellationToken cancellationToken)
    {
        var result = await cashboxService.GetArchivedAsync(cancellationToken);
        return this.ToActionResult(result);
    }

    [HttpPost("{id:int}/restore")]
    [Authorize(Roles = ApplicationRoles.Admin)]
    [ProducesResponseType<ArchivedCashboxResponse>(
        StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Restore(
        int id,
        CancellationToken cancellationToken)
    {
        var result = await cashboxService.RestoreAsync(
            id,
            cancellationToken);
        if (result.IsSuccess)
        {
            TryEnqueueRealtime<CashboxesRealtimeJob>(
                "Updated",
                id,
                realtime => job => job.ExecuteAsync(realtime));
        }
        return this.ToActionResult(result);
    }
}
