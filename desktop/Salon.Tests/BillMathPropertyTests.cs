using FsCheck.Xunit;
using Npgsql;
using Salon.Core;
using FsCheck.Fluent;
using Xunit;

namespace Salon.Tests;

// Property tests: the .NET maths must satisfy the REAL SQL CHECK constraints on the
// local salon DB (02_salon_template.sql lines 601-683). Every case runs inside
// BEGIN..ROLLBACK against the real tables. If the harness DB is down these tests
// FAIL (they never skip).
//
// Key constraints under test (02):
//   bill_items: line_total = round(quantity * unit_price - discount_amount, 2)   (line 663)
//               discount_type <> 'percent' or discount_value <= 100              (line 662)
//               line_total >= 0, discount_amount >= 0                            (lines 649-650)
//   bills:      total = round(subtotal - discount_amount + tax_amount, 2)        (line 626)
//               discount_amount <= subtotal                                      (line 625)
//               discount_type <> 'percent' or discount_value <= 100              (line 624)
//   bill_payments: amount > 0                                                    (line 676)
//   K1 GAP (documented, not fixed in 01/04): no constraint that SUM(payments) = total,
//   so a mismatching payment set is accepted by the server - the CLIENT must block it.
[Collection("Salon harness")]
public class BillMathPropertyTests
{
    private static FsCheck.Gen<decimal> Decimal2(int minCents, int maxCents) =>
        Gen.Choose(minCents, maxCents).Select(c => c / 100m);

    private static FsCheck.Gen<decimal> QuantityGen() => Decimal2(1, 99999);        // 0.01 .. 999.99
    private static FsCheck.Gen<decimal> PriceGen() => Decimal2(0, 9999999);         // 0 .. 99999.99
    private static FsCheck.Gen<decimal> PercentGen() => Decimal2(0, 10000);         // 0 .. 100

    private static FsCheck.Gen<(decimal q, decimal p, DiscountType t, decimal v)> LineInputGen() =>
        from q in QuantityGen()
        from p in PriceGen()
        from kind in Gen.Choose(0, 2)
        from pct in PercentGen()
        select kind switch
        {
            1 => (q, p, DiscountType.Percent, pct),
            2 => (q, p, DiscountType.Amount, BillMath.Round2(q * p * pct / 100m)), // amount <= gross always
            _ => (q, p, DiscountType.None, 0m),
        };

    [Property(MaxTest = 40, QuietOnSuccess = true, DisplayName = "BIL-04/D5: SQL accepts every valid computed line_total")]
    public FsCheck.Property SQL_accepts_every_valid_computed_line_total() =>
        Prop.ForAll(LineInputGen().ToArbitrary(), input =>
        {
            var line = BillMath.ComputeLine(input.q, input.p, input.t, input.v);
            TestDb.InTx((conn, tx) =>
            {
                var (branch, billId) = InsertBill(conn, tx,
                    new BillTotals(line.LineTotal, DiscountType.None, 0m, 0m, 0m, line.LineTotal), DiscountType.None, 0m);
                InsertItem(conn, tx, billId, branch, "custom", line, input.q, input.p);
            });
            return true;
        });

    [Property(MaxTest = 40, QuietOnSuccess = true, DisplayName = "BIL-04: SQL rejects item percent discounts over 100")]
    public FsCheck.Property SQL_rejects_item_percent_over_100() =>
        Prop.ForAll(QuantityGen().ToArbitrary(), PriceGen().ToArbitrary(), (q, p) =>
        {
            var line = BillMath.ComputeLine(q, p, DiscountType.Percent, 50m);
            try
            {
                TestDb.InTx((conn, tx) =>
                {
                    var (branch, billId) = InsertBill(conn, tx,
                        new BillTotals(line.LineTotal, DiscountType.None, 0m, 0m, 0m, line.LineTotal), DiscountType.None, 0m);
                    InsertItem(conn, tx, billId, branch, "custom", line, q, p, DiscountType.Percent, 150m);
                });
                return false; // SQL accepted - must not happen
            }
            // Inline table CHECKs get PostgreSQL's _checkN suffix. The similarly
            // named column constraint bill_items_discount_value_check only checks >= 0.
            catch (NpgsqlException e) when (IsCheckViolation(e, "bill_items_check2"))
            {
                return true;
            }
        });

