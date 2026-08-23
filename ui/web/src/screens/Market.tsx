import { useState, useEffect, useMemo } from "react";
import { useGame } from "../GameContext";
import type { GameResponse, MarketItem, MarketStockResponse, HaulOffer, ItemInfo } from "../api/types";
import * as api from "../api/client";
import MaskedIcon, { itemTypeIcon, TabButton } from "../components/MaskedIcon";
import HaulItem from "../components/HaulItem";
import WaxSeal from "../components/WaxSeal";
import TopBar from "../components/TopBar";
import { Button } from "@/components/ui/button";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from "@/components/ui/alert-dialog";
import { getMarketName, getProprietorName, getSealVariant, getSealSymbolIndex } from "../marketNaming";
import { getMarketDayNote } from "../calendar";

const GEAR_TYPES = new Set(["weapon", "armor"]);
const SUPPLY_DEFS = new Set(["food_ration", "medical_kit"]);

type SellGroup = "equipped_gear" | "unequipped_gear" | "supplies" | "tools" | "hauls";

function classifySellItem(item: ItemInfo): SellGroup {
  if (item.type === "haul") return "hauls";
  if (GEAR_TYPES.has(item.type)) return item.isEquipped ? "equipped_gear" : "unequipped_gear";
  if (item.type === "tool") return SUPPLY_DEFS.has(item.defId) ? "supplies" : "tools";
  return "supplies";
}

const SELL_GROUP_LABELS: Record<SellGroup, string> = {
  equipped_gear: "Equipped Gear",
  unequipped_gear: "Unequipped Gear",
  supplies: "Supplies",
  tools: "Tools",
  hauls: "Contracts",
};
const SELL_GROUP_ORDER: SellGroup[] = ["equipped_gear", "unequipped_gear", "supplies", "tools", "hauls"];

type BuyTab = "hauls" | "gear";

function matchesBuyTab(_item: MarketItem, tab: BuyTab): boolean {
  switch (tab) {
    case "hauls": return false; // hauls are not MarketItems
    case "gear": return true; // everything non-haul in stock is gear
  }
}

