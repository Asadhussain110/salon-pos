using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Salon.Data;

[Table("branches")]
public sealed record Branch(Guid Id, string Name, string? Address, string? Phone, bool IsActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

[Table("staff")]
public sealed record Staff(Guid Id, Guid? AuthUserId, string FullName, string Role, string? Designation, string? Phone, DateOnly JoinedOn, DateOnly? LeftOn, bool IsActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

[Table("staff_branches")]
[PrimaryKey(nameof(StaffId), nameof(BranchId))]
public sealed record StaffBranch(Guid StaffId, Guid BranchId);

[Table("devices")]
public sealed record Device(Guid Id, Guid BranchId, string Name, string BillPrefix, string Platform, bool IsMainTillPc, bool IsRevoked, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

[Table("app_state")]
public sealed record AppState(short Id, string SalonName, string AppDisplayName, string? LogoUrl, string Currency, string Timezone, string Features, bool FingerprintEnabled, bool IsLocked, bool IsReadOnly, DateTimeOffset? ReadOnlyAfter, DateTimeOffset? LockAfter, string? LockMessage, DateTimeOffset? LicensePaidUntil, DateTimeOffset UpdatedAt);

[Table("salon_settings")]
public sealed record SalonSettings(short Id, string AttendanceMode, string? ReceiptHeader, string? ReceiptFooter, string WhatsappTemplate, bool EmailEnabled, decimal TaxRatePct, int DefaultGraceMinutes, DateTimeOffset UpdatedAt);

[Table("customers")]
public sealed record Customer(Guid Id, string Phone, string FullName, string? Email, DateOnly? Birthday, string? Notes, bool CreditAllowed, decimal? CreditLimit, bool IsActive, Guid? DeviceId, Guid? CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    /// <summary>SEC-06: log-safe rendering; phone/name/email/notes are personal data.</summary>
    public override string ToString() => $"Customer {{ Id = {Id}, IsActive = {IsActive} }}";
}

[Table("service_categories")]
public sealed record ServiceCategory(Guid Id, string Name, int SortOrder, bool IsActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

[Table("services")]
public sealed record Service(Guid Id, Guid? CategoryId, string Name, decimal Price, int? DurationMinutes, bool IsActive, string Source, Guid? AdminTemplateId, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

[Table("packages")]
public sealed record Package(Guid Id, string Name, string? Description, decimal Price, bool IsActive, string Source, Guid? AdminTemplateId, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

[Table("package_items")]
[PrimaryKey(nameof(PackageId), nameof(ServiceId))]
public sealed record PackageItem(Guid PackageId, Guid ServiceId, decimal Quantity);

[Table("products")]
public sealed record Product(Guid Id, string? Barcode, string Name, string? Category, decimal SalePrice, bool TrackStock, decimal ReorderLevel, bool IsActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

[Table("bills")]
public sealed record Bill(
    Guid Id, string BillNo, Guid BranchId, Guid DeviceId, Guid? CustomerId, string? CustomerName, string? CustomerPhone,
    decimal Subtotal, string DiscountType, decimal DiscountValue, decimal DiscountAmount, decimal TaxAmount, decimal Total,
    string Status, DateTimeOffset? VoidedAt, Guid? VoidedBy, string? VoidReason, string? Note,
    DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt);

[Table("bill_items")]
public sealed record BillItem(
    Guid Id, Guid BillId, Guid BranchId, Guid DeviceId, string ItemType, Guid? ServiceId, Guid? ProductId, Guid? PackageId,
    string Description, decimal Quantity, decimal UnitPrice, string DiscountType, decimal DiscountValue, decimal DiscountAmount, decimal LineTotal,
    Guid? StaffId, decimal UnitCost, decimal CommissionRatePct, decimal CommissionAmount, DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt);

[Table("bill_payments")]
public sealed record BillPayment(Guid Id, Guid BillId, Guid BranchId, Guid DeviceId, string Method, decimal Amount, string? Reference, DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt);

[Table("bill_shares")]
public sealed record BillShare(Guid Id, Guid BillId, Guid BranchId, Guid DeviceId, string Channel, string? ToAddress,
    DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt)
{
    public override string ToString() => $"BillShare {{ Id = {Id}, Channel = {Channel} }}";
}

[Table("bill_void_audit"), PrimaryKey(nameof(BillId))]
public sealed record BillVoidAudit(Guid BillId, Guid InitiatedBy, Guid ActorStaffId, DateTimeOffset CreatedAt);

[Table("drawer_opens")]
public sealed record DrawerOpen(Guid Id, Guid DeviceId, Guid ActorStaffId, DateTimeOffset CreatedAt);

[Table("till_sessions")]
public sealed record TillSession(
    Guid Id, Guid BranchId, Guid DeviceId, DateTimeOffset OpenedAt, Guid? OpenedBy, decimal OpeningCash, string? OpeningDenominations,
    DateTimeOffset? ClosedAt, Guid? ClosedBy, decimal? ClosingCashCounted, string? ClosingDenominations, Guid? ApprovedBy, DateTimeOffset? ApprovedAt,
    string? Note, DateTimeOffset CreatedAt, DateTimeOffset SyncedAt, DateTimeOffset UpdatedAt);

[Table("till_entries")]
public sealed record TillEntry(Guid Id, Guid BranchId, Guid DeviceId, string Kind, decimal Amount, string? Denominations, string? Note, DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt);

[Table("expenses")]
public sealed record Expense(
    Guid Id, Guid BranchId, Guid DeviceId, string AccountCode, string Description, decimal Amount, string PaymentStatus, string? PaidVia,
    DateOnly? DueDate, string? AttachmentUrl, DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt);
