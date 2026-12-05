#!/usr/bin/env python3
"""Win rate per agent over one or more records.jsonl files (play-record/2).

A game counts once per seat. A seat wins when the record's `winner` is that seat; a game with no winner (capped) is a
draw counted in no seat's wins. Prints, per agent: seats played, wins, win rate per seat played, and the share of all
games it won. Usage: winrates.py records1.jsonl [records2.jsonl ...]
"""
import json
import sys
from collections import Counter


def main(paths):
    games = 0
    seats, wins = Counter(), Counter()
    ended = Counter()
    for path in paths:
        with open(path, encoding="utf-8") as f:
            for line in f:
                if not line.strip():
                    continue
                r = json.loads(line)
                games += 1
                ended[r["endedBy"]] += 1
                for s in r["seats"]:
                    seats[s["agent"]] += 1
                    if r["winner"] == s["seat"]:
                        wins[s["agent"]] += 1
    print(f"games {games}  endedBy " + " ".join(f"{k}={v}" for k, v in sorted(ended.items())))
    for agent in sorted(seats):
        per_seat = 100.0 * wins[agent] / seats[agent]
        share = 100.0 * wins[agent] / games if games else 0.0
        print(f"{agent}: seats {seats[agent]}  wins {wins[agent]}  win rate per seat {per_seat:.1f}%  share of games {share:.1f}%")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
