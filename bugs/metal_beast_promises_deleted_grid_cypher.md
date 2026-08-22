---
kind: bug
title: "Metal Beast's ending narrates handing over a grid cypher, an item deleted with the token system"
state: fixed
created: 2026-08-22
fixed: 2026-08-22
severity: medium
status: fixed — cypher cut from the fiction on both sides, replaced by a level. See "Resolution".
touches:
  files:
    - text/encounters/arcs/plains/metal_beast/Belly of the Beast.enc
    - text/encounters/arcs/plains/the_city/context.md
    - imp/reference/arc_keys_and_rewards.md
  features: [arcs, items, metal_beast, the_city, tokens]
provenance:
  author: claude
  found_via: production play — completed metal_beast, Sev "gave" a grid cypher, nothing appeared in the pack
---

# Sev hands over an item that does not exist

## What happens

Both endings of `Belly of the Beast` narrate Sev producing "a polished oak box"
containing a grid cypher and pressing it into the player's hands
(`Belly of the Beast.enc:38` on the sabotage path, `:61` on the refusal path). The
mechanics on those outcomes are `+give_gold 120`, `+discard control_shaft`,
`+finish_dungeon`. **No item is ever granted.** Confirmed against a real save that
finished the arc: pack holds no cypher.

## Why it happens

`grid_cipher` was an `ItemType.Token`, and the whole token system was deliberately
deleted by `plans/inventory_consolidation.md` §3 (state: shipped, 2026-05-17),
which names it explicitly in the list of eight token defs to remove. `ItemType.Token`
is gone from `lib/Rules/ItemDef.cs` and there is no `grid_cipher` def. So the item
is *correctly* absent — the bug is that the prose promising it was never updated.

That plan's §3 did include a content audit: "grep for any `+item ivory_comb`,
`+item lucky_buckle`, etc. encounter rewards … replace with something else". The
audit was mechanics-shaped, and metal_beast had **no mechanic line to grep for** —
the cypher only ever existed in prose. So the audit passed over it and the
narrative promise survived the system that backed it.

## Scope — this is not one dangling line

Of the 11 arc key/reward items listed in `imp/reference/arc_keys_and_rewards.md`
and `plans/inventory_consolidation.md:125`, only two exist and are actually awarded:

| item | ItemDef | awarded by any .enc |
|---|---|---|
| `mountain_regiment_armor` | yes | yes |
| `golem_armor` | yes | yes |
| `grid_cipher` | no | no |
| `ivory_comb` | no | no |
| `lucky_buckle` | no | no |
| `tarnished_key` | no | no |
| `hunters_journal` | no | no |
| `sakharov_mask` | no | no |
| `magisterial_robe` | no | no |
| `color_lens` | no | no |
| `revathi_tile` | no | no |

`imp/reference/arc_keys_and_rewards.md` still documents the full token-era
key/reward scheme as current. It is stale relative to a shipped plan and is the
kind of residue that will keep re-asserting the deleted design to anyone (or any
model) reading the corpus.

## Knock-on: the_city has no working entry gate

`the_city` is designed to be gated on the cypher —
`text/encounters/arcs/plains/the_city/context.md:22` ("Entry requires
`grid_cipher`") and `scenes.md:14` ("The dome door requires `grid_cipher` (from
metal_beast arc)"). `Start.enc:28` narrates holding the cipher out and the door
opening.

But `the_city/Start.enc` carries **no `requires` clause at all**, so the gate is
not implemented either. The arc's designed dependency on metal_beast currently
exists only in prose on both ends: metal_beast pretends to give the key, the_city
pretends to demand it, and no state passes between them.

## Fix options

1. **Tag instead of item.** `+add_tag metal_beast.grid_cipher` on both metal_beast
   endings, and `[requires tag metal_beast.grid_cipher]` on the_city's entry.
   Keeps the fiction, keeps the cross-arc dependency, costs no pack slot, and does
   not resurrect the token system. Both prose passages stand as written — the
   player is told they pocketed a small box, and the box is not a pack item.
2. **Cut the cypher from the prose** and give the_city a different key. Honest to
   the shipped inventory design, but throws away a deliberate cross-arc link and
   requires rewriting both metal_beast endings plus the_city's premise.
3. **Reintroduce `grid_cipher` as a real `ItemType.Tool`.** Most faithful to the
   original design and the only option where the player can see the thing in their
   pack — but it burns one of 8 slots on a key that matters in exactly one arc,
   which is close to why tokens were removed.

Option 1 was the recommendation. **Option 2 was chosen** (2026-08-22) — see below.

## Related

Whatever is chosen, `imp/reference/arc_keys_and_rewards.md` needs updating so it
stops describing the token scheme as live, and the other nine missing key/reward
items need the same triage.

## Resolution (2026-08-22)

Option 2, with the reward replaced rather than removed. The right fix would have
been a journal screen that reports what you have done and learned and doubles as a
tag inventory, giving knowledge-shaped rewards somewhere to live. That is not being
built, so the cypher leaves the fiction entirely.

**metal_beast** (`Belly of the Beast.enc`) — both endings. The oak box is gone;
Sev now gives directions to the city instead of an object, which keeps the
cross-arc breadcrumb and his "I'll expect a fine story" beat intact. The two
passages that had the player slipping the box into a *haversack* are rewritten too
(the haversack was removed by the same inventory plan). Each ending gains
`+add_level` before `+finish_dungeon` as the replacement reward.

**the_city** — all four cypher references scrubbed. `Start.enc:28` now has the
player working the sequence the imperial engineers described rather than holding
out an item (and fixes the `one by one bolt snap open` typo in that line).
`context.md:22` and `scenes.md:14,18` reframe entry as a signal the player must
already know, and `context.md` states plainly that no mechanical gate is wired.

Bundle rebuilt and the GameServer reloaded; verified in `encounters.bundle.json`
that both endings carry `add_level` ahead of `finish_dungeon`. Note that
combination is only safe because `bugs/tableau_swallows_dungeon_finish.md` was
fixed — before that, granting a level in the same outcome that finishes a dungeon
stranded the player.

## Still open

The arc has 12 `+finish_dungeon` outcomes and only these two grant a level. The
`About Pyke` endings and all six `Confrontation` endings complete the arc with no
level at all. Some of those are failure states where that is arguably right, but it
has not been triaged. Separately, the other nine phantom key/reward items are
untouched — see the `TODO.md` entry.
