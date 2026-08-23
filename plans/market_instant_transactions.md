---
kind: plan
title: "Market — instant per-click transactions, safely"
state: active
created: 2026-08-22
updated: 2026-08-23
status: Phases 1 and 2 shipped 2026-08-23. Phase 3 (exactly-once version guard) not started and may not be needed; see its section.
touches:
  files:
    - server/GameServer/GameFunctions.cs
    - server/GameServer/GameStore.cs
    - server/GameServer/CosmosGameStore.cs
    - server/GameServer/GameResponse.cs
    - lib/Game/Market.cs
    - lib/Game/PlayerState.cs
    - ui/web/src/GameContext.tsx
    - ui/web/src/api/client.ts
    - ui/web/src/api/types.ts
    - ui/web/src/screens/Market.tsx
    - ui/cli/Program.cs
    - server/GameServer/GameLock.cs
    - tests/GameServer.Tests/
  features: [market, concurrency, ui, api]
---

# Market — Instant Per-Click Transactions

Undo the staged-basket market. Every buy and sell resolves the moment it is
clicked, against server truth, with no client-side rules engine and no window
in which two overlapping requests can lose an item or duplicate a purchase.

## Why the basket exists, and why it has to go

The first market shipped instant per-click and broke: items vanished, the UI
desynced when you clicked fast. The fix at the time was to cache the whole
transaction client-side and submit it as one `market_order`. That reduced the
number of concurrent writes from N to 1 per visit, which made the races *rare*.
It did not fix them, and it bought that rarity at a steep UX price.

### The two races (both still live)

1. **Unserialized read-modify-write on the server.** `RunGameAction` is
   `store.Load` -> mutate -> `store.Save` with nothing guarding the middle.
   `LocalFileStore` has no concurrency control at all, so two overlapping POSTs
   read the same snapshot and the second save clobbers the first. That is the
   lost item. `CosmosGameStore` does pass `IfMatchEtag`, but a 412 surfaces as
   an unhandled `CosmosException` -> 500, and both requests still read the same
   snapshot before either writes.
2. **The client merges whichever response arrives last.** `doAction`
   (`GameContext.tsx:183`) folds the result into state as
   `{...s.response, ...clearStale(result), ...stripNulls(result)}` with no
   request sequencing. Two in-flight actions returning out of order leave stale
   gold and pack on screen. That is the desync.

Neither is market-specific. `claim_haul`, `abandon_haul`, `equip`, `discard`
are already instant per-click and ride both races today. `GetMarket` is a GET
that *writes* (`EnsureSettlement` + `store.Save`, `GameFunctions.cs:1364`), so
it can clobber a concurrent action as well.

### What the basket costs now

- **The client re-implements engine rules and gets them wrong.** `projected`
  (`Market.tsx:110-170`) charges a pack slot for every buy, but `Market.Buy`
  auto-equips weapon and armor *past* a full pack (see the test
  `Buy_AtCombatTier_StillAutoEquipsPastAFullPack`). `canBuy` therefore refuses
  sales the server would happily make.
- **Sells are staged by `defId`, not by instance.** `Market.Sell` takes the
  first pack match and force-unequips it. Stage the spare hatchet, lose the
  equipped one. The sell column renders an "equipped" badge it structurally
  cannot honour.
- **Partial failure is unrecoverable.** `ApplyOrder` applies every sell, then
  buys until the first failure and silently drops all remaining buys
  (`buyFailed` break). The client clears the whole basket and shows a joined
  error string. Gold has moved, items are gone, the basket is lost, and nothing
  on screen says which lines landed.
- **Mixed modality.** Claim contract, abandon contract and restock-and-leave are
  instant; buys and sells are staged. Claiming a contract mid-basket mutates the
  pack underneath the projection.
- **Confirm calls `onBack()`** so you cannot transact and keep shopping, and
  Escape silently dumps the basket.
- **`sellPrices` only covers items in the pack when the screen opened**, so
  anything bought this visit cannot be resold without a refetch.

### On abuse

The basket is not protective. The server already re-validates every line
against gold, stock and pack capacity (`Market.Buy`, `Market.Sell`). The
duplication exploit is the read-modify-write race, not the API shape. Closing
race 1 removes the exploit; going instant adds no new surface.