    [Property(MaxTest = 40, QuietOnSuccess = true, DisplayName = "BIL-04/D5: SQL rejects a wrong line_total (rounding mismatch)")]
    public FsCheck.Property SQL_rejects_wrong_line_total() =>
        Prop.ForAll(LineInputGen().ToArbitrary(), input =>
        {
            var line = BillMath.ComputeLine(input.q, input.p, input.t, input.v);
            var wrong = line with { LineTotal = line.LineTotal + 0.01m };
            try
            {
                TestDb.InTx((conn, tx) =>
                {
                    var (branch, billId) = InsertBill(conn, tx,
                        new BillTotals(line.LineTotal, DiscountType.None, 0m, 0m, 0m, line.LineTotal), DiscountType.None, 0m);
                    InsertItem(conn, tx, billId, branch, "custom", wrong, input.q, input.p);
                });
                return false;
            }
            catch (NpgsqlException e) when (IsCheckViolation(e, "bill_items_check3"))
            {
                return true;
            }
        });

    private static FsCheck.Gen<(List<(decimal q, decimal p, LineResult line)> items, DiscountType bt, decimal bv, decimal taxRate)> BillInputGen() =>
        from n in Gen.Choose(1, 5)
        from a in LineInputGen()
        from b in LineInputGen()
        from c in LineInputGen()
        from d in LineInputGen()
        from e in LineInputGen()
        from kind in Gen.Choose(0, 2)
        from pct in PercentGen()
        from tax in PercentGen()
        let raw = new[] { a, b, c, d, e }.Take(n).ToList()
        let lines = raw.Select(i => BillMath.ComputeLine(i.q, i.p, i.t, i.v)).ToList()
        let subtotal = lines.Sum(l => l.LineTotal)
        let discount = kind switch
        {
            1 => (DiscountType.Percent, pct),
            2 => (DiscountType.Amount, BillMath.Round2(subtotal * pct / 100m)),
            _ => (DiscountType.None, 0m),
        }
        select (raw.Zip(lines, (r, l) => (r.q, r.p, l)).ToList(), discount.Item1, discount.Item2, tax);

    [Property(MaxTest = 40, QuietOnSuccess = true, DisplayName = "BIL-18/D5: SQL accepts every computed bill total (total = round(subtotal - discount + tax, 2))")]
    public FsCheck.Property SQL_accepts_every_computed_bill_total() =>
        Prop.ForAll(BillInputGen().ToArbitrary(), input =>
        {
            var totals = BillMath.ComputeTotals(
                input.items.Select(i => i.line).ToList(), input.bt, input.bv, input.taxRate);
            TestDb.InTx((conn, tx) =>
            {
                var (branch, billId) = InsertBill(conn, tx, totals, input.bt, input.bv);
                foreach (var item in input.items)
                    InsertItem(conn, tx, billId, branch, "custom", item.line, item.q, item.p);
            });
            return true;
        });

    [Property(MaxTest = 40, QuietOnSuccess = true, DisplayName = "BIL-04: SQL rejects a bill discount above subtotal")]
    public FsCheck.Property SQL_rejects_bill_discount_above_subtotal() =>
        Prop.ForAll(QuantityGen().ToArbitrary(), PriceGen().ToArbitrary(), (q, p) =>
        {
            var line = BillMath.ComputeLine(q, p, DiscountType.None, 0m);
            if (line.LineTotal <= 0m) return true; // nothing to discount
            try
            {
                TestDb.InTx((conn, tx) =>
                {
                    InsertBill(conn, tx,
                        new BillTotals(line.LineTotal, DiscountType.Amount, line.LineTotal + 0.01m, line.LineTotal + 0.01m, 0m, 0m),
                        DiscountType.Amount, line.LineTotal + 0.01m);
                });
                return false;
            }
            catch (NpgsqlException e) when (IsCheckViolation(e, "bills_check2"))
            {
                return true;
            }
        });

