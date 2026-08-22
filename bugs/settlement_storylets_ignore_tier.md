---
kind: bug
title: "Settlement storylets ignore region tier — every biome-matched settlement encounter is eligible everywhere in that biome"
state: open
created: 2026-08-22
severity: medium
status: open — tier-1 settlement encounters appear in tier-2 and tier-3 settlements
touches:
  files:
    - lib/Encounter/BundleLoader.cs
    - lib/Orchestration/EncounterSelection.cs
    - text/encounter-tool/EncounterCli/BundleCommand.cs
  features: [encounters, settlements, tiers, bundle]
provenance:
  author: claude
  found_via: production play — "The Grain Cart" and "A Debt Owed" offered in a plains tier-2 settlement
---

# Settlement storylets are not tier-filtered

## What happens

A plains tier-2 settlement offers `The Grain Cart` and `A Debt Owed`, both of
which live in `text/encounters/plains/tier1/`. Confirmed: their bundled ids are
`plains/tier1/The Grain Cart` and `plains/tier1/A Debt Owed`.

This is not specific to those two. **Every** settlement-triggered encounter in the
production bundle except three is tier-agnostic, so any of them can be stocked at
any settlement of the right biome regardless of the region's tier.

## Why it happens

The tier filter exists and is applied, but the data it filters on is almost always
null.

`EncounterSelection.GetEligibleStorylets` (`EncounterSelection.cs:130-134`) reads
the region tier and passes it down:

```csharp
var tier = node.Region?.Tier;
var categoryPool = session.Bundle.GetByCategory($"settlements/{biome}");
var triggerPool  = session.Bundle.GetByTrigger("settlement", biome, tier);
```

`GetByTrigger` (`BundleLoader.cs:29-33`) treats a null tier on the encounter as a
wildcard:

```csharp
.Where(e => biome == null || e.Category.Split('/').Contains(biome))
.Where(e => tier == null || e.Tier == null || e.Tier == tier)
```

And `Encounter.Tier` is only ever populated from an explicit `[tier N]` header line
in the `.enc` file (`EncounterParser.cs:113`, carried through
`BundleCommand.cs:176`). The narrative bundler **does not infer tier from the
`{biome}/tier{n}` directory path**. Only four files in the whole corpus declare
`[tier N]`:

- `text/encounters/plains/tier1/Road Toll.enc`
- `text/encounters/plains/tier1/The Shady Trader.enc`
- `text/encounters/arcs/plains/metal_beast/The Injured Trader.enc`
- `text/encounters/arcs/plains/brides_cave/The Old Man's Story.enc`

So of the 20 settlement-triggered encounters in the production bundle, 17 have
`tier: null` and pass the filter unconditionally. `The Grain Cart` and `A Debt
Owed` are two of them; the directory says tier 1 and nothing reads it.

The same null-tier data also means the biome check is doing all the work — it
matches on the category path containing the biome segment, which is why these stay
inside plains but wander across tiers.

Note the combat bundle already solves this: `CombatBundle.cs:58-59` explicitly
infers tier from a `.../tierN/...` category. That inference was never added to the
narrative bundle path.

## Scope

All biomes, all settlement storylets. Road/pool encounters are **not** affected —
`EncounterSelection.cs:23-24` builds an explicit `{biome}/tier{n}` category string
and calls `GetByCategory`, so the directory is honoured there. The bug is confined
to the trigger-based lookup, which settlement stocking is the main consumer of.

The category-based half of the settlement pool (`settlements/{biome}`,
`EncounterSelection.cs:133`) has no tier in its path either, so it would need its
own answer if that directory is ever populated.

## Fix options

1. **Infer tier from the category path in the narrative bundler**, mirroring
   `CombatBundle.InferTier`. Cheapest, fixes every encounter at once, no content
   edits. Explicit `[tier N]` stays as an override.
2. **Filter on the category path in `GetByTrigger`** instead of the `Tier` field.
   Same effect without touching the bundle format, but leaves `Encounter.Tier`
   permanently near-useless.

**Design decision before either lands:** today a tier-1 encounter can appear at
tier 3. If tier becomes a hard equality filter, tier-1 content disappears from
tier-2/3 settlements entirely, and the tier-2/3 settlement pools are thin — plains
has no tier-2 or tier-3 settlement encounters at all in the current bundle, so a
strict filter would leave plains tier-2 settlements with **zero** storylets. A
"tier N or lower" rule, or a floor that keeps lower tiers eligible at reduced
weight, is probably what's wanted. Worth deciding before flipping the filter on.
