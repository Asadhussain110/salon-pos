# ADR-015 â€¢ Customer identity and saved receipts

Accepted for desktop checkout on 2026-12-17 under the owner's 6.9 instructions.

A normalized phone belongs to one customer, even when inactive. Refuse the match with a fixed message and leave the row unchanged. Reactivation needs a separate owner action. Resolve the current PC and working actor before lookup or creation, even when no device ID was supplied.

Active and due-soon licences allow checkout subject to the normal gates. Grace and read-only allow viewing recent bills, printing and sharing existing sales. They block new bills, customer creation, manual drawer opening and voids. The desktop applies this stricter grace rule even if the token still permits writes. An existing open cart retains LIC-05 deferral. A computed lock, clock rollback or unavailable licence disables saved actions. Each permitted print or share records its audit and pending insert together. Sync pauses in grace and read-only and resumes after renewal. Hardware flags and configuration still apply.

A void cannot be shared. All reprints use the same VOID line with the Karachi void date, without the reason. A missing date is explicitly marked unavailable. â€œCredit on this billâ€ is the credit portion of the sale at issue time. It excludes previous dues and subsequent repayments, which avoids changing a reprint when the account balance changes.

Refuse ambiguous pending insert parents before committing dependent actions. A repeated setup must match the registered branch, name and main till choice and cannot conflict with a different active main till. One name exception preserves ADR-012 crash recovery. If the original device insert is still pending and this PC has no local identity, resume with the already queued name. A retry cannot rename that device or change its branch or till status. No server schema changes.
