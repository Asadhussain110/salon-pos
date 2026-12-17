# GOLDEN.md
# Hand-calculated data for E1 and E5 end-to-end scenarios

## E1: Till Session Golden Data

### Setup
- Opening cash: 5,000 (denominations: 1000x3, 500x2, 100x10)
- Owner top-up: 2,000 (denominations: 10x50, 20x50, 50x10)
- Owner withdrawal: 1,000

### Bills (5 total)
1. Cash bill: Services 1,000 + 2,000 = 3,000; line discount 100; subtotal 2,900; bill discount 100; tax 0; total 2,800; paid 1,000 cash + 1,000 easypaisa + 800 credit
2. Retail bill: 2x Shampoo @ 800 = 1,600; total 1,600; paid 1,600 cash
3. Custom bill: Bridal trial makeup 500; bill discount 10% = 50; total 450; paid 450 cash   [FIXED F-D iter-1: originally jazzcash, but bill 5 refunds cash - non-cash voids have no drawer movement (02 reverse_bill only reverses journal entries), so the method must be cash for the E1 cash-flow to be consistent]
4. Package bill: Bridal Basic (Haircut + Facial + Manicure) = 6,000; expanded lines; paid cash
5. Void bill: Custom bill #3 voided (wrong service); cash 450 returned to till

### Helper Payout
- Tea/snacks: 300 cash (category 5400)

### Expected Cash Calculation
```
Opening:                    5,000
+ Cash bill payments:       1,000 (bill 1) + 1,600 (bill 2) + 450 (bill 3) = 3,050
+ Cash dues received:       0
+ Owner top-ups:            2,000
- Cash payouts:             300
- Owner withdrawal:         1,000
- Cash advances/salary:     0
- Cash supplier payments:   0
- Cash voids/refunds:       450 (bill 3 void returns cash)
------------------------------------------------------------
Expected:                   8,300   [FIXED F-D iter-1: was 7,850 which omitted bill 3's cash payment]
```

### Closing Count
- Counted: 7,800 (denominations: 1000x7, 500x1, 100x2, 50x2)   [FIXED F18: original 1000x5,500x2,100x3,50x1 sums to 6,350, contradicting FIN-06 (total must equal the amount)]
- Variance: -500 (short)   [FIXED F-D iter-1: was -50, based on the wrong 7,850 expected]
- Cash Over/Short entry: -500 (expense 5800)

### Ledger Verification
- Trial balance: Debits = Credits
- Cash account (1000) = Closing counted cash (7,800)

---

## Slice 7 five-sale E1 fixture (hand calculation for 7.3)

The older 8,300 example above counts three cash receipts and their refund, omits the package payment and numbers the void as a sale. Keep it for the existing TillMath vector. For the integration test use a fresh branch, no prior balances, tax zero, a product cost of 500 each and the following five sales plus a separate void. FIN05_TillGoldenDay verified each drawer balance and both gross journal sides on the local harness in 7.3. The trial balances and dues below also matched after replay.

| Event | Drawer change (Rs) | Drawer (Rs) | Gross journal debits = credits (Rs per side) |
|---|---:|---:|---:|
| Counted opening | 5,000 | 5,000 | 5,000 |
| Owner cash in | 2,000 | 7,000 | 2,000 |
| 1. Services 3,000 less 100 line and 100 bill discounts. Cash 1,000, Easypaisa 1,000, credit 800 | 1,000 | 8,000 | 5,200 |
| 2. Two shampoos at 800, cash | 1,600 | 9,600 | 4,200 |
| 3. Custom service 500 less 50 bill discount, cash | 450 | 10,050 | 1,000 |
| 4. Package 6,000, cash | 6,000 | 16,050 | 12,000 |
| 5. Service 700, entirely on credit | 0 | 16,050 | 700 |
| Void sale 3 | -450 | 15,600 | 1,000 |
| Helper tea payout | -300 | 15,300 | 300 |
| Owner withdrawal | -1,000 | 14,300 | 1,000 |
| Count 13,800 (2 × 5,000, 3 × 1,000, 1 × 500, 3 × 100), approve | -500 | 13,800 | 500 |

Expected 14,300. Variance -500. Gross journal lines sum to 32,900 per side. Credit payments remain in receivables. The package is included once and voiding reverses all postings for sale 3.

