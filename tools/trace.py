#!/usr/bin/env python3
"""
trace.py - Requirement traceability checker
Fails if any REQ ID in REQUIREMENTS.md lacks a test whose name/tag contains the ID
or a manual test step reference in MANUAL_TESTS.md
"""
import re
import sys
from pathlib import Path

REQ_FILE = Path("docs/REQUIREMENTS.md")
TEST_DIRS = [
    Path("desktop/Salon.Tests"),
    Path("mobile/test"),
    Path("admin/src"),
    Path("supabase/functions"),
]
MANUAL_FILE = Path("docs/MANUAL_TESTS.md")

def parse_requirements():
    """Parse REQUIREMENTS.md for REQ IDs (e.g., BIL-01, FIN-02, etc.)"""
    if not REQ_FILE.exists():
        print(f"ERROR: {REQ_FILE} not found")
        return []
    
    content = REQ_FILE.read_text(encoding="utf-8")
    # Match patterns like BIL-01, FIN-02, STF-03, etc.
    req_ids = re.findall(r'\b([A-Z]{3}-\d{2})\b', content)
    return sorted(set(req_ids))

def find_tests_for_req(req_id):
    """Search test files for req_id in test names or tags"""
    pattern = re.compile(rf'\b{re.escape(req_id)}\b', re.IGNORECASE)
    for test_dir in TEST_DIRS:
        if not test_dir.exists():
            continue
        for file in test_dir.rglob("*"):
            if file.is_file() and file.suffix in [".cs", ".dart", ".ts", ".tsx", ".py"]:
                try:
                    content = file.read_text(encoding="utf-8", errors="ignore")
                    if pattern.search(content):
                        return True, str(file)
                except:
                    pass
    return False, None

def find_manual_for_req(req_id):
    """Check MANUAL_TESTS.md for req_id reference"""
    if not MANUAL_FILE.exists():
        return False, None
    content = MANUAL_FILE.read_text(encoding="utf-8")
    pattern = re.compile(rf'\b{re.escape(req_id)}\b', re.IGNORECASE)
    if pattern.search(content):
        return True, str(MANUAL_FILE)
    return False, None

def main():
    req_ids = parse_requirements()
    if not req_ids:
        print("No REQ IDs found in REQUIREMENTS.md")
        return 0
    
    print(f"Found {len(req_ids)} requirement IDs")
    uncovered = []
    
    for req_id in req_ids:
        found_auto, auto_file = find_tests_for_req(req_id)
        found_manual, manual_file = find_manual_for_req(req_id)
        
        if found_auto:
            print(f"  {req_id}: AUTO test in {auto_file}")
        elif found_manual:
            print(f"  {req_id}: MANUAL test in {manual_file}")
        else:
            print(f"  {req_id}: UNCOVERED")
            uncovered.append(req_id)
    
    if uncovered:
        print(f"\nFAIL: {len(uncovered)} requirement(s) not covered by any test:")
        for r in uncovered:
            print(f"  {r}")
        return 1
    
    print(f"\nOK: All {len(req_ids)} requirements covered")
    return 0

if __name__ == "__main__":
    sys.exit(main())