    [Property(MaxTest = 40, QuietOnSuccess = true, DisplayName = "BIL-08/K1: SQL ACCEPTS payment sets that do not sum to the total (gap must stay proven)")]
    public FsCheck.Property SQL_accepts_payment_mismatch_proving_K1_gap() =>
        Prop.ForAll(QuantityGen().ToArbitrary(), PriceGen().ToArbitrary(), PercentGen().ToArbitrary(), (q, p, taxRate) =>
        {
            var line = BillMath.ComputeLine(q, p, DiscountType.None, 0m);
            var totals = BillMath.ComputeTotals(new[] { line }, DiscountType.None, 0m, taxRate);
            if (totals.Total <= 0m) return true;
            TestDb.InTx((conn, tx) =>
            {
                var (branch, billId) = InsertBill(conn, tx, totals, DiscountType.None, 0m);
                InsertItem(conn, tx, billId, branch, "custom", line, q, p);
                // payments sum to total + 0.01 - the server has no sum check (K1)
                InsertPayment(conn, tx, billId, branch, "cash", totals.Total);
                InsertPayment(conn, tx, billId, branch, "cash", 0.01m);
            });
            return true; // accepted = the gap is real; client-side validation (BIL-08) is the mitigation
        });

    [Property(MaxTest = 40, QuietOnSuccess = true, DisplayName = "BIL-08: SQL rejects non-positive payment amounts")]
    public FsCheck.Property SQL_rejects_non_positive_payment() =>
        Prop.ForAll(QuantityGen().ToArbitrary(), PriceGen().ToArbitrary(), (q, p) =>
        {
            var line = BillMath.ComputeLine(q, p, DiscountType.None, 0m);
            if (line.LineTotal <= 0m) return true;
            try
            {
                TestDb.InTx((conn, tx) =>
                {
                    var (branch, billId) = InsertBill(conn, tx,
                        new BillTotals(line.LineTotal, DiscountType.None, 0m, 0m, 0m, line.LineTotal), DiscountType.None, 0m);
                    InsertItem(conn, tx, billId, branch, "custom", line, q, p);
                    InsertPayment(conn, tx, billId, branch, "cash", 0m);
                });
                return false;
            }
            catch (NpgsqlException e) when (IsCheckViolation(e, "bill_payments_amount_check"))
            {
                return true;
            }
        });

    private static FsCheck.Gen<decimal> Decimal3() =>
        from whole in Gen.Choose(0, 1000)
        from frac in Gen.Choose(1, 999)
        select whole + frac / 1000m; // >2 decimal places (third decimal non-zero most of the time)

    [Property(MaxTest = 30, QuietOnSuccess = true, DisplayName = "BIL-04/D5: inputs with more than 2 decimal places are rejected client-side")]
    public FsCheck.Property Client_rejects_sub_cent_operands() =>
        Prop.ForAll(Decimal3().ToArbitrary(), (decimal v) =>
        {
            if (decimal.Round(v, 2) == v) return true; // this value is actually 2dp
            try
            {
                BillMath.ComputeLine("x", 1m, v, DiscountType.None, 0m);
                return false; // accepted - must not happen
            }
            catch (BillValidationException)
            {
                return true;
            }
        });

    // ---------- helpers ----------

    private static bool IsCheckViolation(NpgsqlException e, string constraintName) =>
        e is PostgresException pe &&
        ((pe.SqlState == "23514" && pe.ConstraintName == constraintName) ||
         (pe.SqlState == "P0001" && pe.MessageText.Contains(constraintName, StringComparison.OrdinalIgnoreCase)));