## Shape

Three layers. Each is independently landable and independently valuable, and
they are ordered so that the safety work lands before the work that increases
write frequency.

- **Phase 1 — serialize writes.** Makes concurrent actions structurally safe.
  Pays off immediately for the actions that are *already* instant, with no API
  or UI change. Ship this even if the rest stalls.
- **Phase 2 — instant market API + UI.** Deletes the basket, the projection and
  `ApplyOrder`. This is the user-visible change.
- **Phase 3 — exactly-once guard.** Version-stamped requests, so a double-fired
  click, a network retry or a second tab is rejected rather than applied twice.
  Defence in depth on top of Phase 1.

If work stops after Phase 1, the game is strictly safer than today and nothing
regresses. If it stops after Phase 2, the market is instant and safe on a single
host; Phase 3 only adds hardening for scale-out and hostile clients.

## Phase 1 — Serialize writes (server only) — SHIPPED 2026-08-23

No API change, no UI change. Landed alone, as intended.

> **What shipped.** `GameLock` (`server/GameServer/GameLock.cs`), a per-game-id
> keyed semaphore registered as a singleton, wrapped around every load-mutate-save
> handler through a `Serialized(gameId, run)` helper on `GameFunctions`. Covers
> `GameAction`, `CombatBegin`, `CombatAction`, `DebugAddCondition`, and the two
> GETs that write: `GetGame` (consumes a queued encounter chain) and `GetMarket`
> (`EnsureSettlement` initialises stock). `NewGame` is left alone — a fresh id has
> nothing to contend with. Each wrapped handler was extracted to a `Run*` method,
> matching the existing `GameAction`/`RunGameAction` idiom.
>
> Cross-host conflicts are now typed: `CosmosGameStore.Save` translates a 412 into
> `ConcurrencyConflictException` (declared in `GameStore.cs`), so `GameFunctions`
> never has to know the store is Cosmos. `Serialized` re-runs the handler once
> against fresh state and then returns a 409 rather than a 500. `OutcomeOf` maps it
> to a `conflict` outcome and the rejection is counted as `concurrent_write`.
>
> 13 redundant `store.Save` calls removed — every one that set `response` and fell
> through to the single save at the end of `RunGameAction`. The saves that remain
> are the ones on paths that return early, so every request path now performs
> exactly one write. This is what makes the re-run safe: a retried action can't
> double-apply a half-persisted mutation.
>
> **Verified.** New `tests/GameServer.Tests` covers `GameLock` against a
> read-modify-write that forces the interleaving rather than racing for it (a
> scheduling gap between read and write): an unlocked control that loses
> updates every run (so the harness can't silently stop reproducing the bug),
> all-writes-land under the lock, no cross-game blocking, and lock release on a
> throwing body. Plus an end-to-end check against a local GameServer: 10 concurrent
> mutating POSTs for one game, all 10 persisted. Full suite green (533 tests).
>
> **Not verified:** the 412 retry path itself, which needs a real Cosmos instance
> to provoke. The translation and the retry are both straightforward, but they have
> never executed. Worth a manual check on the next Azure session.
>
> **Open question resolved:** semaphore eviction. `GameLock` reference-counts
> waiters under a small bookkeeping lock and removes the entry when the count hits
> zero, so a long-lived host doesn't accumulate one semaphore per game it has ever
> served. No cache framework, no TTL, ~15 lines.

1. **Per-game action lock.** A `ConcurrentDictionary<string, SemaphoreSlim>`
   keyed by game id, wrapping load -> mutate -> save in `RunGameAction`. Also
   wrap `GetMarket`'s `EnsureSettlement` + `Save`, and any other GET that
   writes (audit for `store.Save` outside `RunGameAction`). This fully covers a
   single host, which is every environment we currently run.
2. **Handle the Cosmos 412.** Catch `CosmosException` with
   `PreconditionFailed` in the action path, reload and re-run the action once,
   and on a second failure return a 409 with a stable reason code via `Reject`
   rather than a 500. This is what makes scale-out safe; the semaphore alone is
   per-instance.
3. **One write per action.** Several `case` arms call `store.Save(player)` and
   then fall through to the save at `GameFunctions.cs:1344`. Drop the redundant
   inner saves so there is exactly one write per action, which is also what
   makes the 412 retry reasonable to implement.

**Acceptance:** two concurrent `equip` + `discard` POSTs for the same game
never lose a mutation; a forced ETag mismatch returns 409, not 500;
`dotnet test Dreamlands.sln` is green.

**Follow-up landed:** Phase 2's `market_buy`/`market_sell` go through
`RunGameAction`, so they inherited `Serialized` for free, and they set `response`
and break rather than saving inline — the one-write-per-action property holds.

## Phase 2 — Instant market API and UI — SHIPPED 2026-08-23

Depended on Phase 1, which landed first.

> **What shipped.** `market_order` is gone, replaced by `market_buy {itemId}` and
> `market_sell {packIndex, itemId}`. `Market.ApplyOrder` and the `MarketOrder` /
> `BuyLine` / `SellLine` / `MarketOrderResult` / `MarketLineResult` records are
> deleted; the two actions are thin wrappers over the `Market.Buy` / `Market.Sell`
> primitives that already existed.
>
> `Market.Sell` now takes a pack index. The def id rides along as the row's identity
> and the sale is refused if the pack has shifted, so a stale index can't sell the
> wrong item — it just fails. Five new engine tests pin this, including the case that
> motivated the change: two copies of one item, one equipped, selling the spare.
>
> `BuildMarket` returns the whole shopfront and is shared by `GET /market`, both
> transactions, and `claim_haul`. The client therefore re-renders from truth after
> every click. This also fixed the stale-`sellPrices` bug for free: anything bought
> is immediately sellable, because the prices come back with the purchase.
>
> Client: `pendingBuys`, `pendingSells`, `projected`, Confirm and Cancel are gone
> (~120 lines, most of it duplicated engine rules). `GameContext.doAction` chains
> requests per game so rapid clicks queue instead of racing, and takes an optional
> `{ key }` so one control shows pending rather than the whole screen. The action
> body is now one shared `ActionBody` type instead of three copies. Errors are
> per-transaction rejections; success shows a confirmation line and the screen stays
> open. CLI `market-order` became `buy` / `sell`; both CLAUDE.md files updated.
>
> **Verified.** Full suite green (538 tests). Plus a live pass against a local server
> and the real UI: instant buy (gold and stock update, screen stays open), instant
> sell, out-of-stock refused with a reason, a stale index refused rather than
> mis-applied, and — the headline case — buying a second Hunting Knife while one was
> equipped, then selling the spare and watching the equipped one survive. Five
> concurrent buys of a single-stock item yielded exactly one purchase and one charge.
>
> **Deliberately not done:** optimistic local application. Not needed with the queue,
> and it would resurrect the client-side rules engine this phase deleted.

### 2a. Engine

- **`Market.Sell` takes a pack index, not a `defId`.** This is the fix for the
  wrong-item bug and it has to happen at the engine boundary. The UI already
  renders one row per instance, so it has the index to send.
- **Delete `ApplyOrder`, `MarketOrder`, `BuyLine`, `SellLine`,
  `MarketOrderResult`, `MarketLineResult`.** Nothing tests `ApplyOrder`; the
  `Buy`/`Sell`/`ClaimHaul` tests in `MarketTests.cs` are unaffected except for
  the `Sell` signature change.

### 2b. Server

- **New actions `market_buy {itemId}` and `market_sell {packIndex}`**, thin
  wrappers over the existing `Market.Buy` / `Market.Sell` primitives. Add both
  to `KnownActions`; drop `market_order`.
- **Return the fresh market view with every market action.** Factor
  `GetMarket`'s response builder (stock, hauls, sellPrices, rationCost) out of
  the anonymous object into a shared method, and add a `market` block to
  `GameResponse` populated by market actions only. This is what lets the client
  stop projecting: every click re-renders from truth.
- `claim_haul` and `abandon_haul` should return the same block, so the contract
  tab stops needing its own local `setHauls` bookkeeping.
- Failures return `Reject` with per-reason codes (`out_of_stock`,
  `not_enough_gold`, `pack_full`) so the UI can message the specific row.

### 2c. Client

- **Serialize actions in `GameContext`.** A per-`gameId` promise chain so rapid
  clicks enqueue instead of racing. This is what kills race 2 and it is the
  precondition for removing the basket without reintroducing the desync.
- **Replace the global `loading` boolean with a pending-key set** so only the
  clicked row disables rather than the whole screen. Note that the buy and sell
  buttons currently have *no* in-flight guard at all, which is exactly why fast
  clicking broke the first implementation.
- **Delete `pendingBuys`, `pendingSells`, `projected`, Confirm and Cancel** from
  `Market.tsx` (roughly 120 lines, most of it duplicated engine rules). Each
  button POSTs; the response replaces stock, prices, inventory and gold. The
  screen stays open after a transaction. Escape just leaves.
- Errors become per-row messages instead of a joined string. With nothing
  staged, partial application no longer exists as a concept.
- `Restock Food and Leave` loses its interaction with pending orders and becomes
  an ordinary button.

### 2d. CLI

`ui/cli/Program.cs:200` builds a `market_order` payload. Replace the
`market-order` command with `buy <itemId>` and `sell <packIndex>`, and update
the command list in `CLAUDE.md`.

**Acceptance:** buying with a full pack and an empty weapon slot succeeds (the
server rule, not the old client rule); selling the spare of a duplicated item
never unequips the worn one; clicking buy ten times as fast as possible yields
exactly ten purchases or a clean out-of-stock refusal, with gold and stock
correct at the end; the screen stays open throughout.

**Deliberately not doing:** optimistic local application of buys and sells. With
the action queue in place there is no correctness need for it, and it would
resurrect the client-side rules engine this phase exists to delete. If the round
trip measures badly in play, revisit with a narrow optimistic nudge for gold and
stock quantity only, reconciled by the response.

## Phase 3 — Exactly-once guard — NOT STARTED

Depends on Phase 2 only in that it is pointless before write frequency goes up.

> **Reassess before building this.** Phases 1 and 2 together already cover the cases
> that motivated it: the lock serializes same-host writes, the client queue stops a
> double-click from producing two in-flight requests, and `market_sell`'s def-id
> confirmation refuses a stale index rather than applying it. What remains uncovered
> is narrow — a network-level retry, or a second tab acting on a stale view — and a
> buy from a stale view now fails on its own merits (out of stock, not enough gold)
> rather than duplicating. Worth doing if real play shows double-applies; not worth
> pre-emptively adding a version column and a 409 path to every action if it doesn't.

- **`PlayerState.Version`**, an int bumped on every successful mutation and
  echoed in `status`.
- The client sends the version it rendered from; a mismatch returns 409
  `stale_state` with fresh state attached, and the client re-renders.
- Effect: a double-fired click, a network-level retry, or a second tab becomes a
  rejected call rather than a duplicate purchase. With Phase 2c's queue, a
  legitimately queued click always carries a fresh version, so this rejects only
  the pathological cases.

Chosen over storing idempotency keys per request: no response history to
persist, no TTL to manage, and it composes with the Phase 1 lock rather than
duplicating it.

**Open question:** `GetMarket` writes (`EnsureSettlement`) and so would bump the
version, meaning an innocent market fetch could invalidate an in-flight action's
version. Either make settlement initialisation not bump the version, or move it
out of the GET entirely. Settle this before implementing Phase 3.

## Known gap: equip, unequip and discard still use def ids

`market_sell` names a pack index, but `equip` and `discard` still take a def id and
act on the first match, which is the same ambiguity this plan removed from selling.
It bites less there (equipping either copy of an identical item is usually the same
outcome) but it is the same latent bug. The real fix is a stable instance id on
`ItemInstance`, which needs a backfill for existing saves — out of scope here,
worth its own plan.

## Notes for whoever picks this up cold

- The single most important change in the whole plan is the Phase 1 lock. The
  basket is a workaround for its absence; everything else is cleanup.
- Do not reintroduce a client-side projection of engine rules under any
  justification. Every divergence bug listed above traces to that one decision.
- `Market.Buy`'s auto-equip-past-a-full-pack behaviour is intentional and
  tested. Any client that models pack capacity will get it wrong; only the
  server should decide whether a purchase fits. The client now gates buys on gold
  and stock only, and lets the server refuse anything else with a reason.
