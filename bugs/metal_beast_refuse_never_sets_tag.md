---
kind: bug
title: "Refusing Pyke never sets metal_beast.refused_sabotage, soft-locking the arc inside the dungeon"
state: fixed
created: 2026-08-22
fixed: 2026-08-22
severity: critical
status: fixed — both branches of the Refuse choice now set the tag; bundle rebuilt and
  GameServer reloaded. Saves already stuck need manual recovery, see "Affected saves".
touches:
  files:
    - text/encounters/arcs/plains/metal_beast/A Mysterious Stranger.enc
    - text/encounters/arcs/plains/metal_beast/Belly of the Beast.enc
    - text/encounters/arcs/plains/metal_beast/About Pyke.enc
  features: [arcs, encounters, tags, metal_beast]
provenance:
  author: claude
  found_via: production play — refused Pyke, lost the fight, stranded at Sev
---

# Refusing Pyke strands the player at Sev with no way to finish

## What happens

Refuse Pyke's sabotage request and the arc proceeds normally to `The Foot`, then
`Belly of the Beast`. There, every choice that could end the arc is gated behind a
tag the player does not have, so the arc cannot be completed. Since the player is
inside a dungeon, travel is also rejected — the run is stuck.

## Why it happens

`metal_beast.refused_sabotage` was **never set anywhere in the arc**. It is
declared in `text/encounters/known_ids.txt:15` and read in four places, but no
`.enc` file ever wrote it.

The Refuse choice in `A Mysterious Stranger.enc` resolves a combat picker and both
branches fall straight through to `+open "The Foot"`:

- win branch (`correct:rush`) — `+open "The Foot"`, no tag
- lose branch — `+add_condition injured`, `+open "The Foot"`, no tag

The Agree choice, by contrast, does set its counterpart
(`+add_tag metal_beast.accepted_sabotage`), which is why only the refusal path
breaks.

**This was not caused by losing the fight.** Both outcomes of the picker were
missing the tag, so *any* refusal soft-locks. Winning the fight looks like it
worked and fails identically two scenes later.

The arc's own design doc already specified the tag —
`TheMetalBeast.md:37`, "refuse = combat + The Antechamber +
metal_beast.refused_sabotage". It simply never made it into the `.enc`.

## Where it dead-ends

At `Belly of the Beast` with neither tag set, the reachable choices are:

- `Ask about his plans` — reopens `Belly of the Beast`
- `Ask about Pyke` — opens `About Pyke`
- `Hand the part over` ×2 — **both gated**, one on `accepted_sabotage`
  (`Belly of the Beast.enc:31`), one on `refused_sabotage` (`:56`)

and inside `About Pyke`:

- `Sell out Pyke` — gated on `accepted_sabotage` (`About Pyke.enc:13`)
- `Tell him about Pyke` — gated on `refused_sabotage` (`:28`)
- `Return to other matters` — back to `Belly of the Beast`

Every `+finish_dungeon` in the arc sits behind one of those four gates. With no tag
the player can only cycle between the two hubs forever.

## Why check didn't catch it

`check` validates tag *spelling* against `known_ids.txt`, and
`metal_beast.refused_sabotage` is in that file — it is read, just never written. So
the arc passes clean. There is no lint for "a tag that gates a choice but is never
set by any `+add_tag` in the arc", which is exactly the shape of this defect and
the shape most likely to strand a player.

## Resolution (2026-08-22)

`+add_tag metal_beast.refused_sabotage` added to **both** branches of the Refuse
choice in `A Mysterious Stranger.enc` (after `+add_condition injured` in the lose
branch, before `+open "The Foot"` in each). `check` passes on all 7 arc files, the
production bundle was rebuilt via `worlds/production/update-encounters.sh`, and the
GameServer reloaded it. Verified in `encounters.bundle.json`: the Refuse choice now
carries the `add_tag` in both conditional branches.

## Affected saves

A save already past the refusal is still stuck — rebuilding the bundle does not
retroactively grant the tag, and there is no path back through
`A Mysterious Stranger` from either hub. There is no debug add-tag endpoint (the
only debug affordance is `game/{id}/debug/add-condition`).

Likely recovery, **not yet executed against a real stuck save**: POST the
`end_dungeon` action to leave the dungeon (it is in the allowed-action list,
`GameFunctions.cs:217`, and clears the run via `EncounterRunner.EndEncounter`),
then re-enter and replay the arc against the fixed content. The dungeon is not in
`CompletedDungeons`, so `enter_dungeon` should accept it. The cost is replaying the
arc from the start.

## Follow-up

An arc-scoped reachability lint would have caught this at author time — see the
`TODO.md` entry for it.
