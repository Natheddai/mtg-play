# The game screen (design)

The user's spec of 2026-12-31. Read it before any UI work. Pictures: [the game screen](design/1-game-screen.png) and
[the "Resolve all" pop-up](design/2-resolve-all.png). **Where a picture and these words differ, the words win.** The
order of the work is in `mtg-reviewer` `ROADMAP.md`, "New game screen".

## Goal
A game screen the user and their friends can read at a glance and use without the rules getting in the way.

## Design principles (all UI work)
- Function first: groupings and colour must tell the player something.
- Quick to scan and understand.
- Symbols or icons where they make things easier to recognise. Never rely on colour alone.
- Text large and dark enough to read.

## Layout
- Opponents across the top, the player across the bottom, the hand below. Stack, effects in play, log and the card
  pointed at down the right.
- Each player has their own spots for creatures, artifacts, enchantments, mana rocks and lands. Mana rocks and
  Treasures sit next to lands.
- Whole cards, one size on the battlefield. Equipment and auras tuck behind what they're on, names showing.
- Lands: diagonal piles with every name showing, grouped by the mana they make, up to four per pile. Lands that make
  several colours share a pile.
- Tapped cards turn sideways. Tapped lands get their own sideways pile beside the untapped ones, names level.
- Identical tokens stack into one pile with a count; ones that differ (tapped, counters, equipment, just arrived) stack
  apart. A huge pile must stand out, as in picture 2.
- Mana: each player's floating mana by colour, opponents' ready mana count, and what the player can still tap for.

## Look
- Cards without art: the whole card in its colour (two colours blend, three or more gold, artifacts grey), with the type
  where the art would be. A card or token with colours and no mana cost says them in words there; only a cost goes in the
  cost corner.
- A land is coloured by the mana it makes, not its own colour: one colour, a blend of two, gold for three or more; only a
  land that makes colourless or no mana stays tan. Its mana symbols sit large and square where the art would be, never in
  the cost corner. The same on the battlefield, in hand and in any picker.
- Colour symbols like Magic's mana symbols. Card type symbols in Magic's style, plus a simple sword for equipment.
- A plain sans-serif font. Long names end in "…" instead of shrinking; pointing shows the full card.
- A "Large text" setting.

## Controls
- Sort the hand by **Type** (cheapest first within each), **Cost** (lands first) or **Custom** (drag; new cards go
  right). Starts on Type and remembers the choice.
- **Skip until my turn**, cancellable. It still stops for blocks, discards, choices, being targeted, and anything that
  would hit all the player's creatures or permanents.
- Attacking with many identical creatures: type a number per opponent, or "All".
- **"Resolve all"** pop-up for identical triggers: shows the count and end result; Resolve all, One at a time, or a
  number; an "always for this card this game" tick box. It stops if someone responds or a choice comes up.

## Card art (optional download)
- A button, then a confirmation naming the source (Scryfall), number of files and rough size. Nothing downloads until
  confirmed.
- Only cards and tokens in the decks. Art replaces the plain cards; the name strip stays.

## Targets
- A four-player turn-40 board fits 1920x1080 with no unintended overlap, and the player's cards are never pushed off
  screen. An oversized opponent area scrolls by itself.
- Card names at least 12px, 16px or more with Large text; all text at least 4.5:1 contrast.
- 1,000 identical tokens show as one pile and can be sent to attack in a few clicks.
- The user gets a Windows build to try.

## Limits
- One network exception to P7 is approved: the art download, only after the player confirms. The game still works fully
  offline without it. P7's text and tests change in the slice that builds the download, not before.
- Follow Scryfall's image rules (free, unaltered, artist and copyright visible on the full card). No card images in the
  repos or builds.
- The Frontend Design skill may be used for this work (an exception to the skills line in `CLAUDE.md`).
