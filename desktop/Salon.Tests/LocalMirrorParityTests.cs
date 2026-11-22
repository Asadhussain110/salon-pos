using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Salon.Core;
using Salon.Data;
using CoreSchedule = Salon.Core.StaffSchedule;

namespace Salon.Tests;

[Collection("Salon harness")]
public sealed class LocalMirrorParityTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonPosMirrorTests", Guid.NewGuid().ToString("N"));
    private string DatabasePath([CallerMemberName] string name = "") => Path.Combine(_directory, name + ".db");
    private string KeyPath([CallerMemberName] string name = "") => Path.Combine(_directory, name + ".key");
    private LocalDatabase Open([CallerMemberName] string name = "") =>
        LocalDatabase.Open(DatabasePath(name), KeyPath(name), new FakeKeyProtector());

    [Fact(DisplayName = "FIN-14/FIN-15: local dues and open bills match customer_dues_list and customer_open_bills")]
    public void FIN14_DuesAndOpenBills_MatchSql()
    {
        using var db = Open();
        TestDb.InTx((conn, tx) =>
        {
            var branch = Guid.Parse(TestDb.MainBranchIdAsync(conn, tx).GetAwaiter().GetResult());
            var device = Guid.Parse(TestDb.DeviceD1);
            var owner = OwnerId(conn, tx);
            var c1 = CustomerId(conn, tx, "03211234567");
            var c2 = CustomerId(conn, tx, "03211234568");
            var c3 = CustomerId(conn, tx, "03211234569");
            Exec(conn, tx, "update public.customers set credit_allowed=true where id in (@c1,@c2)",
                ("@c1", c1), ("@c2", c2));
            var t = new DateTimeOffset(2026, 11, 10, 4, 0, 0, TimeSpan.Zero);

            var billA = Guid.NewGuid();
            var billB = Guid.NewGuid();
            var billC = Guid.NewGuid();
            var billD = Guid.NewGuid();
            InsertBill(conn, tx, billA, "D1-900001", branch, device, c1, 1400m, "amount", 50m, 50m, 45m, 1395m, t.AddMinutes(10), owner);
            InsertItem(conn, tx, Guid.NewGuid(), billA, device, "Service A", 1m, 1000m, "amount", 100m, 100m, 900m, t.AddMinutes(10), owner);
            InsertItem(conn, tx, Guid.NewGuid(), billA, device, "Product A", 1m, 500m, "none", 0m, 0m, 500m, t.AddMinutes(10), owner);
            InsertPayment(conn, tx, Guid.NewGuid(), billA, device, "cash", 500m, t.AddMinutes(20), owner);
            InsertPayment(conn, tx, Guid.NewGuid(), billA, device, "credit", 895m, t.AddMinutes(20), owner);
            InsertReceivable(conn, tx, Guid.NewGuid(), c1, billA, branch, device, "cash", 100m, t.AddMinutes(30), owner);
            InsertReceivable(conn, tx, Guid.NewGuid(), c1, null, branch, device, "cash", 50m, t.AddMinutes(40), owner);

            InsertBill(conn, tx, billB, "D1-900002", branch, device, c1, 300m, "none", 0m, 0m, 0m, 300m, t.AddMinutes(50), owner);
            InsertItem(conn, tx, Guid.NewGuid(), billB, device, "Service B", 1m, 300m, "none", 0m, 0m, 300m, t.AddMinutes(50), owner);
            InsertPayment(conn, tx, Guid.NewGuid(), billB, device, "cash", 300m, t.AddMinutes(55), owner);

            InsertBill(conn, tx, billC, "D1-900003", branch, device, c2, 200m, "none", 0m, 0m, 0m, 200m, t.AddMinutes(60), owner);
            InsertItem(conn, tx, Guid.NewGuid(), billC, device, "Service C", 1m, 200m, "none", 0m, 0m, 200m, t.AddMinutes(60), owner);
            InsertPayment(conn, tx, Guid.NewGuid(), billC, device, "credit", 200m, t.AddMinutes(65), owner);
            InsertWriteoff(conn, tx, Guid.NewGuid(), c2, billC, branch, device, 20m, t.AddMinutes(70), owner);

            InsertBill(conn, tx, billD, "D1-900004", branch, device, c1, 400m, "none", 0m, 0m, 0m, 400m, t.AddMinutes(80), owner);
            InsertItem(conn, tx, Guid.NewGuid(), billD, device, "Service D", 1m, 400m, "none", 0m, 0m, 400m, t.AddMinutes(80), owner);
            InsertPayment(conn, tx, Guid.NewGuid(), billD, device, "cash", 400m, t.AddMinutes(85), owner);
            Exec(conn, tx, "update public.bills set status='void', void_reason='test', voided_at=@at where id=@id",
                ("@at", t.AddMinutes(90)), ("@id", billD));

            Authenticate(conn, tx);
            var sqlDues = QueryDues(conn, tx);
            var sqlAllDues = QueryDues(conn, tx, onlyWithDues: false);
            var sqlSearch = QueryDues(conn, tx, search: "Nadia");
            var sqlOpen1 = QueryOpenBills(conn, tx, c1);
            var sqlOpen2 = QueryOpenBills(conn, tx, c2);

            SeedLocalBase(db, branch, device, owner, c1, c2, c3);
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                AddLocalBill(context, billA, "D1-900001", branch, device, c1, 1400m, "amount", 50m, 50m, 45m, 1395m, t.AddMinutes(10), owner);
                AddLocalItem(context, billA, branch, device, "Service A", 1m, 1000m, "amount", 100m, 100m, 900m, t.AddMinutes(10), owner);
                AddLocalItem(context, billA, branch, device, "Product A", 1m, 500m, "none", 0m, 0m, 500m, t.AddMinutes(10), owner);
                AddLocalPayment(context, billA, branch, device, "cash", 500m, t.AddMinutes(20), owner);
                AddLocalPayment(context, billA, branch, device, "credit", 895m, t.AddMinutes(20), owner);
                AddLocalReceivable(context, c1, billA, branch, device, "cash", 100m, t.AddMinutes(30), owner);
                AddLocalReceivable(context, c1, null, branch, device, "cash", 50m, t.AddMinutes(40), owner);

                AddLocalBill(context, billB, "D1-900002", branch, device, c1, 300m, "none", 0m, 0m, 0m, 300m, t.AddMinutes(50), owner);
                AddLocalItem(context, billB, branch, device, "Service B", 1m, 300m, "none", 0m, 0m, 300m, t.AddMinutes(50), owner);
                AddLocalPayment(context, billB, branch, device, "cash", 300m, t.AddMinutes(55), owner);

                AddLocalBill(context, billC, "D1-900003", branch, device, c2, 200m, "none", 0m, 0m, 0m, 200m, t.AddMinutes(60), owner);
                AddLocalItem(context, billC, branch, device, "Service C", 1m, 200m, "none", 0m, 0m, 200m, t.AddMinutes(60), owner);
                AddLocalPayment(context, billC, branch, device, "credit", 200m, t.AddMinutes(65), owner);
                AddLocalWriteoff(context, c2, billC, branch, device, 20m, t.AddMinutes(70), owner);

                AddLocalBill(context, billD, "D1-900004", branch, device, c1, 400m, "none", 0m, 0m, 0m, 400m, t.AddMinutes(80), owner);
                AddLocalItem(context, billD, branch, device, "Service D", 1m, 400m, "none", 0m, 0m, 400m, t.AddMinutes(80), owner);
                AddLocalPayment(context, billD, branch, device, "cash", 400m, t.AddMinutes(85), owner);
                context.SaveChanges();
                context.ChangeTracker.Clear();
                var stored = context.Bills.AsNoTracking().Single(row => row.Id == billD);
                context.Bills.Update(stored with { Status = "void", VoidedAt = t.AddMinutes(90), VoidedBy = owner, VoidReason = "test" });
                context.SaveChanges();
            }

            Assert.Equal(sqlDues, LocalMirrors.CustomerDues(db));
            Assert.Equal(sqlAllDues, LocalMirrors.CustomerDues(db, onlyWithDues: false));
            Assert.Equal(sqlSearch, LocalMirrors.CustomerDues(db, search: "Nadia"));
            Assert.Equal(sqlOpen1, LocalMirrors.CustomerOpenBills(db, c1));
            Assert.Equal(sqlOpen2, LocalMirrors.CustomerOpenBills(db, c2));
        });
    }

    [Fact(DisplayName = "FIN-14/FIN-15: wildcard search is a documented local/SQL divergence (F28)")]
    public void FIN14_DuesSearch_WildcardsDivergeAsDocumented()
    {
        // SQL `like '%' || p_search || '%'` treats % and _ as wildcards; the local mirror uses
        // ordinal Contains. Percent matches every seeded customer server-side, none locally.
        // This pins the LIMITATION recorded in CRITIC_LOG F28 / OPEN_QUESTIONS FIN14-WILD so the
        // slice-6 UI knows it must escape wildcards; if this test ever starts passing, the
        // mirrors have been aligned and F28 can be closed.
        using var db = Open();
        TestDb.InTx((conn, tx) =>
        {
            var branch = Guid.Parse(TestDb.MainBranchIdAsync(conn, tx).GetAwaiter().GetResult());
            var device = Guid.Parse(TestDb.DeviceD1);
            var owner = OwnerId(conn, tx);
            var c1 = CustomerId(conn, tx, "03211234567");
            Authenticate(conn, tx);
            var sql = QueryDues(conn, tx, search: "%", onlyWithDues: false);
            SeedLocalBase(db, branch, device, owner, c1, Guid.NewGuid(), Guid.NewGuid());
            var local = LocalMirrors.CustomerDues(db, search: "%", onlyWithDues: false);

            Assert.Equal(3, sql.Count);
            Assert.Empty(local);
        });
    }

    [Fact(DisplayName = "FIN-14/F31: mid-pull orphan receipt does not crash the mirror and self-heals when the parent arrives")]
    public void FIN14_DuesMirror_MidPullOrphan_DeferredTransaction_SelfHeals()
    {
        using var db = Open();
        var branch = Guid.NewGuid();
        var device = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var known = Guid.NewGuid();
        var lateCustomer = Guid.NewGuid();
        var t = new DateTimeOffset(2026, 11, 10, 4, 0, 0, TimeSpan.Zero);
        SeedLocalBase(db, branch, device, owner, known, Guid.NewGuid(), Guid.NewGuid());

        using (var pull = db.BeginPullTransaction())
        {
            // ADR-004: the receivable_payments cursor delivered a receipt whose customers row has
            // not been applied yet. Outside a pull transaction this insert is rejected immediately
            // by FK 19 (proven below); defer_foreign_keys allows it TEMPORARILY inside the one
            // pull transaction so per-table cursor order cannot deadlock the pull.
            Exec(db, pull.Transaction, """
                insert into receivable_payments (id,customer_id,bill_id,branch_id,device_id,method,amount,reference,note,created_at,created_by,synced_at)
                values (@id,@customer,null,@branch,@device,'cash',75.00,null,null,@at,@by,@at)
                """,
                ("@id", Guid.NewGuid()), ("@customer", lateCustomer), ("@branch", branch), ("@device", device),
                ("@at", t), ("@by", owner));
            // The mirror runs MID-PULL and must not crash; the orphan is invisible until its
            // customer row arrives (the mirror skips rows whose customer is not yet present).
            var rows = LocalMirrors.CustomerDues(db, onlyWithDues: false);
            Assert.Equal(3, rows.Count);
            Assert.All(rows, row => Assert.Equal(0m, row.Dues));
            // The customers cursor catches up inside the SAME transaction; the constraint resolves.
            Exec(db, pull.Transaction, """
                insert into customers (id,phone,full_name,email,birthday,notes,credit_allowed,credit_limit,is_active,device_id,created_by,created_at,updated_at)
                values (@id,'03219999999','Late Arrival',null,null,null,false,null,true,null,null,@at,@at)
                """,
                ("@id", lateCustomer), ("@at", t));
            pull.Commit();
        }

        // After commit the self-healed balance is visible: the late customer nets -75.
        var after = LocalMirrors.CustomerDues(db, onlyWithDues: false);
        Assert.Equal(4, after.Count);
        Assert.Equal(-75m, after.Single(row => row.CustomerId == lateCustomer).Dues);
    }

    [Fact(DisplayName = "FIN-14/F31: an unresolved mid-pull orphan cannot commit and is rejected outright outside a pull")]
    public void FIN14_DuesMirror_UnresolvedOrphan_CannotCommit()
    {
        using var db = Open();
        var branch = Guid.NewGuid();
        var device = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var known = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var t = new DateTimeOffset(2026, 11, 10, 4, 0, 0, TimeSpan.Zero);
        SeedLocalBase(db, branch, device, owner, known, Guid.NewGuid(), Guid.NewGuid());
        string orphanSql = """
            insert into receivable_payments (id,customer_id,bill_id,branch_id,device_id,method,amount,reference,note,created_at,created_by,synced_at)
            values (@id,@customer,null,@branch,@device,'cash',75.00,null,null,@at,@by,@at)
            """;
        var orphanArgs = new (string Name, object? Value)[]
        {
            ("@id", Guid.NewGuid()), ("@customer", missing), ("@branch", branch), ("@device", device),
            ("@at", t), ("@by", owner),
        };

        using (var pull = db.BeginPullTransaction())
        {
            Exec(db, pull.Transaction, orphanSql, orphanArgs);
            // The mirror still answers mid-pull without crashing (F31 behavior kept).
            var rows = LocalMirrors.CustomerDues(db, onlyWithDues: false);
            Assert.Equal(3, rows.Count);
            Assert.All(rows, row => Assert.Equal(0m, row.Dues));
            // The parent never arrived: commit fails closed on the deferred constraint.
            var error = Assert.Throws<SqliteException>(pull.Commit);
            Assert.Equal(19, error.SqliteErrorCode);
        }
        // The failed pull left nothing behind.
        Assert.Equal(0L, Scalar(db, "select count(*) from receivable_payments;"));

        // And outside a deferred pull transaction the SAME insert is rejected immediately - the
        // F31 simulation now exercises a real constraint, not a PRAGMA no-op tautology.
        var immediate = Assert.Throws<SqliteException>(() => Exec(db, null, orphanSql, orphanArgs));
        Assert.Equal(19, immediate.SqliteErrorCode);
        Assert.Contains("FOREIGN KEY constraint failed", immediate.Message, StringComparison.Ordinal);
        Assert.Equal(0L, Scalar(db, "select count(*) from receivable_payments;"));
    }

    [Fact(DisplayName = "FIN-05: local expected till cash matches till_expected with voids, non-cash and out-of-window rows")]
    public void FIN05_ExpectedCash_MatchSql()
    {
        using var db = Open();
        TestDb.InTx((conn, tx) =>
        {
            var branch = Guid.Parse(TestDb.MainBranchIdAsync(conn, tx).GetAwaiter().GetResult());
            var device = Guid.Parse(TestDb.DeviceD1);
            var owner = OwnerId(conn, tx);
            var helper = HelperId(conn, tx);
            var customer = CustomerId(conn, tx, "03211234567");
            var t = new DateTimeOffset(2026, 11, 10, 4, 0, 0, TimeSpan.Zero);
            var session = Guid.NewGuid();
            var opened = t.AddHours(1);
            var closed = t.AddHours(11);

            InsertTillSession(conn, tx, session, branch, device, opened, owner, 5000m, closed, owner, 6750m);

            var paid = Guid.NewGuid();
            InsertBill(conn, tx, paid, "D1-910001", branch, device, customer, 500m, "none", 0m, 0m, 0m, 500m, t.AddHours(2), owner);
            InsertItem(conn, tx, Guid.NewGuid(), paid, device, "Paid", 1m, 500m, "none", 0m, 0m, 500m, t.AddHours(2), owner);
            InsertPayment(conn, tx, Guid.NewGuid(), paid, device, "cash", 500m, t.AddHours(2), owner);

            var voided = Guid.NewGuid();
            InsertBill(conn, tx, voided, "D1-910002", branch, device, customer, 600m, "none", 0m, 0m, 0m, 600m, t.AddMinutes(90), owner);
            InsertItem(conn, tx, Guid.NewGuid(), voided, device, "Voided", 1m, 600m, "none", 0m, 0m, 600m, t.AddMinutes(90), owner);
            InsertPayment(conn, tx, Guid.NewGuid(), voided, device, "cash", 600m, t.AddMinutes(90), owner);
            Exec(conn, tx, "update public.bills set status='void', void_reason='test', voided_at=@at where id=@id",
                ("@at", t.AddHours(9)), ("@id", voided));

            var late = Guid.NewGuid();
            InsertBill(conn, tx, late, "D1-910003", branch, device, customer, 700m, "none", 0m, 0m, 0m, 700m, t.AddHours(12), owner);
            InsertItem(conn, tx, Guid.NewGuid(), late, device, "Late", 1m, 700m, "none", 0m, 0m, 700m, t.AddHours(12), owner);
            InsertPayment(conn, tx, Guid.NewGuid(), late, device, "cash", 700m, t.AddHours(12), owner);

            var nonCash = Guid.NewGuid();
            InsertBill(conn, tx, nonCash, "D1-910004", branch, device, customer, 999m, "none", 0m, 0m, 0m, 999m, t.AddHours(2), owner);
            InsertItem(conn, tx, Guid.NewGuid(), nonCash, device, "Wallet", 1m, 999m, "none", 0m, 0m, 999m, t.AddHours(2), owner);
            InsertPayment(conn, tx, Guid.NewGuid(), nonCash, device, "easypaisa", 999m, t.AddHours(2), owner);

            InsertReceivable(conn, tx, Guid.NewGuid(), customer, null, branch, device, "cash", 100m, t.AddHours(3), owner);
            InsertTillEntry(conn, tx, Guid.NewGuid(), branch, device, "owner_cash_in", 2000m, t.AddHours(4), owner);
            InsertTillEntry(conn, tx, Guid.NewGuid(), branch, device, "owner_withdrawal", 300m, t.AddHours(5), owner);
            InsertExpense(conn, tx, Guid.NewGuid(), branch, device, "5600", "Tea", 150m, "paid", "cash", t.AddHours(6), owner);
            var unpaid = Guid.NewGuid();
            InsertExpense(conn, tx, unpaid, branch, device, "5200", "Utilities", 50m, "unpaid", null, t.AddHours(6), owner);
            var supplier = Guid.NewGuid();
            Exec(conn, tx, "insert into public.suppliers (id,name) values (@id,'Supplier')", ("@id", supplier));
            var purchase = Guid.NewGuid();
            InsertPurchase(conn, tx, purchase, branch, device, supplier, 250m, t.AddHours(7), owner);
            InsertPayable(conn, tx, Guid.NewGuid(), null, purchase, branch, device, 250m, "cash", t.AddHours(7), owner);
            InsertPayable(conn, tx, Guid.NewGuid(), unpaid, null, branch, device, 50m, "cash", t.AddHours(7).AddMinutes(30), owner);
            InsertAdvance(conn, tx, Guid.NewGuid(), helper, branch, device, 400m, "cash", t.AddHours(8), owner);
            Exec(conn, tx, """
                insert into public.salary_payments (staff_id,branch_id,device_id,kind,gross_amount,net_paid,method,created_at,created_by)
                values (@staff,@branch,@device,'salary',1000,1000,'cash',@at,@by)
                """, ("@staff", helper), ("@branch", branch), ("@device", device), ("@at", t.AddHours(8).AddMinutes(30)), ("@by", owner));

            Authenticate(conn, tx);
            using var query = new NpgsqlCommand("select public.till_expected(@session)", conn, tx);
            query.Parameters.AddWithValue("@session", session);
            var sqlExpected = (decimal)query.ExecuteScalar()!;

            SeedLocalBase(db, branch, device, owner, customer, Guid.NewGuid(), Guid.NewGuid());
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Staff.Add(LocalStaff(helper, "Sana Ali", "helper"));
                AddLocalTillSession(context, session, branch, device, opened, owner, 5000m, closed, owner, 6750m);
                AddLocalBill(context, paid, "D1-910001", branch, device, customer, 500m, "none", 0m, 0m, 0m, 500m, t.AddHours(2), owner);
                AddLocalItem(context, paid, branch, device, "Paid", 1m, 500m, "none", 0m, 0m, 500m, t.AddHours(2), owner);
                AddLocalPayment(context, paid, branch, device, "cash", 500m, t.AddHours(2), owner);
                AddLocalBill(context, voided, "D1-910002", branch, device, customer, 600m, "none", 0m, 0m, 0m, 600m, t.AddMinutes(90), owner);
                AddLocalItem(context, voided, branch, device, "Voided", 1m, 600m, "none", 0m, 0m, 600m, t.AddMinutes(90), owner);
                AddLocalPayment(context, voided, branch, device, "cash", 600m, t.AddMinutes(90), owner);
                AddLocalBill(context, late, "D1-910003", branch, device, customer, 700m, "none", 0m, 0m, 0m, 700m, t.AddHours(12), owner);
                AddLocalItem(context, late, branch, device, "Late", 1m, 700m, "none", 0m, 0m, 700m, t.AddHours(12), owner);
                AddLocalPayment(context, late, branch, device, "cash", 700m, t.AddHours(12), owner);
                AddLocalBill(context, nonCash, "D1-910004", branch, device, customer, 999m, "none", 0m, 0m, 0m, 999m, t.AddHours(2), owner);
                AddLocalItem(context, nonCash, branch, device, "Wallet", 1m, 999m, "none", 0m, 0m, 999m, t.AddHours(2), owner);
                AddLocalPayment(context, nonCash, branch, device, "easypaisa", 999m, t.AddHours(2), owner);
                AddLocalReceivable(context, customer, null, branch, device, "cash", 100m, t.AddHours(3), owner);
                AddLocalTillEntry(context, branch, device, "owner_cash_in", 2000m, t.AddHours(4), owner);
                AddLocalTillEntry(context, branch, device, "owner_withdrawal", 300m, t.AddHours(5), owner);
                AddLocalExpense(context, Guid.NewGuid(), branch, device, "5600", "Tea", 150m, "paid", "cash", t.AddHours(6), owner);
                AddLocalExpense(context, unpaid, branch, device, "5200", "Utilities", 50m, "unpaid", null, t.AddHours(6), owner);
                AddLocalPurchase(context, purchase, branch, device, supplier, 250m, t.AddHours(7), owner);
                AddLocalPayable(context, null, purchase, branch, device, 250m, "cash", t.AddHours(7), owner);
                AddLocalPayable(context, unpaid, null, branch, device, 50m, "cash", t.AddHours(7).AddMinutes(30), owner);
                AddLocalAdvance(context, helper, branch, device, 400m, "cash", t.AddHours(8), owner);
                context.SaveChanges();
                context.ChangeTracker.Clear();
                var stored = context.Bills.AsNoTracking().Single(row => row.Id == voided);
                context.Bills.Update(stored with { Status = "void", VoidedAt = t.AddHours(9), VoidedBy = owner, VoidReason = "test" });
                context.SaveChanges();
            }

            // 5000 + 500 + 600 - 600(void refund) + 100 + 2000 - 300 - 150 - 250 - 50 - 400 - 1000 salary = 5450.
            // counted 6750 leaves a +1300 till_variance entry that till_expected must exclude.
            Assert.Equal(5450m, sqlExpected);
            LocalCashPayments.Record(db, session, 1000m, t.AddHours(8).AddMinutes(30), owner);
            var localExpected = LocalMirrors.TillExpected(db, session);
            Assert.Equal(sqlExpected, localExpected.ExpectedCash);
            Assert.True(localExpected.IsEstimate);
        });
    }

    [Fact(DisplayName = "FIN-05/F37: cash pay from another PC is a pinned offline estimate divergence")]
    public void FIN05_TillExpected_OtherPcCashPay_IsLabelledEstimateDivergence()
    {
        using var db = Open();
        TestDb.InTx((conn, tx) =>
        {
            var branch = Guid.Parse(TestDb.MainBranchIdAsync(conn, tx).GetAwaiter().GetResult());
            var device = Guid.Parse(TestDb.DeviceD1);
            var owner = OwnerId(conn, tx);
            var helper = HelperId(conn, tx);
            var opened = new DateTimeOffset(2026, 11, 10, 5, 0, 0, TimeSpan.Zero);
            var closed = opened.AddHours(4);
            var session = Guid.NewGuid();
            InsertTillSession(conn, tx, session, branch, device, opened, owner, 5000m, closed, owner, 4000m);
            Exec(conn, tx, """
                insert into public.salary_payments (staff_id,branch_id,device_id,kind,gross_amount,net_paid,method,created_at,created_by)
                values (@staff,@branch,@device,'commission',1000,1000,'cash',@at,@by)
                """, ("@staff", helper), ("@branch", branch), ("@device", device),
                ("@at", opened.AddHours(1)), ("@by", owner));
            Authenticate(conn, tx);
            using var query = new NpgsqlCommand("select public.till_expected(@session)", conn, tx);
            query.Parameters.AddWithValue("@session", session);
            var authoritative = (decimal)query.ExecuteScalar()!;

            SeedLocalBase(db, branch, device, owner, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                AddLocalTillSession(context, session, branch, device, opened, owner, 5000m, closed, owner, 4000m);
                context.SaveChanges();
            }

            var estimate = LocalMirrors.TillExpected(db, session);
            Assert.Equal(4000m, authoritative);
            Assert.Equal(5000m, estimate.ExpectedCash); // Pinned -1000 server minus offline-estimate divergence.
            Assert.Equal(1000m, estimate.ExpectedCash - authoritative);
            Assert.True(estimate.IsEstimate);
        });
    }

    [Fact(DisplayName = "ATT-12: local attendance mirror matches rpt_attendance from local tables")]
    public void ATT12_AttendanceMirror_MatchSql()
    {
        using var db = Open();
        TestDb.InTx((conn, tx) =>
        {
            var branch = Guid.Parse(TestDb.MainBranchIdAsync(conn, tx).GetAwaiter().GetResult());
            var device = Guid.Parse(TestDb.DeviceD1);
            var owner = OwnerId(conn, tx);
            var staff = HelperId(conn, tx);
            Exec(conn, tx, "update public.staff set joined_on='2026-01-01' where id=@id", ("@id", staff));
            foreach (var schedule in AttendanceMathTests.E5Schedules().Values)
                InsertSchedule(conn, tx, staff, schedule);
            Exec(conn, tx, "insert into public.staff_leaves (staff_id,leave_date,kind,note) values (@s,'2026-11-04','leave','E5')",
                ("@s", staff));
            var punches = AttendanceMathTests.E5Punches().Select(punch => punch with { StaffId = staff }).ToArray();
            foreach (var punch in punches)
                InsertPunch(conn, tx, staff, branch, device, punch);

            Authenticate(conn, tx);
            using var query = new NpgsqlCommand(@"select staff_id,full_name,work_date,status,check_in,check_out,
                late_minutes,is_late,overtime_minutes,hours_worked
                from public.rpt_attendance('2026-11-02'::date,'2026-11-08'::date,@s)", conn, tx);
            query.Parameters.AddWithValue("@s", staff);
            using var reader = query.ExecuteReader();
            var sql = new List<SqlAttendanceRow>();
            while (reader.Read())
                sql.Add(new SqlAttendanceRow(reader.GetGuid(0), reader.GetString(1),
                    DateOnly.FromDateTime(reader.GetDateTime(2)), reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetDateTime(4),
                    reader.IsDBNull(5) ? null : reader.GetDateTime(5),
                    reader.IsDBNull(6) ? null : reader.GetInt32(6), reader.IsDBNull(7) ? null : reader.GetBoolean(7),
                    reader.IsDBNull(8) ? null : reader.GetInt32(8), reader.IsDBNull(9) ? null : reader.GetDecimal(9)));
            reader.Close();

            SeedLocalBase(db, branch, device, owner, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Staff.Add(LocalStaff(staff, "Sana Ali", "helper") with { JoinedOn = new DateOnly(2026, 1, 1) });
                foreach (var schedule in AttendanceMathTests.E5Schedules().Values)
                    context.StaffSchedule.Add(new Salon.Data.StaffSchedule(staff, (short)schedule.Weekday, schedule.IsOff,
                        schedule.ExpectedArrival, schedule.ExpectedDeparture, schedule.GraceMinutes, Now));
                context.StaffLeaves.Add(new StaffLeave(Guid.NewGuid(), staff, new DateOnly(2026, 11, 4), "leave", "E5", owner, Now));
                foreach (var punch in punches)
                    context.AttendanceLogs.Add(new AttendanceLog(Guid.NewGuid(), staff, branch, device,
                        punch.Kind, "pin", null, null, punch.AtUtc, owner, punch.AtUtc));
                context.SaveChanges();
            }

            var local = LocalMirrors.Attendance(db, staff, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 8),
                new DateOnly(2026, 11, 18));
            Assert.Equal(sql.Count, local.Count);
            foreach (var (expected, actual) in local.Zip(sql))
            {
                Assert.Equal(expected.WorkDate, actual.WorkDate);
                Assert.Equal(expected.Status, actual.Status);
                Assert.Equal(expected.CheckInUtc, actual.CheckIn);
                Assert.Equal(expected.CheckOutUtc, actual.CheckOut);
                Assert.Equal(expected.LateMinutes, actual.LateMinutes);
                Assert.Equal(expected.IsLate, actual.IsLate);
                Assert.Equal(expected.OvertimeMinutes, actual.OvertimeMinutes);
                Assert.Equal(expected.HoursWorked, actual.HoursWorked);
            }
        });
    }

    [Fact(DisplayName = "ATT-12/F33: not_in_yet today-boundary row matches rpt_attendance on the SQL run date")]
    public void ATT12_AttendanceMirror_TodayBoundary_NotInYet()
    {
        // F33: rpt_attendance uses now() for the today-dependent not_in_yet branch; the E5 parity set
        // only covers past dates. Seed a same-day check-in (Karachi-local) so both sides emit a
        // not_in_yet/present row for the actual SQL run date.
        using var db = Open();
        TestDb.InTx((conn, tx) =>
        {
            var branch = Guid.Parse(TestDb.MainBranchIdAsync(conn, tx).GetAwaiter().GetResult());
            var device = Guid.Parse(TestDb.DeviceD1);
            var owner = OwnerId(conn, tx);
            var staff = HelperId(conn, tx);
            Exec(conn, tx, "update public.staff set joined_on='2026-01-01' where id=@id", ("@id", staff));
            foreach (var schedule in AttendanceMathTests.E5Schedules().Values)
                InsertSchedule(conn, tx, staff, schedule);

            // Compute today's Karachi work date and this morning's check-in from the server's own clock.
            using var todayCmd = new NpgsqlCommand("select (now() at time zone 'Asia/Karachi')::date", conn, tx);
            var today = (DateOnly)todayCmd.ExecuteScalar()!;
            var checkInLocal = today.ToDateTime(new TimeOnly(9, 0));       // 09:00 Karachi
            var checkInUtc = new DateTimeOffset(checkInLocal, TimeSpan.FromHours(5)).ToUniversalTime();
            Exec(conn, tx, "insert into public.attendance_logs (staff_id,branch_id,device_id,kind,method,created_at) values (@s,@b,@d,'in','pin',@at)",
                ("@s", staff), ("@b", branch), ("@d", device), ("@at", checkInUtc));

            Authenticate(conn, tx);
            using var query = new NpgsqlCommand(@"select status,check_in from public.rpt_attendance(@d::date,@d::date,@s)", conn, tx);
            query.Parameters.AddWithValue("@d", today.ToDateTime(TimeOnly.MinValue));
            query.Parameters.AddWithValue("@s", staff);
            using var reader = query.ExecuteReader();
            Assert.True(reader.Read());
            var sqlStatus = reader.GetString(0);
            var sqlCheckIn = reader.IsDBNull(1) ? (DateTimeOffset?)null : new DateTimeOffset(reader.GetDateTime(1));
            reader.Close();

            SeedLocalBase(db, branch, device, owner, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Staff.Add(LocalStaff(staff, "Sana Ali", "helper") with { JoinedOn = new DateOnly(2026, 1, 1) });
                foreach (var schedule in AttendanceMathTests.E5Schedules().Values)
                    context.StaffSchedule.Add(new Salon.Data.StaffSchedule(staff, (short)schedule.Weekday, schedule.IsOff,
                        schedule.ExpectedArrival, schedule.ExpectedDeparture, schedule.GraceMinutes, Now));
                context.AttendanceLogs.Add(new AttendanceLog(Guid.NewGuid(), staff, branch, device,
                    "in", "pin", null, null, checkInUtc, owner, checkInUtc));
                context.SaveChanges();
            }

            var local = LocalMirrors.Attendance(db, staff, today, today, today);
            var row = Assert.Single(local);
            Assert.Equal(today, row.WorkDate);
            Assert.Equal(sqlStatus, row.Status);
            Assert.Equal(sqlCheckIn, row.CheckInUtc);
        });
    }

    [Fact(DisplayName = "FIN-05/F34: cash rows in a second branch do not change the session's expected cash")]
    public void FIN05_TillExpected_CrossBranchIsolation()
    {
        using var db = Open();
        var branchA = Guid.NewGuid();
        var branchB = Guid.NewGuid();
        var deviceA = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var t = new DateTimeOffset(2026, 11, 10, 4, 0, 0, TimeSpan.Zero);
        var session = Guid.NewGuid();
        var opened = t.AddHours(1);
        var closed = t.AddHours(11);

        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Database.EnsureCreated();
            context.Branches.Add(new Branch(branchA, "A", null, null, true, Now, Now));
            context.Branches.Add(new Branch(branchB, "B", null, null, true, Now, Now));
            context.Devices.Add(new Device(deviceA, branchA, "A", "D1", "windows", true, false, Now, Now));
            context.Staff.Add(LocalStaff(owner, "Owner", "owner"));
            context.AppState.Add(new AppState(1, "G", "S", null, "PKR", "Asia/Karachi", "{}", false, false, false, null, null, null, null, Now));
            context.Customers.Add(LocalCustomer(customer, "03211234567", "C"));

            AddLocalTillSession(context, session, branchA, deviceA, opened, owner, 1000m, closed, owner, 1300m);
            // In-window in-branch cash: +300.
            var billA = Guid.NewGuid();
            AddLocalBill(context, billA, "D1-1", branchA, deviceA, customer, 300m, "none", 0m, 0m, 0m, 300m, t.AddHours(2), owner);
            AddLocalItem(context, billA, branchA, deviceA, "A", 1m, 300m, "none", 0m, 0m, 300m, t.AddHours(2), owner);
            AddLocalPayment(context, billA, branchA, deviceA, "cash", 300m, t.AddHours(2), owner);
            // In-window cash in branch B: +5000 must NOT leak into A's expected cash.
            var billB = Guid.NewGuid();
            AddLocalBill(context, billB, "D1-2", branchB, deviceA, customer, 5000m, "none", 0m, 0m, 0m, 5000m, t.AddHours(2), owner);
            AddLocalItem(context, billB, branchB, deviceA, "B", 1m, 5000m, "none", 0m, 0m, 5000m, t.AddHours(2), owner);
            AddLocalPayment(context, billB, branchB, deviceA, "cash", 5000m, t.AddHours(2), owner);
            AddLocalReceivable(context, customer, null, branchB, deviceA, "cash", 700m, t.AddHours(3), owner);
            AddLocalTillEntry(context, branchB, deviceA, "owner_cash_in", 900m, t.AddHours(3), owner);
            context.SaveChanges();
        }

        // 1000 + 300 = 1300; branch B's 5000 + 700 + 900 are excluded.
        var local = LocalMirrors.TillExpected(db, session);
        Assert.Equal(1300m, local.ExpectedCash);
        Assert.True(local.IsEstimate);
    }

    private static DateTimeOffset Now => new(2026, 11, 21, 10, 0, 0, TimeSpan.Zero);

    private static void Exec(LocalDatabase db, SqliteTransaction? transaction, string sql,
        params (string Name, object? Value)[] args)
    {
        using var command = db.Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in args)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private static long Scalar(LocalDatabase db, string sql)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static void Authenticate(NpgsqlConnection conn, NpgsqlTransaction tx)
    {
        using var cmd = new NpgsqlCommand("set local role authenticated; set local \"request.jwt.claims\" = '{\"sub\":\"11111111-0000-0000-0000-000000000001\",\"role\":\"authenticated\"}'", conn, tx);
        cmd.ExecuteNonQuery();
    }

    private static Guid OwnerId(NpgsqlConnection conn, NpgsqlTransaction tx) => ScalarGuid(conn, tx,
        "select id from public.staff where role='owner' order by created_at limit 1");

    private static Guid HelperId(NpgsqlConnection conn, NpgsqlTransaction tx) => ScalarGuid(conn, tx,
        "select id from public.staff where full_name='Sana Ali'");

    private static Guid CustomerId(NpgsqlConnection conn, NpgsqlTransaction tx, string phone) => ScalarGuid(conn, tx,
        "select id from public.customers where phone=@phone", ("@phone", phone));

    private static Guid ScalarGuid(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return (Guid)cmd.ExecuteScalar()!;
    }

    private static void Exec(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static void InsertBill(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, string billNo, Guid branch,
        Guid device, Guid? customer, decimal subtotal, string discountType, decimal discountValue, decimal discountAmount,
        decimal tax, decimal total, DateTimeOffset createdAt, Guid owner) =>
        Exec(conn, tx, """
            insert into public.bills (id,bill_no,branch_id,device_id,customer_id,subtotal,discount_type,discount_value,
              discount_amount,tax_amount,total,created_at,created_by)
            values (@id,@no,@branch,@device,@customer,@subtotal,@dtype,@dvalue,@damount,@tax,@total,@at,@by)
            """, ("@id", id), ("@no", billNo), ("@branch", branch), ("@device", device), ("@customer", customer),
            ("@subtotal", subtotal), ("@dtype", discountType), ("@dvalue", discountValue), ("@damount", discountAmount),
            ("@tax", tax), ("@total", total), ("@at", createdAt), ("@by", owner));

    private static void InsertItem(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid bill, Guid device,
        string description, decimal quantity, decimal unitPrice, string discountType, decimal discountValue,
        decimal discountAmount, decimal lineTotal, DateTimeOffset createdAt, Guid owner) =>
        Exec(conn, tx, """
            insert into public.bill_items (id,bill_id,device_id,item_type,description,quantity,unit_price,
              discount_type,discount_value,discount_amount,line_total,created_at,created_by)
            values (@id,@bill,@device,'custom',@description,@qty,@price,@dtype,@dvalue,@damount,@line,@at,@by)
            """, ("@id", id), ("@bill", bill), ("@device", device), ("@description", description),
            ("@qty", quantity), ("@price", unitPrice), ("@dtype", discountType), ("@dvalue", discountValue),
            ("@damount", discountAmount), ("@line", lineTotal), ("@at", createdAt), ("@by", owner));

    private static void InsertPayment(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid bill, Guid device,
        string method, decimal amount, DateTimeOffset createdAt, Guid owner) =>
        Exec(conn, tx, "insert into public.bill_payments (id,bill_id,device_id,method,amount,created_at,created_by) values (@id,@bill,@device,@method,@amount,@at,@by)",
            ("@id", id), ("@bill", bill), ("@device", device), ("@method", method), ("@amount", amount),
            ("@at", createdAt), ("@by", owner));

    private static void InsertReceivable(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid customer, Guid? bill,
        Guid branch, Guid device, string method, decimal amount, DateTimeOffset createdAt, Guid owner) =>
        Exec(conn, tx, """
            insert into public.receivable_payments (id,customer_id,bill_id,branch_id,device_id,method,amount,created_at,created_by)
            values (@id,@customer,@bill,@branch,@device,@method,@amount,@at,@by)
            """, ("@id", id), ("@customer", customer), ("@bill", bill), ("@branch", branch), ("@device", device),
            ("@method", method), ("@amount", amount), ("@at", createdAt), ("@by", owner));

    private static void InsertWriteoff(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid customer, Guid? bill,
        Guid branch, Guid device, decimal amount, DateTimeOffset createdAt, Guid owner) =>
        Exec(conn, tx, """
            insert into public.receivable_writeoffs (id,customer_id,bill_id,branch_id,device_id,amount,reason,created_at,created_by)
            values (@id,@customer,@bill,@branch,@device,@amount,'test',@at,@by)
            """, ("@id", id), ("@customer", customer), ("@bill", bill), ("@branch", branch), ("@device", device),
            ("@amount", amount), ("@at", createdAt), ("@by", owner));

    private static void InsertTillSession(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid branch, Guid device,
        DateTimeOffset opened, Guid owner, decimal openingCash, DateTimeOffset closed, Guid closedBy, decimal counted) =>
        Exec(conn, tx, """
            insert into public.till_sessions (id,branch_id,device_id,opened_at,opened_by,opening_cash,closed_at,closed_by,closing_cash_counted)
            values (@id,@branch,@device,@opened,@by,@opening,@closed,@closedBy,@counted)
            """, ("@id", id), ("@branch", branch), ("@device", device), ("@opened", opened), ("@by", owner),
            ("@opening", openingCash), ("@closed", closed), ("@closedBy", closedBy), ("@counted", counted));

    private static void InsertTillEntry(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid branch, Guid device,
        string kind, decimal amount, DateTimeOffset createdAt, Guid owner) =>
        Exec(conn, tx, "insert into public.till_entries (id,branch_id,device_id,kind,amount,created_at,created_by) values (@id,@branch,@device,@kind,@amount,@at,@by)",
            ("@id", id), ("@branch", branch), ("@device", device), ("@kind", kind), ("@amount", amount),
            ("@at", createdAt), ("@by", owner));

    private static void InsertExpense(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid branch, Guid device,
        string account, string description, decimal amount, string status, string? paidVia, DateTimeOffset createdAt, Guid owner) =>
        Exec(conn, tx, """
            insert into public.expenses (id,branch_id,device_id,account_code,description,amount,payment_status,paid_via,created_at,created_by)
            values (@id,@branch,@device,@account,@description,@amount,@status,@via,@at,@by)
            """, ("@id", id), ("@branch", branch), ("@device", device), ("@account", account),
            ("@description", description), ("@amount", amount), ("@status", status), ("@via", paidVia),
            ("@at", createdAt), ("@by", owner));

    private static void InsertPurchase(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid branch, Guid device,
        Guid supplier, decimal amount, DateTimeOffset createdAt, Guid owner) =>
        Exec(conn, tx, "insert into public.purchases (id,branch_id,device_id,supplier_id,total_amount,created_at,created_by) values (@id,@branch,@device,@supplier,@amount,@at,@by)",
            ("@id", id), ("@branch", branch), ("@device", device), ("@supplier", supplier), ("@amount", amount),
            ("@at", createdAt), ("@by", owner));

    private static void InsertPayable(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid? expense, Guid? purchase,
        Guid branch, Guid device, decimal amount, string method, DateTimeOffset createdAt, Guid owner) =>
        Exec(conn, tx, """
            insert into public.payable_payments (id,expense_id,purchase_id,branch_id,device_id,amount,method,created_at,created_by)
            values (@id,@expense,@purchase,@branch,@device,@amount,@method,@at,@by)
            """, ("@id", id), ("@expense", expense), ("@purchase", purchase), ("@branch", branch), ("@device", device),
            ("@amount", amount), ("@method", method), ("@at", createdAt), ("@by", owner));

    private static void InsertAdvance(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, Guid staff, Guid branch,
        Guid device, decimal amount, string method, DateTimeOffset createdAt, Guid owner) =>
        Exec(conn, tx, "insert into public.staff_advances (id,staff_id,branch_id,device_id,amount,method,created_at,created_by) values (@id,@staff,@branch,@device,@amount,@method,@at,@by)",
            ("@id", id), ("@staff", staff), ("@branch", branch), ("@device", device), ("@amount", amount),
            ("@method", method), ("@at", createdAt), ("@by", owner));

    private static void InsertSchedule(NpgsqlConnection conn, NpgsqlTransaction tx, Guid staff, CoreSchedule schedule)
    {
        using var cmd = new NpgsqlCommand("insert into public.staff_schedule (staff_id,weekday,is_off,expected_arrival,expected_departure,grace_minutes) values (@s,@w,@off,@arr,@dep,@g)", conn, tx);
        cmd.Parameters.AddWithValue("@s", staff);
        cmd.Parameters.AddWithValue("@w", (short)schedule.Weekday);
        cmd.Parameters.AddWithValue("@off", schedule.IsOff);
        cmd.Parameters.Add("arr", NpgsqlTypes.NpgsqlDbType.Time).Value =
            schedule.ExpectedArrival.HasValue ? schedule.ExpectedArrival.Value.ToTimeSpan() : DBNull.Value;
        cmd.Parameters.Add("dep", NpgsqlTypes.NpgsqlDbType.Time).Value =
            schedule.ExpectedDeparture.HasValue ? schedule.ExpectedDeparture.Value.ToTimeSpan() : DBNull.Value;
        cmd.Parameters.AddWithValue("@g", schedule.GraceMinutes);
        cmd.ExecuteNonQuery();
    }

    private static void InsertPunch(NpgsqlConnection conn, NpgsqlTransaction tx, Guid staff, Guid branch, Guid device,
        AttendancePunch punch) =>
        Exec(conn, tx, "insert into public.attendance_logs (staff_id,branch_id,device_id,kind,method,created_at) values (@s,@b,@d,@k,'pin',@at)",
            ("@s", staff), ("@b", branch), ("@d", device), ("@k", punch.Kind), ("@at", punch.AtUtc));

    private static List<CustomerDue> QueryDues(NpgsqlConnection conn, NpgsqlTransaction tx, string? search = null, bool onlyWithDues = true)
    {
        using var cmd = new NpgsqlCommand("select customer_id,full_name,phone,dues,credit_limit,last_bill_at from public.customer_dues_list(@only,@search)", conn, tx);
        cmd.Parameters.AddWithValue("@only", onlyWithDues);
        cmd.Parameters.AddWithValue("@search", (object?)search ?? DBNull.Value);
        using var reader = cmd.ExecuteReader();
        var rows = new List<CustomerDue>();
        while (reader.Read())
            rows.Add(new CustomerDue(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetDecimal(3),
                reader.IsDBNull(4) ? null : reader.GetDecimal(4),
                reader.IsDBNull(5) ? null : new DateTimeOffset(reader.GetDateTime(5))));
        return rows;
    }

    private static List<CustomerOpenBill> QueryOpenBills(NpgsqlConnection conn, NpgsqlTransaction tx, Guid customer)
    {
        using var cmd = new NpgsqlCommand("select bill_id,bill_no,created_at,total,balance from public.customer_open_bills(@c)", conn, tx);
        cmd.Parameters.AddWithValue("@c", customer);
        using var reader = cmd.ExecuteReader();
        var rows = new List<CustomerOpenBill>();
        while (reader.Read())
            rows.Add(new CustomerOpenBill(reader.GetGuid(0), reader.GetString(1), new DateTimeOffset(reader.GetDateTime(2)),
                reader.GetDecimal(3), reader.GetDecimal(4)));
        return rows;
    }

    private static void SeedLocalBase(LocalDatabase db, Guid branch, Guid device, Guid owner, Guid c1, Guid c2, Guid c3)
    {
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.Database.EnsureCreated();
        context.Branches.Add(new Branch(branch, "Main Branch", null, null, true, Now, Now));
        context.Devices.Add(new Device(device, branch, "Front desk PC", "D1", "windows", true, false, Now, Now));
        context.Staff.Add(LocalStaff(owner, "Ayesha Khan", "owner"));
        context.AppState.Add(new AppState(1, "Glow", "Salon POS", null, "PKR", "Asia/Karachi", "{}", false,
            false, false, null, null, null, null, Now));
        context.Customers.Add(LocalCustomer(c1, "03211234567", "Imran Qureshi"));
        context.Customers.Add(LocalCustomer(c2, "03211234568", "Nadia Butt"));
        context.Customers.Add(LocalCustomer(c3, "03211234569", "Salman Mir"));
        context.SaveChanges();
    }

    private static Staff LocalStaff(Guid id, string name, string role) =>
        new(id, null, name, role, null, null, new DateOnly(2026, 1, 1), null, true, Now, Now);

    private static Customer LocalCustomer(Guid id, string phone, string name) =>
        new(id, phone, name, null, null, null, false, null, true, null, null, Now, Now);

    private static void AddLocalBill(SalonDbContext context, Guid id, string billNo, Guid branch, Guid device, Guid? customer,
        decimal subtotal, string discountType, decimal discountValue, decimal discountAmount, decimal tax, decimal total,
        DateTimeOffset createdAt, Guid owner) =>
        context.Bills.Add(new Bill(id, billNo, branch, device, customer, null, null, subtotal, discountType,
            discountValue, discountAmount, tax, total, "completed", null, null, null, null, createdAt, owner, createdAt));

    private static void AddLocalItem(SalonDbContext context, Guid bill, Guid branch, Guid device, string description,
        decimal quantity, decimal unitPrice, string discountType, decimal discountValue, decimal discountAmount,
        decimal lineTotal, DateTimeOffset createdAt, Guid owner) =>
        context.BillItems.Add(new BillItem(Guid.NewGuid(), bill, branch, device, "custom", null, null, null,
            description, quantity, unitPrice, discountType, discountValue, discountAmount, lineTotal, null, 0m, 0m, 0m,
            createdAt, owner, createdAt));

    private static void AddLocalPayment(SalonDbContext context, Guid bill, Guid branch, Guid device, string method,
        decimal amount, DateTimeOffset createdAt, Guid owner) =>
        context.BillPayments.Add(new BillPayment(Guid.NewGuid(), bill, branch, device, method, amount, null, createdAt, owner, createdAt));

    private static void AddLocalReceivable(SalonDbContext context, Guid customer, Guid? bill, Guid branch, Guid device,
        string method, decimal amount, DateTimeOffset createdAt, Guid owner) =>
        context.ReceivablePayments.Add(new ReceivablePayment(Guid.NewGuid(), customer, bill, branch, device, method,
            amount, null, null, createdAt, owner, createdAt));

    private static void AddLocalWriteoff(SalonDbContext context, Guid customer, Guid? bill, Guid branch, Guid device,
        decimal amount, DateTimeOffset createdAt, Guid owner) =>
        context.ReceivableWriteoffs.Add(new ReceivableWriteoff(Guid.NewGuid(), customer, bill, branch, device, amount,
            "test", createdAt, owner, createdAt));

    private static void AddLocalTillSession(SalonDbContext context, Guid id, Guid branch, Guid device, DateTimeOffset opened,
        Guid owner, decimal openingCash, DateTimeOffset closed, Guid closedBy, decimal counted) =>
        context.TillSessions.Add(new TillSession(id, branch, device, opened, owner, openingCash, null, closed, closedBy,
            counted, null, null, null, null, opened, opened, opened));

    private static void AddLocalTillEntry(SalonDbContext context, Guid branch, Guid device, string kind, decimal amount,
        DateTimeOffset createdAt, Guid owner) =>
        context.TillEntries.Add(new TillEntry(Guid.NewGuid(), branch, device, kind, amount, null, null, createdAt, owner, createdAt));

    private static void AddLocalExpense(SalonDbContext context, Guid id, Guid branch, Guid device, string account,
        string description, decimal amount, string status, string? paidVia, DateTimeOffset createdAt, Guid owner) =>
        context.Expenses.Add(new Expense(id, branch, device, account, description, amount, status, paidVia,
            null, null, createdAt, owner, createdAt));

    private static void AddLocalPurchase(SalonDbContext context, Guid id, Guid branch, Guid device, Guid supplier,
        decimal amount, DateTimeOffset createdAt, Guid owner) =>
        context.Purchases.Add(new Purchase(id, branch, device, supplier, null, amount, null, createdAt, owner, createdAt));

    private static void AddLocalPayable(SalonDbContext context, Guid? expense, Guid? purchase, Guid branch, Guid device,
        decimal amount, string method, DateTimeOffset createdAt, Guid owner) =>
        context.PayablePayments.Add(new PayablePayment(Guid.NewGuid(), expense, purchase, branch, device, amount, method,
            null, null, createdAt, owner, createdAt));

    private static void AddLocalAdvance(SalonDbContext context, Guid staff, Guid branch, Guid device, decimal amount,
        string method, DateTimeOffset createdAt, Guid owner) =>
        context.StaffAdvances.Add(new StaffAdvance(Guid.NewGuid(), staff, branch, device, amount, method, null, createdAt, owner, createdAt));

    private sealed class FakeKeyProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