| Trial balance after approval | Debit | Credit |
|---|---:|---:|
| 1000 cash | 13,800 | |
| 1020 wallet | 1,000 | |
| 1100 receivables | 1,500 | |
| 1200 inventory movement | | 1,000 |
| 3000 capital | | 7,000 |
| 3100 drawings | 1,000 | |
| 4000 service revenue | | 9,700 |
| 4100 retail revenue | | 1,600 |
| 4900 discounts | 200 | |
| 5000 cost of goods | 1,000 | |
| 5400 refreshments | 300 | |
| 5800 short | 500 | |
| **Net balances** | **19,300** | **19,300** |

---

## E5: Attendance Golden Data

### Week Schedule (Helper Sana)
- Weekday 0 (Sun): 22:00-06:00 next day, grace 10min (night shift)
- Weekday 1 (Mon): 10:00-19:00, grace 10min
- Weekday 2 (Tue): 10:00-19:00, grace 10min
- Weekday 3 (Wed): 10:00-19:00, grace 10min
- Weekday 4 (Thu): 10:00-19:00, grace 10min
- Weekday 5 (Fri): OFF
- Weekday 6 (Sat): 11:00-19:00, grace 10min

The concrete E5 week is 2026-11-02 through 2026-11-08 (Mon..Sun, Asia/Karachi).
Karachi is UTC+05:00 year-round. This extends the old draft E5, which omitted the
required leave and night-shift rows and said Days present=3 despite four completed
daytime rows. Wednesday is now a recorded leave; Thursday is a no-punch absent day.
All figures below are hand-calculated; rpt_attendance on 02 is the authority.

### Punches (Karachi Time)
| Work Date | Day | In | Out | Method | Notes |
|-----------|-----|-----|-----|--------|-------|
| Mon 2026-11-02 | 1 | 10:05 | 19:15 | pin | late_minutes 5; is_late FALSE (5 not > grace 10); OT 15min; 9.17h |
| Tue 2026-11-03 | 2 | 10:25 | 19:00 | pin | late_minutes 25; is_late TRUE (25 > grace 10, NOT 15); OT 0; 8.58h |
| Wed 2026-11-04 | 3 | (no punch) | (no punch) | leave | LEAVE, not absent |
| Thu 2026-11-05 | 4 | (no punch) | (no punch) | - | ABSENT |
| Fri 2026-11-06 | 5 | OFF | OFF | - | Off day |
| Sat 2026-11-07 | 6 | 11:10 | 19:30 | pin | late_minutes 10; is_late FALSE; OT 30min; 8.33h |
| Sun 2026-11-08 | 0 | 22:15 | Mon 06:30 | pin | work date remains Sun; late 15/is_late TRUE; OT 30min; 8.25h |

### Expected Report (rpt_attendance)
Columns mirror rpt_attendance exactly: late_minutes = greatest(0, floor((check_in - expected)/60));
is_late = floor((check_in - expected)/60) > grace_minutes (negative raw minute is NOT clamped first);
overtime = greatest(0, floor((check_out - expected_departure)/60)); hours = round(seconds/3600,2).
The SQL uses the first check-in of a work date and only that in-row's paired check-out.
| Work Date | Status | Check-in | Check-out | Late Min | Is Late | OT Min | Hours |
|-----------|--------|----------|-----------|----------|---------|--------|-------|
| Mon | present | 10:05 | 19:15 | 5 | false | 15 | 9.17 |
| Tue | present | 10:25 | 19:00 | 25 | true | 0 | 8.58 |
| Wed | leave | - | - | null | null | null | null |
| Thu | absent | - | - | null | null | null | null |
| Fri | off | - | - | null | null | null | null |
| Sat | present | 11:10 | 19:30 | 10 | false | 30 | 8.33 |
| Sun | present | 22:15 | Mon 06:30 | 15 | true | 30 | 8.25 |

### Summary (week)
- Complete daytime rows plus night-shift row: 4
- Days absent: 1
- Days leave: 1
- Times late (is_late): 2 (Tuesday, Sunday)
- Late minutes total (sum where is_late): 40 (Tuesday 25 + Sunday 15)
- Overtime minutes total: 75

The old draft's Thursday 09:55-18:50 row is kept as an ADDITIONAL on-time/early-exit
unit golden outside E5: late 0, is_late false, OT 0, hours 8.92. A further `in`/`out`
pair on the same work date is recorded but does not replace SQL's first-pair report row.
