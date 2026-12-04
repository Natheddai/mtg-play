#!/usr/bin/env python3
"""docs lint for mtg-play (the same two checks the engine and compiler repos run).

1. CLAUDE.md (Start) carries no state: no version number and no commit hash, except on a line marked <!-- lint-ok -->.
2. Every line under CLAUDE.md's "## Hard rules" that starts with "- P" equals a "## " heading of docs/INVARIANTS.md
   exactly (and every "## P" heading there is listed).
Exit 0 when clean, 1 with one line per problem otherwise.
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
VERSION = re.compile(r"(?<![\w.])v?\d+\.\d+(?:\.\d+)?(?![\w.])")
HASH = re.compile(r"(?<![0-9a-zA-Z])(?=[0-9a-f]*\d)(?=[0-9a-f]*[a-f])[0-9a-f]{7,40}(?![0-9a-zA-Z])")


def main() -> int:
    problems = []
    start = (ROOT / "CLAUDE.md").read_text(encoding="utf-8").splitlines()
    for n, line in enumerate(start, 1):
        if "<!-- lint-ok -->" in line:
            continue
        for m in VERSION.finditer(line):
            problems.append(f"CLAUDE.md:{n}: version number '{m.group(0)}' (Start carries no state)")
        for m in HASH.finditer(line):
            problems.append(f"CLAUDE.md:{n}: commit hash '{m.group(0)}' (Start carries no state)")

    rules, in_rules = [], False
    for line in start:
        if line.startswith("## "):
            in_rules = line.strip() == "## Hard rules"
            continue
        if in_rules and line.startswith("- P"):
            rules.append(line[2:].rstrip())
    headings = [l[3:].rstrip() for l in (ROOT / "docs" / "INVARIANTS.md").read_text(encoding="utf-8").splitlines()
                if l.startswith("## ")]
    if not rules:
        problems.append("CLAUDE.md: no Hard-rules lines found")
    for r in rules:
        if r not in headings:
            problems.append(f"CLAUDE.md Hard rules: '{r}' is not a heading of docs/INVARIANTS.md")
    for h in headings:
        if h.startswith("P") and h not in rules:
            problems.append(f"docs/INVARIANTS.md: heading '{h}' is not listed in CLAUDE.md Hard rules")

    for p in problems:
        print(p)
    print(f"docs-lint: {len(rules)} hard rules, {len(problems)} problem(s)")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