    private static (string branch, Guid billId) InsertBill(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        BillTotals totals, DiscountType billDiscountType, decimal billDiscountValue)
    {
        var branch = TestDb.MainBranchIdAsync(conn, tx).GetAwaiter().GetResult();
        var dtype = billDiscountType;
        var dval = dtype == DiscountType.None ? 0m : billDiscountValue;
        var damt = totals.DiscountAmount; // use the computed value - never recompute money in tests
        using var cmd = new NpgsqlCommand(@"
            insert into public.bills (bill_no, branch_id, device_id, subtotal, discount_type, discount_value, discount_amount, tax_amount, total)
            values (@no, @branch, @device, @sub, @dtype, @dval, @damt, @tax, @total)
            returning id", conn, tx);
        cmd.Parameters.AddWithValue("no", "T-" + Guid.NewGuid().ToString("N")[..16]);
        cmd.Parameters.AddWithValue("branch", Guid.Parse(branch));
        cmd.Parameters.AddWithValue("device", Guid.Parse(TestDb.DeviceD1));
        cmd.Parameters.AddWithValue("sub", totals.Subtotal);
        cmd.Parameters.AddWithValue("dtype", dtype.ToString().ToLowerInvariant());
        cmd.Parameters.AddWithValue("dval", dval);
        cmd.Parameters.AddWithValue("damt", damt);
        cmd.Parameters.AddWithValue("tax", totals.TaxAmount);
        cmd.Parameters.AddWithValue("total", totals.Total);
        return (branch, (Guid)cmd.ExecuteScalar()!);
    }

    private static void InsertItem(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid billId, string branch, string itemType,
        LineResult line, decimal q, decimal p, DiscountType? overrideType = null, decimal? overrideValue = null)
    {
        var dtype = overrideType ?? line.DiscountType;
        decimal dval;
        decimal damt;
        if (overrideType != null)
        {
            dval = overrideValue ?? 0m;
            damt = dtype == DiscountType.None ? 0m
                 : dtype == DiscountType.Percent ? BillMath.Round2(q * p * (overrideValue ?? 0m) / 100m)
                 : (overrideValue ?? 0m);
        }
        else
        {
            dval = dtype == DiscountType.None ? 0m : line.DiscountValue;
            damt = line.DiscountAmount;
        }
        using var cmd = new NpgsqlCommand(@"
            insert into public.bill_items (bill_id, branch_id, device_id, item_type, description,
                                           quantity, unit_price, discount_type, discount_value, discount_amount, line_total)
            values (@bill, @branch, @device, @type, @desc, @q, @p, @dtype, @dval, @damt, @lt)", conn, tx);
        cmd.Parameters.AddWithValue("bill", billId);
        cmd.Parameters.AddWithValue("branch", Guid.Parse(branch));
        cmd.Parameters.AddWithValue("device", Guid.Parse(TestDb.DeviceD1));
        cmd.Parameters.AddWithValue("type", itemType);
        cmd.Parameters.AddWithValue("desc", "property test line");
        cmd.Parameters.AddWithValue("q", q);
        cmd.Parameters.AddWithValue("p", p);
        cmd.Parameters.AddWithValue("dtype", dtype.ToString().ToLowerInvariant());
        cmd.Parameters.AddWithValue("dval", dval);
        cmd.Parameters.AddWithValue("damt", damt);
        cmd.Parameters.AddWithValue("lt", line.LineTotal);
        cmd.ExecuteNonQuery();
    }

    private static void InsertPayment(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid billId, string branch, string method, decimal amount)
    {
        using var cmd = new NpgsqlCommand(@"
            insert into public.bill_payments (bill_id, branch_id, device_id, method, amount)
            values (@bill, @branch, @device, @method, @amount)", conn, tx);
        cmd.Parameters.AddWithValue("bill", billId);
        cmd.Parameters.AddWithValue("branch", Guid.Parse(branch));
        cmd.Parameters.AddWithValue("device", Guid.Parse(TestDb.DeviceD1));
        cmd.Parameters.AddWithValue("method", method);
        cmd.Parameters.AddWithValue("amount", amount);
        cmd.ExecuteNonQuery();
    }
}
