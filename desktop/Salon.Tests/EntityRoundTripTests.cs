using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Salon.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Salon.Tests;

public sealed class EntityRoundTripTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonPosEntityTests", Guid.NewGuid().ToString("N"));
    private LocalDatabase Open([CallerMemberName] string name = "") =>
        LocalDatabase.Open(
            Path.Combine(_directory, name + ".db"),
            Path.Combine(_directory, name + ".key"),
            new FakeKeyProtector());

    [Fact(DisplayName = "SEC-03: every core entity round-trips through the encrypted local DB")]
    public void SEC03_AllCoreEntities_RoundTrip_ThroughEncryptedDb()
    {
        using var db = Open();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Database.EnsureCreated();
            SeedCoreEntities(context);
        }

        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            Assert.Equal("Gulberg", context.Branches.Single().Name);
            Assert.Equal("Ayesha Khan", context.Staff.Single().FullName);
            Assert.Equal(1, context.StaffBranches.Count());
            Assert.Equal("Front desk", context.Devices.Single().Name);
            Assert.Equal("My Salon", context.AppState.Single().SalonName);
            Assert.Equal("pin", context.SalonSettings.Single().AttendanceMode);
            Assert.Equal("03001234567", context.Customers.Single().Phone);
            Assert.Equal("Hair", context.ServiceCategories.Single().Name);
            Assert.Equal("Haircut", context.Services.Single().Name);
            Assert.Equal("Bridal Basic", context.Packages.Single().Name);
            Assert.Equal(1, context.PackageItems.Count());
            Assert.Equal("Shampoo", context.Products.Single().Name);
            Assert.Equal("D1-000001", context.Bills.Single().BillNo);
            Assert.Equal("Haircut", context.BillItems.Single().Description);
            Assert.Equal("cash", context.BillPayments.Single().Method);
            Assert.Equal(5000m, context.TillSessions.Single().OpeningCash);
            Assert.Equal("owner_cash_in", context.TillEntries.Single().Kind);
            Assert.Equal("Tea", context.Expenses.Single().Description);
        }
    }

    [Fact(DisplayName = "SYN-02: client-generated Guid ids round-trip unchanged (UUIDv7 generator is slice 3)")]
    public void SYN02_ClientGeneratedGuidIds_RoundTrip_Unchanged()
    {
        using var db = Open();
        Dictionary<string, Guid> original;
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Database.EnsureCreated();
            SeedCoreEntities(context);
            original = new Dictionary<string, Guid>
            {
                [nameof(Branch)] = context.Branches.Single().Id,
                [nameof(Staff)] = context.Staff.Single().Id,
                [nameof(Device)] = context.Devices.Single().Id,
                [nameof(Customer)] = context.Customers.Single().Id,
                [nameof(ServiceCategory)] = context.ServiceCategories.Single().Id,
                [nameof(Service)] = context.Services.Single().Id,
                [nameof(Package)] = context.Packages.Single().Id,
                [nameof(Product)] = context.Products.Single().Id,
                [nameof(Bill)] = context.Bills.Single().Id,
                [nameof(BillItem)] = context.BillItems.Single().Id,
                [nameof(BillPayment)] = context.BillPayments.Single().Id,
                [nameof(TillSession)] = context.TillSessions.Single().Id,
                [nameof(TillEntry)] = context.TillEntries.Single().Id,
                [nameof(Expense)] = context.Expenses.Single().Id,
            };
        }

        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            Assert.Equal(original[nameof(Branch)], context.Branches.Single().Id);
            Assert.Equal(original[nameof(Staff)], context.Staff.Single().Id);
            Assert.Equal(original[nameof(Device)], context.Devices.Single().Id);
            Assert.Equal(original[nameof(Customer)], context.Customers.Single().Id);
            Assert.Equal(original[nameof(ServiceCategory)], context.ServiceCategories.Single().Id);
            Assert.Equal(original[nameof(Service)], context.Services.Single().Id);
            Assert.Equal(original[nameof(Package)], context.Packages.Single().Id);
            Assert.Equal(original[nameof(Product)], context.Products.Single().Id);
            Assert.Equal(original[nameof(Bill)], context.Bills.Single().Id);
            Assert.Equal(original[nameof(BillItem)], context.BillItems.Single().Id);
            Assert.Equal(original[nameof(BillPayment)], context.BillPayments.Single().Id);
            Assert.Equal(original[nameof(TillSession)], context.TillSessions.Single().Id);
            Assert.Equal(original[nameof(TillEntry)], context.TillEntries.Single().Id);
            Assert.Equal(original[nameof(Expense)], context.Expenses.Single().Id);
        }
    }

    [Fact(DisplayName = "SYN-06: entity table and column names exactly match /sql/02")]
    public void SYN06_EntitySchema_Parity_With_Sql02()
    {
        using var db = Open();
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.Database.EnsureCreated();

        var sql = File.ReadAllText(FindSql02());
        var sqlTables = ParseSqlTables(sql);
        var modelTables = context.Model.GetEntityTypes()
            .Where(entity => !OutboxTables.LocalOnly.Contains(entity.GetTableName()!))
            .ToDictionary(entity => entity.GetTableName()!, entity => entity.GetProperties().Select(p => p.GetColumnName()!).ToHashSet(StringComparer.Ordinal));

        Assert.Equal(29, modelTables.Count);
        foreach (var (table, columns) in modelTables)
        {
            Assert.True(sqlTables.TryGetValue(table, out var sqlColumns), $"Missing table in /sql/02: {table}");
            Assert.True(columns.SetEquals(sqlColumns), $"Column mismatch for {table}: EF={string.Join(',', columns)} SQL={string.Join(',', sqlColumns)}");
        }
    }

    [Fact(DisplayName = "SYN-06: forbidden tables have no entity")]
    public void SYN06_ForbiddenTables_HaveNoEntity()
    {
        using var db = Open();
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.Database.EnsureCreated();
        var tables = context.Model.GetEntityTypes().Select(entity => entity.GetTableName()!).ToList();
        var forbidden = new[]
        {
            "staff_pay", "salary_payments", "commission_rules", "ledger_accounts", "journal_entries", "journal_lines", "audit_log"
        };
        Assert.All(forbidden, table => Assert.DoesNotContain(table, tables));
    }

    [Fact(DisplayName = "SYN-06/F41: local model and SQLite schema declare exactly the /sql/02 foreign keys")]
    public void SYN06_ForeignKeys_MatchSql02()
    {
        using var db = Open();
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.Database.EnsureCreated();

        // Expected set: every /sql/02 REFERENCES whose child AND parent are both in the 29-table
        // replicate list. References whose principal is not replicated (auth.users, suppliers,
        // ledger_accounts) or that live on non-replicated tables are out of local scope by D4.
        // The pattern matches schema-qualified parents (auth.users, public.staff) explicitly so
        // out-of-scope references are EXCLUDED by the filter, never skipped by non-match.
        var sql = File.ReadAllText(FindSql02());
        var expected = new HashSet<(string Child, string Column, string Parent, string OnDelete)>();
        var parsedReferences = 0;
        foreach (Match table in Regex.Matches(sql, @"create\s+table\s+public\.(\w+)\s*\((.*?)\);",
                     RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            var child = table.Groups[1].Value;
            foreach (Match column in Regex.Matches(table.Groups[2].Value,
                         @"^\s*(\w+)\s+[^,]*?references\s+(?:(\w+)\.)?(\w+)\s*\((\w+)\)(?:\s+on\s+delete\s+(cascade|set\s+null|restrict|no\s+action))?",
                         RegexOptions.Multiline | RegexOptions.IgnoreCase))
            {
                parsedReferences++;
                var onDelete = column.Groups[5].Value.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
                if (OutboxTables.Replicated.Contains(child) &&
                    OutboxTables.Replicated.Contains(column.Groups[3].Value))
                    expected.Add((child, column.Groups[1].Value, column.Groups[3].Value,
                        onDelete.Length == 0 ? "noaction" : onDelete));
            }
        }
        // /sql/02 declares exactly 107 REFERENCES; a schema qualifier or line wrap that the
        // pattern missed would shrink this count and fail here instead of silently vanishing.
        Assert.Equal(107, parsedReferences);
        // Of those, 75 have both sides replicated (F41 enumeration).
        Assert.Equal(75, expected.Count);

        // The EF model declares exactly those relationships with matching delete behaviour.
        var model = context.Model.GetEntityTypes()
            .Where(entity => OutboxTables.Replicated.Contains(entity.GetTableName()!))
            .SelectMany(entity => entity.GetForeignKeys())
            .Select(fk => (
                Child: fk.DeclaringEntityType.GetTableName()!,
                Column: string.Join(",", fk.Properties.Select(property => property.GetColumnName())),
                Parent: fk.PrincipalEntityType.GetTableName()!,
                OnDelete: fk.DeleteBehavior switch
                {
                    DeleteBehavior.Cascade => "cascade",
                    DeleteBehavior.SetNull => "setnull",
                    DeleteBehavior.NoAction => "noaction",
                    _ => fk.DeleteBehavior.ToString().ToLowerInvariant(),
                }))
            .ToHashSet();
        Assert.Equal(expected, model);

        // The physical SQLite schema enforces them - pragma_foreign_key_list rows, not metadata claims.
        var physical = new HashSet<(string, string, string, string)>();
        using (var command = db.Connection.CreateCommand())
        {
            foreach (var child in OutboxTables.Replicated)
            {
                command.CommandText = $"PRAGMA foreign_key_list({child});";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    physical.Add((child, reader.GetString(3), reader.GetString(2),
                        reader.GetString(6).Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant()));
            }
        }
        Assert.Equal(expected, physical);
    }

    private static void SeedCoreEntities(SalonDbContext context)
    {
        var now = DateTimeOffset.UtcNow;
        var branch = new Branch(Guid.NewGuid(), "Gulberg", null, null, true, now, now);
        var staff = new Staff(Guid.NewGuid(), null, "Ayesha Khan", "owner", null, null, new DateOnly(2026, 1, 1), null, true, now, now);
        var staffBranch = new StaffBranch(staff.Id, branch.Id);
        var device = new Device(Guid.NewGuid(), branch.Id, "Front desk", "D1", "windows", false, false, now, now);
        var appState = new AppState(1, "My Salon", "Salon POS", null, "PKR", "Asia/Karachi", "{}", false, false, false, null, null, null, null, now);
        var settings = new SalonSettings(1, "pin", null, null, "Thank you", true, 0m, 0, now);
        var customer = new Customer(Guid.NewGuid(), "03001234567", "Sana", null, null, null, true, null, true, null, null, now, now);
        var category = new ServiceCategory(Guid.NewGuid(), "Hair", 0, true, now, now);
        var service = new Service(Guid.NewGuid(), category.Id, "Haircut", 500m, null, true, "local", null, now, now);
        var package = new Package(Guid.NewGuid(), "Bridal Basic", null, 5000m, true, "local", null, now, now);
        var packageItem = new PackageItem(package.Id, service.Id, 1m);
        var product = new Product(Guid.NewGuid(), null, "Shampoo", null, 300m, true, 0m, true, now, now);
        var bill = new Bill(
            Guid.NewGuid(), "D1-000001", branch.Id, device.Id, customer.Id, "Sana", "03001234567",
            500m, "none", 0m, 0m, 0m, 500m, "completed", null, null, null, null, now, null, now);
        var billItem = new BillItem(
            Guid.NewGuid(), bill.Id, branch.Id, device.Id, "service", service.Id, null, null,
            "Haircut", 1m, 500m, "none", 0m, 0m, 500m, null, 0m, 0m, 0m, now, null, now);
        var billPayment = new BillPayment(Guid.NewGuid(), bill.Id, branch.Id, device.Id, "cash", 500m, null, now, null, now);
        var tillSession = new TillSession(
            Guid.NewGuid(), branch.Id, device.Id, now, null, 5000m, null, null, null, null, null, null, null, null, now, now, now);
        var tillEntry = new TillEntry(Guid.NewGuid(), branch.Id, device.Id, "owner_cash_in", 2000m, null, null, now, null, now);
        var expense = new Expense(
            Guid.NewGuid(), branch.Id, device.Id, "5400", "Tea", 100m, "paid", "cash", null, null, now, null, now);

        context.AddRange(branch, staff, staffBranch, device, appState, settings, customer, category, service, package, packageItem, product, bill, billItem, billPayment, tillSession, tillEntry, expense);
        context.SaveChanges();
    }

    private static string FindSql02()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "sql", "02_salon_template.sql")))
            directory = directory.Parent;
        return directory is null ? throw new InvalidOperationException("Could not locate repo root containing sql/02_salon_template.sql") : Path.Combine(directory.FullName, "sql", "02_salon_template.sql");
    }

    private static Dictionary<string, HashSet<string>> ParseSqlTables(string sql)
    {
        var tables = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(sql, @"create\s+table\s+public\.(\w+)\s*\((.*?)\);", RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            var table = match.Groups[1].Value;
            var columns = match.Groups[2].Value
                .Split('\n')
                .Select(line => Regex.Match(line.Trim(), @"^([A-Za-z_][A-Za-z0-9_]*)\s+[A-Za-z]"))
                .Where(match => match.Success)
                .Select(match => match.Groups[1].Value)
                .Where(token => !new[] { "primary", "unique", "check", "exclude", "foreign", "constraint" }.Contains(token, StringComparer.Ordinal))
                .ToHashSet(StringComparer.Ordinal);
            tables[table] = columns;
        }
        return tables;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    private sealed class FakeKeyProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(b => (byte)(b ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(b => (byte)(b ^ 0xa5)).ToArray();
    }
}
