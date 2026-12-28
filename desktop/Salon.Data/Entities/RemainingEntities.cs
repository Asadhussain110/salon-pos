using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;
using Salon.Core;

namespace Salon.Data;

public sealed record StaffPrivateDisplay(Guid StaffId, string MaskedCnic);

[Table("staff_private")]
[PrimaryKey(nameof(StaffId))]
public sealed record StaffPrivate(
    Guid StaffId, string Cnic, string? PinHash, int PinFailedCount, DateTimeOffset? PinLockedUntil,
    string? Address, string? EmergencyContact, DateTimeOffset UpdatedAt)
{
    public StaffPrivateDisplay ToDisplay() => new(StaffId, Normalization.MaskCnic(Cnic));
    public override string ToString() => $"StaffPrivate {{ StaffId = {StaffId}, Cnic = {Normalization.MaskCnic(Cnic)} }}";
}

[Table("staff_schedule")]
[PrimaryKey(nameof(StaffId), nameof(Weekday))]
public sealed record StaffSchedule(
    Guid StaffId, short Weekday, bool IsOff, TimeOnly? ExpectedArrival, TimeOnly? ExpectedDeparture,
    int GraceMinutes, DateTimeOffset UpdatedAt);

[Table("staff_leaves")]
public sealed record StaffLeave(
    Guid Id, Guid StaffId, DateOnly LeaveDate, string Kind, string? Note, Guid? CreatedBy, DateTimeOffset CreatedAt);

[Table("receivable_payments")]
public sealed record ReceivablePayment(
    Guid Id, Guid CustomerId, Guid? BillId, Guid BranchId, Guid DeviceId, string Method, decimal Amount,
    string? Reference, string? Note, DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt);

[Table("receivable_writeoffs")]
public sealed record ReceivableWriteoff(
    Guid Id, Guid CustomerId, Guid? BillId, Guid BranchId, Guid? DeviceId, decimal Amount, string Reason,
    DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt);

[Table("payable_payments")]
public sealed record PayablePayment(
    Guid Id, Guid? ExpenseId, Guid? PurchaseId, Guid BranchId, Guid DeviceId, decimal Amount, string Method,
    string? Reference, string? Note, DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt);

[Table("purchases")]
public sealed record Purchase(
    Guid Id, Guid BranchId, Guid DeviceId, Guid SupplierId, string? InvoiceNo, decimal TotalAmount, string? Note,
    DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt);

[Table("purchase_items")]
public sealed record PurchaseItem(
    Guid Id, Guid PurchaseId, Guid BranchId, Guid DeviceId, Guid? ProductId, string Description, string Category,
    decimal Quantity, decimal UnitCost, decimal LineTotal, DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt);

[Table("stock_movements")]
public sealed record StockMovement(
    Guid Id, Guid BranchId, Guid? DeviceId, Guid ProductId, decimal QuantityChange, string Reason,
    string? RefType, Guid? RefId, string? Note, DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt);

[Table("attendance_logs")]
public sealed record AttendanceLog(
    Guid Id, Guid StaffId, Guid BranchId, Guid DeviceId, string Kind, string Method, string? ReaderSerial,
    string? Note, DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt);

[Table("staff_advances")]
public sealed record StaffAdvance(
    Guid Id, Guid StaffId, Guid BranchId, Guid DeviceId, decimal Amount, string Method, string? Note,
    DateTimeOffset CreatedAt, Guid? CreatedBy, DateTimeOffset SyncedAt)
{
    public override string ToString() => "Staff advance";
}
