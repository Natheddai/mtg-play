# bot-hard (the page's "Hard")

Ruling: `mtg-reviewer` `rulings/play/PLAY-2027-01-01-hard-bot.md` and `PLAY-2027-01-01-hard-bot-round-2.md`. bot-v1 ("Normal") is frozen; bot-hard is bot-v1 plus looking ahead.

## How it picks
1. bot-v1 decides first. Priority actions, declare attackers and declare blockers are then searched; everything else is bot-v1's answer. A land drop and a started payment plan are never searched.
2. Candidates (at most 12; 5 past 30 permanents, 3 past 45; nothing is searched past 75): bot-v1's choice first; for priority, pass and each other affordable action; for attacks, none, all at each opponent, one attacker fewer or more; for blocks, none, one block fewer, one blocker moved.
3. Each candidate is played on an imagined copy of the game (engine `Imagine`) until bot-hard's next turn, with bot-v1 answering for every seat. Each is tried on 3 imagined worlds (1 past 30 permanents); the best 3 (bot-v1's among them) on more, at most 10 (4 past 30, 3 past 45, 2 past 60). Up to 30 permanents 60 lines are played; past that `tries`, 24, times 30 over the number of permanents. A count, never a clock.
4. The position is scored in whole numbers (life, lands, creatures, other permanents, cards, commander damage): three times its own, less every opponent's and three times more the strongest's. bot-v1's choice stays unless another is 40 better on average. An attack that gains nothing is not made. Ties draw from the seat's random stream.

## What it may know (P2)
Its own deck list (never the order), and what its seat sees. An opponent's unseen cards are basic lands of their commander's colours at 37 in 100; the rest are blank. It never guesses an opponent's spell, so it does not see tricks or removal coming.
