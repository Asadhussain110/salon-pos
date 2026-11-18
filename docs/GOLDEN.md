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
3. Custom bill: Bridal trial makeup 500; bill discount 10% = 50; total 450; paid 450 jazzcash
4. Package bill: Bridal Basic (Haircut + Facial + Manicure) = 6,000; expanded lines; paid cash
5. Void bill: Custom bill #3 voided (wrong service); cash 450 returned to till

### Helper Payout
- Tea/snacks: 300 cash (category 5400)

### Expected Cash Calculation
```
Opening:                    5,000
+ Cash bill payments:       1,000 (bill 1) + 1,600 (bill 2) = 2,600
+ Cash dues received:       0
+ Owner top-ups:            2,000
- Cash payouts:             300
- Owner withdrawal:         1,000
- Cash advances/salary:     0
- Cash supplier payments:   0
- Cash voids/refunds:       450 (bill 3 void returns cash)
------------------------------------------------------------
Expected:                   7,850
```

### Closing Count
- Counted: 7,800 (denominations: 1000x5, 500x2, 100x3, 50x1)
- Variance: -50 (short)
- Cash Over/Short entry: -50 (expense 5800)

### Ledger Verification
- Trial balance: Debits = Credits
- Cash account (1000) = Closing counted cash (7,800)

---

## E5: Attendance Golden Data

### Week Schedule (Helper Sana)
- Weekday 0 (Sun): OFF
- Weekday 1 (Mon): 10:00-19:00, grace 10min
- Weekday 2 (Tue): 10:00-19:00, grace 10min
- Weekday 3 (Wed): 10:00-19:00, grace 10min
- Weekday 4 (Thu): 10:00-19:00, grace 10min
- Weekday 5 (Fri): OFF
- Weekday 6 (Sat): 11:00-19:00, grace 10min

### Punches (Karachi Time)
| Date | Day | In | Out | Method | Notes |
|------|-----|-----|-----|--------|-------|
| Mon | 1 | 10:05 | 19:15 | pin | Late 5min, OT 15min |
| Tue | 2 | 10:25 | 19:00 | pin | Late 15min |
| Wed | 3 | (no punch) | (no punch) | - | ABSENT |
| Thu | 4 | 09:55 | 18:50 | pin | On time, early out |
| Fri | 5 | OFF | OFF | - | Off day |
| Sat | 6 | 11:10 | 19:30 | pin | Late 10min, OT 30min |
| Sun | 0 | OFF | OFF | - | Off day |

### Expected Report (rpt_attendance)
| Work Date | Status | Check-in | Check-out | Late Min | OT Min | Hours |
|-----------|--------|----------|-----------|----------|--------|-------|
| Mon | present | 10:05 | 19:15 | 5 | 15 | 9.17 |
| Tue | present | 10:25 | 19:00 | 15 | 0 | 8.58 |
| Wed | absent | - | - | - | - | 0 |
| Thu | present | 09:55 | 18:50 | 0 | 0 | 8.92 |
| Fri | off | - | - | - | - | 0 |
| Sat | present | 11:10 | 19:30 | 10 | 30 | 8.33 |
| Sun | off | - | - | - | - | 0 |

### Summary (month)
- Days present: 3
- Days absent: 1
- Days leave: 0
- Times late: 3
- Late minutes total: 30
- Overtime minutes total: 45
