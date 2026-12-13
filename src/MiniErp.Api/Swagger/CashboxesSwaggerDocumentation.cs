using Microsoft.OpenApi;
using MiniErp.Api.Controllers;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace MiniErp.Api.Swagger;

public sealed class CashboxesSwaggerDocumentation : IOperationFilter
{
    public void Apply(
        OpenApiOperation operation,
        OperationFilterContext context)
    {
        if (context.MethodInfo.DeclaringType != typeof(CashboxesController))
        {
            return;
        }

        var documentation = context.MethodInfo.Name switch
        {
            nameof(CashboxesController.GetAll) => (
                "Get paginated cashboxes",
                SwaggerOperationDescription.Create(
                    "Returns cashboxes owned by the selected company with server-calculated current balances.",
                    "A bearer token with one company_id. Optional filters: search, code, name, currency, isActive, pageNumber, and pageSize.",
                    "Search and typed filters are combined with AND before deterministic pagination.",
                    "Deleted and other-company cashboxes are excluded.")),
            nameof(CashboxesController.GetSelect) => (
                "Get active cashbox options",
                SwaggerOperationDescription.Create(
                    "Returns active cashboxes with currency and current balance for voucher forms.",
                    "An authenticated bearer token with one company_id.",
                    "No request body.",
                    "Deleted, inactive, and other-company cashboxes are excluded.")),
            nameof(CashboxesController.GetById) => (
                "Get a cashbox",
                SwaggerOperationDescription.Create(
                    "Returns one cashbox and its derived current balance.",
                    "A positive route id and an authenticated company context.",
                    "No request body.",
                    "Missing, deleted, and other-company records return 404.")),
            nameof(CashboxesController.Create) => (
                "Create a cashbox",
                SwaggerOperationDescription.Create(
                    "Admin only. Creates a company cashbox without storing a mutable current balance.",
                    "Code, name, currency, openingBalance, isActive, and optional notes.",
                    "Code and name are unique within the selected company.",
                    "Duplicates return 409.")),
            nameof(CashboxesController.Update) => (
                "Update a cashbox",
                SwaggerOperationDescription.Create(
                    "Requires Execute permission on the cashbox. Updates its fields using optimistic concurrency. Transitioning from active to inactive requires exactly zero current native-currency balance in the company's current fiscal year; a missing current fiscal year cannot authorize deactivation.",
                    "Editable fields plus the original base64 rowVersion. updateLinkedTransactions is optional and defaults to false.",
                    "Opening balance and currency cannot change after any current or historical voucher exists. Name, notes, and activity-only edits preserve the unchanged opening journal. An edited openingExchangeRate affects this cashbox only unless updateLinkedTransactions is true; the cascade preserves posted standalone voucher snapshots. Inactive cashboxes disappear from active selectors while their records remain readable.",
                    "A stale token returns Cashboxes.Concurrency and requires reload. A nonzero native balance returns Cashboxes.NonZeroBalance (409); positive and negative balances both prevent deactivation.")),
            nameof(CashboxesController.Delete) => (
                "Delete an unused cashbox",
                SwaggerOperationDescription.Create(
                    "Requires Execute permission on the cashbox. Soft-deletes a cashbox after its remaining transaction dependencies have been cleared.",
                    "A positive route id.",
                    "Deleted voucher history does not prevent deletion. Any non-deleted voucher in any fiscal year, active transfer, or live cashbox journal entry prevents deletion. The cashbox's own opening journal is removed atomically through the existing posting workflow; closed-year accounting restrictions still apply.",
                    "Remaining vouchers return Cashboxes.HasVouchers (409); other live movements return Cashboxes.HasMovements (409).")),
            nameof(CashboxesController.GetDeletionPreview) => (
                "Preview deleting or archiving a cashbox",
                SwaggerOperationDescription.Create(
                    "Admin only. Reports what a permanent delete would remove, which linked records block it, and how many statement rows an archive would capture.",
                    "A positive route id.",
                    "Read-only: nothing is changed. Vouchers, transfers, revaluations and live journal entries block a permanent delete; the cashbox's own opening journal, its account mappings and its user permissions are removed with it.",
                    "Missing, deleted, and other-company records return 404. canDeletePermanently is false whenever blockers is not empty, and recommendedAction then points at the archive.")),
            nameof(CashboxesController.DeletePermanently) => (
                "Permanently delete an unused cashbox",
                SwaggerOperationDescription.Create(
                    "Admin only. Removes the cashbox row for good, together with its own opening-balance journal, its account mappings and its user permissions.",
                    "A positive route id.",
                    "Refused while any voucher (deleted or not), transfer, revaluation or live cashbox journal entry still references the cashbox, because removing it would break the ledger. The refusal names each blocking record with its count and points at the archive action. Works on an archived cashbox too.",
                    "Linked records return Cashboxes.HasLinkedRecords (409) and nothing is changed. A missing record returns 404.")),
            nameof(CashboxesController.Archive) => (
                "Archive a cashbox",
                SwaggerOperationDescription.Create(
                    "Admin only. Captures the cashbox statement, then hides the cashbox from every list, picker and report while its ledger history stays in the books.",
                    "A positive route id.",
                    "The response carries the statement as CSV with its row count, receipt and payment totals, and closing ledger balance, and the same figures are stored on the audit row. Archiving is allowed with movements, which is exactly when a permanent delete is refused.",
                    "A missing or already archived cashbox returns 404.")),
            nameof(CashboxesController.GetArchived) => (
                "List archived cashboxes",
                SwaggerOperationDescription.Create(
                    "Admin only. Returns every archived cashbox with its name, when it was archived, who archived it, its balance at that moment, its current ledger balance, its movement counts and whether a permanent delete is allowed now.",
                    "An authenticated admin token with one company_id.",
                    "No request body. The list is ordered newest archive first.",
                    "Only archived cashboxes appear here; active cashboxes never do.")),
            nameof(CashboxesController.Restore) => (
                "Restore an archived cashbox",
                SwaggerOperationDescription.Create(
                    "Admin only. Returns an archived cashbox to the active screens and pickers with its ledger balance intact.",
                    "A positive route id.",
                    "Restoring clears the archive marks and reactivates the cashbox. A live cashbox that took the same name while this one was archived blocks the restore.",
                    "A missing or not-archived cashbox returns 404. A duplicate name returns Cashboxes.NameExists (409).")),
            _ => default
        };

        if (documentation == default)
        {
            return;
        }

        operation.Summary = documentation.Item1;
        operation.Description = documentation.Item2;
        operation.OperationId = $"Cashboxes_{context.MethodInfo.Name}";
    }
}
