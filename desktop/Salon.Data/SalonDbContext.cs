using Microsoft.EntityFrameworkCore;

namespace Salon.Data;

public sealed class SalonDbContext : DbContext
{
    public SalonDbContext(DbContextOptions<SalonDbContext> options) : base(options)
    {
        // Runtime half of the SYN-05 no-delete guarantee (see NeverDeleted below).
        SavingChanges += OnSavingChangesGuard;
    }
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
    public DbSet<BillShare> BillShares => Set<BillShare>();
    public DbSet<BillVoidAudit> BillVoidAudits => Set<BillVoidAudit>();
    public DbSet<DrawerOpen> DrawerOpens => Set<DrawerOpen>();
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

    /// <summary>D4/SYN-05: outbox and money rows are never deleted. Client sync is insert/update/PATCH only.</summary>
    public static readonly IReadOnlySet<Type> NeverDeleted = new HashSet<Type>
    {
        typeof(OutboxMessage), typeof(Bill), typeof(BillItem), typeof(BillPayment), typeof(BillShare), typeof(DrawerOpen), typeof(BillVoidAudit),
        typeof(TillSession), typeof(TillEntry), typeof(Expense), typeof(ReceivablePayment),
        typeof(ReceivableWriteoff), typeof(PayablePayment), typeof(Purchase), typeof(PurchaseItem),
        typeof(StockMovement), typeof(StaffAdvance),
    };

    /// <summary>Runtime half of the SYN-05 no-delete guarantee: SaveChanges refuses staged deletes of
    /// outbox or money rows however they were staged (Set.Remove, context.Remove, RemoveRange), closing
    /// the paths a static source scan cannot see. Raw SQL is covered by the source-scan test.</summary>
    private void OnSavingChangesGuard(object? sender, SavingChangesEventArgs args)
    {
        foreach (var entry in ChangeTracker.Entries())
            if (entry.State == EntityState.Deleted && NeverDeleted.Contains(entry.Entity.GetType()))
                throw new InvalidOperationException(
                    $"SYN-05/D4: {entry.Metadata.ClrType.Name} rows are never deleted; the change was rejected.");
    }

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
                table.HasCheckConstraint("ck_outbox_op", "op in ('insert', 'update', 'rpc')");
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

        modelBuilder.Entity<BillShare>(entity =>
        {
            entity.ToTable("bill_shares", table =>
                table.HasCheckConstraint("ck_bill_shares_channel", "channel in ('print', 'whatsapp', 'email')"));
            entity.HasOne<Bill>().WithMany().HasForeignKey(row => row.BillId);
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy);
        });
        modelBuilder.Entity<BillVoidAudit>(entity =>
        {
            entity.HasOne<Bill>().WithMany().HasForeignKey(row => row.BillId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.InitiatedBy).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.ActorStaffId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<DrawerOpen>(entity =>
        {
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.ActorStaffId);
        });
        ConfigureForeignKeys(modelBuilder);
    }

    /// <summary>
    /// SYN-06/F41: real local foreign keys. Every relationship declared here is copied verbatim from
    /// /sql/02 (verified by SYN06_ForeignKeys_MatchSql02). References whose principal is not in the
    /// 29-table D4 replicate list (staff.auth_user_id -> auth.users, purchases.supplier_id ->
    /// suppliers, expenses.account_code -> ledger_accounts) are deliberately NOT modelled locally.
    /// </summary>
    private static void ConfigureForeignKeys(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StaffBranch>(entity =>
        {
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.StaffId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<StaffPrivate>(entity =>
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.StaffId).OnDelete(DeleteBehavior.Cascade));
        modelBuilder.Entity<StaffSchedule>(entity =>
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.StaffId).OnDelete(DeleteBehavior.Cascade));
        modelBuilder.Entity<StaffLeave>(entity =>
        {
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.StaffId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<Device>(entity =>
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction));
        modelBuilder.Entity<Customer>(entity =>
        {
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<Service>(entity =>
            entity.HasOne<ServiceCategory>().WithMany().HasForeignKey(row => row.CategoryId).OnDelete(DeleteBehavior.NoAction));
        modelBuilder.Entity<PackageItem>(entity =>
        {
            entity.HasOne<Package>().WithMany().HasForeignKey(row => row.PackageId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Service>().WithMany().HasForeignKey(row => row.ServiceId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<TillSession>(entity =>
        {
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.OpenedBy).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.ClosedBy).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.ApprovedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<Bill>(entity =>
        {
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Customer>().WithMany().HasForeignKey(row => row.CustomerId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.VoidedBy).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<BillItem>(entity =>
        {
            entity.HasOne<Bill>().WithMany().HasForeignKey(row => row.BillId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Service>().WithMany().HasForeignKey(row => row.ServiceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Product>().WithMany().HasForeignKey(row => row.ProductId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Package>().WithMany().HasForeignKey(row => row.PackageId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.StaffId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<BillPayment>(entity =>
        {
            entity.HasOne<Bill>().WithMany().HasForeignKey(row => row.BillId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<ReceivablePayment>(entity =>
        {
            entity.HasOne<Customer>().WithMany().HasForeignKey(row => row.CustomerId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Bill>().WithMany().HasForeignKey(row => row.BillId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<ReceivableWriteoff>(entity =>
        {
            entity.HasOne<Customer>().WithMany().HasForeignKey(row => row.CustomerId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Bill>().WithMany().HasForeignKey(row => row.BillId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<TillEntry>(entity =>
        {
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        // expenses.account_code -> ledger_accounts and purchases.supplier_id -> suppliers are not
        // modelled: those principals are never replicated (D4), so no local constraint exists.
        modelBuilder.Entity<Expense>(entity =>
        {
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<Purchase>(entity =>
        {
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<PurchaseItem>(entity =>
        {
            entity.HasOne<Purchase>().WithMany().HasForeignKey(row => row.PurchaseId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Product>().WithMany().HasForeignKey(row => row.ProductId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<PayablePayment>(entity =>
        {
            entity.HasOne<Expense>().WithMany().HasForeignKey(row => row.ExpenseId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Purchase>().WithMany().HasForeignKey(row => row.PurchaseId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<StockMovement>(entity =>
        {
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Product>().WithMany().HasForeignKey(row => row.ProductId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<StaffAdvance>(entity =>
        {
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.StaffId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<AttendanceLog>(entity =>
        {
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.StaffId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Branch>().WithMany().HasForeignKey(row => row.BranchId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Device>().WithMany().HasForeignKey(row => row.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Staff>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        });
    }

    private static string ToSnakeCase(string name)
    {
        var chars = name.Select((c, i) =>
            i > 0 && char.IsUpper(c) ? new[] { '_', char.ToLowerInvariant(c) } : new[] { char.ToLowerInvariant(c) });
        return string.Concat(chars.SelectMany(c => c));
    }
}
