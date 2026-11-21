using Microsoft.EntityFrameworkCore;

namespace Salon.Data;

public sealed class SalonDbContext(DbContextOptions<SalonDbContext> options) : DbContext(options)
{
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Staff> Staff => Set<Staff>();
    public DbSet<StaffBranch> StaffBranches => Set<StaffBranch>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<AppState> AppState => Set<AppState>();
    public DbSet<SalonSettings> SalonSettings => Set<SalonSettings>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<ServiceCategory> ServiceCategories => Set<ServiceCategory>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<Package> Packages => Set<Package>();
    public DbSet<PackageItem> PackageItems => Set<PackageItem>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Bill> Bills => Set<Bill>();
    public DbSet<BillItem> BillItems => Set<BillItem>();
    public DbSet<BillPayment> BillPayments => Set<BillPayment>();
    public DbSet<TillSession> TillSessions => Set<TillSession>();
    public DbSet<TillEntry> TillEntries => Set<TillEntry>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<StaffPrivate> StaffPrivate => Set<StaffPrivate>();
    public DbSet<StaffSchedule> StaffSchedule => Set<StaffSchedule>();
    public DbSet<StaffLeave> StaffLeaves => Set<StaffLeave>();
    public DbSet<ReceivablePayment> ReceivablePayments => Set<ReceivablePayment>();
    public DbSet<ReceivableWriteoff> ReceivableWriteoffs => Set<ReceivableWriteoff>();
    public DbSet<PayablePayment> PayablePayments => Set<PayablePayment>();
    public DbSet<Purchase> Purchases => Set<Purchase>();
    public DbSet<PurchaseItem> PurchaseItems => Set<PurchaseItem>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<AttendanceLog> AttendanceLogs => Set<AttendanceLog>();
    public DbSet<StaffAdvance> StaffAdvances => Set<StaffAdvance>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<LocalDevice> LocalDevices => Set<LocalDevice>();
    public DbSet<BillCounter> BillCounters => Set<BillCounter>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.Name));
            }
        }

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("outbox", table =>
            {
                table.HasCheckConstraint("ck_outbox_op", "op in ('insert', 'update')");
                table.HasCheckConstraint("ck_outbox_status", "status in ('pending', 'inflight', 'done', 'dead')");
            });
            entity.HasIndex(message => new { message.Status, message.Seq });
        });

        modelBuilder.Entity<LocalDevice>(entity =>
        {
            entity.ToTable("local_device", table =>
            {
                table.HasCheckConstraint("ck_local_device_singleton", "id = 1");
                table.HasCheckConstraint("ck_local_device_prefix",
                    "length(bill_prefix) between 1 and 6 and bill_prefix not glob '*[^A-Z0-9]*'");
            });
        });

        modelBuilder.Entity<BillCounter>(entity =>
        {
            entity.ToTable("bill_counter", table =>
                table.HasCheckConstraint("ck_bill_counter_last_number", "last_number >= 1"));
        });
    }

    private static string ToSnakeCase(string name)
    {
        var chars = name.Select((c, i) =>
            i > 0 && char.IsUpper(c) ? new[] { '_', char.ToLowerInvariant(c) } : new[] { char.ToLowerInvariant(c) });
        return string.Concat(chars.SelectMany(c => c));
    }
}