export default function MarketScreen({
  state,
  onBack,
}: {
  state: GameResponse;
  onBack: () => void;
}) {
  const { gameId, doAction, loading, pending } = useGame();
  const [stock, setStock] = useState<MarketItem[]>([]);
  const [hauls, setHauls] = useState<HaulOffer[]>([]);
  const [sellPrices, setSellPrices] = useState<Record<string, number>>({});
  const [rationCost, setRationCost] = useState(0);
  const [loadingStock, setLoadingStock] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  // Tab state
  const [buyTab, setBuyTab] = useState<BuyTab>("hauls");

  function switchBuyTab(tab: BuyTab) { setBuyTab(tab); }

  useEffect(() => {
    function onKeyDown(e: KeyboardEvent) {
      if (e.key === "Escape") onBack();
    }
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [onBack]);

  /** Every transaction returns the whole shopfront as it now stands, so the screen
   *  re-renders from server truth instead of predicting what the click did. */
  function applyMarket(res: MarketStockResponse | undefined) {
    if (!res) return;
    setStock(res.stock);
    setHauls(res.hauls ?? []);
    setSellPrices(res.sellPrices ?? {});
    setRationCost(res.rationCost ?? 0);
  }

  useEffect(() => {
    if (!gameId) return;
    setLoadingStock(true);
    api
      .getMarketStock(gameId)
      .then(applyMarket)
      .catch((e) => setError(e.message))
      .finally(() => setLoadingStock(false));
    // applyMarket only touches setState, which is stable across renders
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [gameId]);

  const inventory = state.inventory;

  const gold = state.status.gold;
  const packCount = inventory?.pack.length ?? 0;
  const packCapacity = inventory?.packCapacity ?? 0;

  async function transact(body: Parameters<typeof doAction>[0], key: string) {
    setError(null);
    setNotice(null);
    const result = await doAction(body, { key });
    if (!result) return; // rejected; the context surfaces the reason
    applyMarket(result.market);
    if (result.marketResult) setNotice(result.marketResult.message);
  }

  function buy(item: MarketItem) {
    return transact({ action: "market_buy", itemId: item.id }, `buy:${item.id}`);
  }

  /** Pack position identifies the row the player clicked; defId rides along so the
   *  server refuses rather than selling a different item if the pack has shifted. */
  function sell(packIndex: number, defId: string) {
    return transact(
      { action: "market_sell", itemId: defId, packIndex },
      `sell:${packIndex}`,
    );
  }

  function isPending(key: string) { return pending.includes(key); }

  /** Only the refusals the player can see the reason for. Pack capacity is the
   *  server's call — it auto-equips weapons and armor past a full pack, and a
   *  client that models that rule gets it wrong. */
  function canBuy(item: MarketItem): boolean {
    if (item.quantity <= 0) return false;
    if (gold < item.buyPrice) return false;
    return true;
  }

  function canSell(item: ItemInfo): boolean {
    if (item.type === "haul") return false;
    if (!(item.defId in sellPrices)) return false;
    return true;
  }

  const packFull = packCount >= packCapacity;

  // Restock: fill empty pack slots with rations, capped by gold. Read off the real
  // pack, since transactions now land before this renders.
  const rationCount = (inventory?.pack ?? []).filter(i => i.defId === "food_ration").length;
  const freePackSlots = Math.max(0, packCapacity - packCount);
  const restockAffordable = rationCost > 0 ? Math.floor(gold / rationCost) : freePackSlots;
  const restockCount = Math.min(freePackSlots, restockAffordable);
  const restockCost = restockCount * rationCost;
  // Suppress restock if we already have plenty
  const shouldRestock = restockCount > 0 && rationCount < 4;

  async function restockAndLeave() {
    await doAction({ action: "restock_rations" });
    onBack();
  }

  async function claimHaul(offerId: string) {
    await transact({ action: "claim_haul", offerId }, `haul:${offerId}`);
  }

  const filteredStock = stock.filter((item) => matchesBuyTab(item, buyTab));

  // Sell rows carry their pack position: several copies of one item can sit in the
  // pack in different states, and the sale has to name the row that was clicked.
  const sellGroups = useMemo((): { group: SellGroup; label: string; items: { item: ItemInfo; index: number }[] }[] => {
    if (!inventory) return [];

    const grouped = new Map<SellGroup, { item: ItemInfo; index: number }[]>();
    for (const g of SELL_GROUP_ORDER) grouped.set(g, []);

    inventory.pack.forEach((item, index) => {
      grouped.get(classifySellItem(item))!.push({ item, index });
    });

    return SELL_GROUP_ORDER
      .map(g => ({ group: g, label: SELL_GROUP_LABELS[g], items: grouped.get(g)! }))
      .filter(g => g.items.length > 0);
  }, [inventory]);

  const playerCombatLevel = state.status.skills.find(s => s.id === "combat")?.level ?? 0;

  const settlementName = state.node?.poi?.name ?? "Market";
  const terrain = state.node?.terrain ?? null;
  const marketName = getMarketName(settlementName, terrain);
  const proprietorName = getProprietorName(settlementName, terrain);
  const dayNote = getMarketDayNote(state.status.day, state.status.time);

  const banner = error
    ? { text: error, tone: "text-negative" }
    : notice
      ? { text: notice, tone: "text-positive" }
      : null;

  return (
    <div className="relative h-full flex flex-col bg-page text-primary">

      <TopBar
        status={state.status}
        gold={gold}
        onBack={onBack}
      >
        <div className="flex gap-2">
          <Button variant="secondary" size="sm" onClick={restockAndLeave} disabled={loading || !shouldRestock}>
            <MaskedIcon icon="knapsack.svg" className="w-4 h-4" color="currentColor" />
            {shouldRestock
              ? `Restock Food and Leave (${restockCost}g)`
              : "Restock Food and Leave"}
          </Button>
          <Button variant="secondary" size="sm" onClick={onBack}>
            <MaskedIcon icon="cancel.svg" className="w-4 h-4" color="currentColor" />
            Return to Map
          </Button>
        </div>
      </TopBar>

      <div className="flex-1 flex overflow-hidden">
        {/* BUY column */}
        <div className="flex-1 flex flex-col border-r border-edge min-w-0">
          <div className="p-3 pt-5">
            {/* Market sign */}
            <div
              className="flex items-center gap-3"
              style={{ borderBottom: "1px dashed rgba(208,189,98,.35)", paddingBottom: "0.5rem" }}
            >
              <MaskedIcon icon="two-coins.svg" className="w-6 h-6 flex-shrink-0" color="#D0BD62" />
              <h2
                className="font-header text-accent flex-shrink-0"
                style={{ fontSize: 32, letterSpacing: ".01em", lineHeight: 1, margin: 0 }}
              >
                {marketName}
              </h2>
              <div style={{ flex: 1, height: 1, background: "linear-gradient(to right, rgba(208,189,98,.4), transparent)" }} />
              <div
                style={{
                  position: "relative",
                  width: 18,
                  height: 18,
                  borderRadius: "50%",
                  border: "1px solid rgba(208,189,98,.55)",
                  flexShrink: 0,
                }}
              >
                <div style={{ position: "absolute", top: "100%", left: "50%", transform: "translateX(-50%)", width: 1, height: 12, backgroundColor: "rgba(208,189,98,.55)" }} />
              </div>
            </div>
            {/* Byline */}
            <div className="flex items-center mt-2 mb-2" style={{ gap: "0.9rem" }}>
              <span className="text-muted">Proprietor: <span className="text-accent">{proprietorName}</span></span>
              <div style={{ width: 3, height: 3, borderRadius: "50%", backgroundColor: "rgba(139,139,139,.5)", flexShrink: 0 }} />
              <span className="text-muted">{dayNote}</span>
            </div>
            <div className="flex gap-1">
              <TabButton id="hauls" active={buyTab === "hauls"} onClick={() => switchBuyTab("hauls")}>Contracts</TabButton>
              <TabButton id="gear" active={buyTab === "gear"} onClick={() => switchBuyTab("gear")}>Gear</TabButton>
            </div>
          </div>
          <div className="flex-1 overflow-y-auto p-2 space-y-2">
            {loadingStock ? (
              <div className="p-4 text-muted">Loading stock...</div>
            ) : buyTab === "hauls" ? (
              hauls.length === 0 ? (
                <div className="p-4 text-muted">No contracts available</div>
              ) : (
                hauls.map((haul) => (
                  <div key={haul.id} className="flex items-start gap-3 p-3 rounded-lg" style={{ backgroundColor: "rgba(0, 0, 0, 0.35)" }}>
                    <WaxSeal variant={getSealVariant(haul.id)} symbolIndex={getSealSymbolIndex(haul.id)} />
                    <div className="flex-1 min-w-0">
                      <HaulItem
                        name={haul.name}
                        destinationName={haul.destinationName}
                        destinationHint={haul.destinationHint}
                        payout={haul.payout}
                        flavor={haul.originFlavor}
                      />
                    </div>
                    <Button variant="secondary" size="sm" onClick={() => claimHaul(haul.id)} disabled={isPending(`haul:${haul.id}`) || packFull} className="flex-shrink-0">
                      <MaskedIcon icon="receive-money.svg" className="w-4 h-4" color="currentColor" />
                      Claim
                    </Button>
                  </div>
                ))
              )
            ) : filteredStock.length === 0 ? (
              <div className="p-4 text-muted">Nothing available</div>
            ) : (
              <>
                {filteredStock.map((item) => {
                  const buying = isPending(`buy:${item.id}`);
                  return (
                    <div key={item.id} className="flex items-start gap-3 p-3 rounded-lg" style={{ backgroundColor: "rgba(0, 0, 0, 0.35)" }}>
                      <div className="w-8 h-8 flex-shrink-0 flex items-center justify-center">
                        <MaskedIcon icon={itemTypeIcon(item.type)} className="w-5 h-5" color="#D0BD62" />
                      </div>
                      <div className="flex-1 min-w-0">
                        <div className="text-primary flex items-center gap-2 flex-wrap">
                          {item.name}
                          {playerCombatLevel < item.requiredCombat && (
                            <span className="text-negative text-[11px] font-bold uppercase tracking-wide border border-negative/40 px-1 rounded flex-shrink-0">
                              {item.requiredCombat === 1 ? "Trained" : "Expert"} Combat
                            </span>
                          )}
                          <span className="text-muted">({item.quantity} available)</span>
                        </div>
                        {item.description && (
                          <div className="text-muted mt-0.5 truncate">{item.description}</div>
                        )}
                      </div>
                      <div className="flex items-center gap-1 flex-shrink-0">
                        <Button variant="secondary" size="sm" onClick={() => buy(item)} disabled={buying || !canBuy(item)}>
                          <MaskedIcon icon="pay-money.svg" className="w-4 h-4" color="currentColor" />
                          {item.buyPrice}g
                        </Button>
                      </div>
                    </div>
                  );
                })}
              </>
            )}
          </div>
        </div>

        {/* SELL column */}
        <div className="flex-1 flex flex-col border-l border-edge min-w-0">
          <div className="p-3 pt-5">
            <h3 className="font-header text-accent text-[32px] leading-tight">Sell</h3>
            <p className="text-muted mt-0.5">The factor will take things off your hands. Click to sell.</p>
          </div>

          <div className="flex-1 overflow-y-auto p-2 space-y-2">
            {sellGroups.length === 0 ? (
              <div className="p-4 text-muted">Nothing here</div>
            ) : (
              sellGroups.map(({ group, label, items }) => (
                <div key={group}>
                  <div className="sticky top-0 z-10 py-1 mb-1 text-muted font-bold text-[14px] uppercase tracking-wide bg-page/90 border-b border-edge/40">
                    {label}
                  </div>
                  <div className="space-y-2">
                    {items.map(({ item, index }) => {
                      const price = sellPrices[item.defId];
                      const sellable = canSell(item);
                      return (
                        <div
                          key={`${item.defId}-${index}`}
                          className="flex items-start gap-3 p-3 rounded-lg"
                          style={{ backgroundColor: "rgba(0, 0, 0, 0.35)" }}
                        >
                          {item.type === "haul" ? (
                            <WaxSeal
                              variant={getSealVariant(item.haulOfferId ?? item.defId)}
                              symbolIndex={getSealSymbolIndex(item.haulOfferId ?? item.defId)}
                            />
                          ) : (
                            <div className="w-8 h-8 flex-shrink-0 flex items-center justify-center">
                              <MaskedIcon icon={itemTypeIcon(item.type)} className="w-5 h-5" color="#D0BD62" />
                            </div>
                          )}
                          <div className="flex-1 min-w-0">
                            {item.type === "haul" ? (
                              <HaulItem
                                name={item.name}
                                destinationName={item.destinationName}
                                destinationHint={item.destinationHint}
                                payout={item.payout}
                                flavor={item.description}
                              />
                            ) : (
                              <>
                                <div className="text-primary flex items-center gap-2">
                                  {item.name}
                                  {item.isEquipped && (
                                    <span className="text-accent text-[12px] font-bold uppercase tracking-wide border border-accent/40 px-1 rounded">
                                      equipped
                                    </span>
                                  )}
                                </div>
                                {item.description && (
                                  <div className="text-muted mt-0.5 truncate">{item.description}</div>
                                )}
                              </>
                            )}
                          </div>
                          {sellable && (
                            <Button
                              variant="secondary"
                              size="sm"
                              onClick={() => sell(index, item.defId)}
                              disabled={isPending(`sell:${index}`)}
                              className="flex-shrink-0"
                            >
                              <MaskedIcon icon="pay-money.svg" className="w-4 h-4" color="currentColor" />
                              Sell
                              <span className="text-positive">+{price}g</span>
                            </Button>
                          )}
                          {item.type === "haul" && item.haulOfferId && (
                            <AlertDialog>
                              <AlertDialogTrigger asChild>
                                <Button variant="secondary" size="icon" disabled={loading} title="Abandon" className="flex-shrink-0">
                                  <MaskedIcon icon="cancel.svg" className="w-5 h-5" color="currentColor" />
                                </Button>
                              </AlertDialogTrigger>
                              <AlertDialogContent size="sm">
                                <AlertDialogHeader>
                                  <AlertDialogTitle>Abandon {item.name}?</AlertDialogTitle>
                                  <AlertDialogDescription>This contract will be lost. It will not be returned to the market.</AlertDialogDescription>
                                </AlertDialogHeader>
                                <AlertDialogFooter>
                                  <AlertDialogCancel>
                                    <MaskedIcon icon="cancel.svg" className="w-4 h-4" color="currentColor" />
                                    Keep
                                  </AlertDialogCancel>
                                  <AlertDialogAction variant="destructive" onClick={() => doAction({ action: "abandon_haul", offerId: item.haulOfferId! })}>
                                    <MaskedIcon icon="trash-can.svg" className="w-4 h-4" color="currentColor" />
                                    Abandon
                                  </AlertDialogAction>
                                </AlertDialogFooter>
                              </AlertDialogContent>
                            </AlertDialog>
                          )}
                        </div>
                      );
                    })}
                  </div>
                </div>
              ))
            )}

            {packCapacity > packCount && (
              <div>
                <div className="sticky top-0 z-10 py-1 mb-1 text-muted font-bold text-[14px] uppercase tracking-wide bg-page/90 border-b border-edge/40">
                  Free Slots
                </div>
                <div className="space-y-2">
                  {Array.from({ length: packCapacity - packCount }, (_, i) => (
                    <div
                      key={`ghost-${i}`}
                      className="flex items-center gap-3 p-3 rounded-lg border border-dashed border-edge/40 text-muted/40"
                      style={{ minHeight: "3.5rem" }}
                    >
                      <div className="w-8 h-8 flex-shrink-0" />
                      <span className="italic">empty</span>
                    </div>
                  ))}
                </div>
              </div>
            )}
          </div>
        </div>
      </div>

      {/* Docked over the bottom rather than inserted above the bar: a banner in the
          layout flow shoves the whole screen down the moment a purchase lands, and
          the row you just clicked slides out from under the cursor. */}
      {banner && (
        <div
          className={`absolute bottom-0 left-0 right-0 z-20 px-4 py-2 text-center bg-panel border-t border-edge ${banner.tone}`}
          role="status"
          aria-live="polite"
        >
          {banner.text}
        </div>
      )}
    </div>
  );
}
