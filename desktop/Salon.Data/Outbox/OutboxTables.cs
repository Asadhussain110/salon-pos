namespace Salon.Data;

/// <summary>The exact D4 replicate list. Anything else, especially the NEVER-replicate tables, cannot enter the outbox.</summary>
public static class OutboxTables
{
    /// <summary>Tables that exist only in the encrypted local database and are never pushed.</summary>
    public static IReadOnlySet<string> LocalOnly { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "outbox", "local_device", "bill_counter", "local_cash_payments", "schema_version",
        "dead_letter_resolutions", "pull_cursors", "sync_error_events", "pin_unlock_states",
        "staff_pin_audit",
    };

    /// <summary>Exact /sql/02 tables whose authenticated UPDATE grant is revoked (SYN-10).</summary>
    public static IReadOnlySet<string> InsertOnly { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "bill_items", "bill_payments", "receivable_payments", "receivable_writeoffs", "expenses",
        "purchases", "purchase_items", "payable_payments", "stock_movements", "staff_advances",
        "till_entries", "attendance_logs",
    };

    public static IReadOnlySet<string> Replicated { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "branches",
        "staff",
        "staff_branches",
        "devices",
        "app_state",
        "salon_settings",
        "customers",
        "service_categories",
        "services",
        "packages",
        "package_items",
        "products",
        "bills",
        "bill_items",
        "bill_payments",
        "till_sessions",
        "till_entries",
        "expenses",
        "staff_private",
        "staff_schedule",
        "staff_leaves",
        "receivable_payments",
        "receivable_writeoffs",
        "payable_payments",
        "purchases",
        "purchase_items",
        "stock_movements",
        "attendance_logs",
        "staff_advances",
    };
}
