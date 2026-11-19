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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                property.SetColumnName(ToSnakeCase(property.Name));
            }
        }
    }

    private static string ToSnakeCase(string name)
    {
        var chars = name.Select((c, i) =>
            i > 0 && char.IsUpper(c) ? new[] { '_', char.ToLowerInvariant(c) } : new[] { char.ToLowerInvariant(c) });
        return string.Concat(chars.SelectMany(c => c));
    }
}
