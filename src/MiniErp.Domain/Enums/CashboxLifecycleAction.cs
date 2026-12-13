namespace MiniErp.Domain.Enums;

/// <summary>
/// The irreversible or recorded action taken on a cashbox, stored so the
/// history of a cashbox outlives the cashbox row itself.
/// </summary>
public enum CashboxLifecycleAction
{
    PermanentDelete = 1,
    Archive = 2,
    Restore = 3
}
