using Dreamlands.Game;
using Dreamlands.Rules;

namespace Dreamlands.Game.Tests;

public class MarketTests
{
    static readonly BalanceData Balance = BalanceData.Default;

    static PlayerState Fresh() => PlayerState.NewGame("test", 99, Balance);

    static SettlementState MakeSettlement(string biome = "plains") => new() { Biome = biome };

    [Fact]
    public void InitializeSettlement_DoesNotStockFood()
    {
        // Food was removed from market catalogs in haversack_refactor.md.
        // Rations are now free at any settlement (Rations.Refill on entry).
        var state = Fresh();
        var settlement = Market.InitializeSettlement("Camp", "forest", 1, SettlementSize.Camp, state, Balance, new Random(1));

        Assert.False(settlement.Stock.ContainsKey("food_protein"));
        Assert.False(settlement.Stock.ContainsKey("food_grain"));
        Assert.False(settlement.Stock.ContainsKey("food_sweets"));
        Assert.False(settlement.Stock.ContainsKey("food_ration"));
    }

    [Fact]
    public void InitializeSettlement_AlwaysStocksMedicalKit()
    {
        var state = Fresh();
        var settlement = Market.InitializeSettlement("Camp", "forest", 2, SettlementSize.Camp, state, Balance, new Random(1));

        Assert.True(settlement.Stock.ContainsKey("medical_kit"));
    }

    [Fact]
    public void InitializeSettlement_SpecialtyMedicines_NotAtTown()
    {
        var state = Fresh();
        var town = Market.InitializeSettlement("Town", "plains", 2, SettlementSize.Town, state, Balance, new Random(1));

        var specialtyMeds = town.Stock.Keys
            .Where(id => Balance.Items.TryGetValue(id, out var d) && d.Cures.Count > 0 && id != "medical_kit")
            .ToList();

        Assert.Empty(specialtyMeds);
    }

    [Fact]
    public void InitializeSettlement_SpecialtyMedicines_CanAppearAtOutpost()
    {
        var state = Fresh();
        // Try several seeds — at least one should stock a specialty medicine at a plains outpost tier 2
        var found = Enumerable.Range(0, 20).Any(seed =>
        {
            var outpost = Market.InitializeSettlement("Outpost", "plains", 2, SettlementSize.Outpost, state, Balance, new Random(seed));
            return outpost.Stock.Keys.Any(id => Balance.Items.TryGetValue(id, out var d) && d.Cures.Count > 0 && id != "medical_kit");
        });

        Assert.True(found, "Expected at least one seed to stock a specialty medicine at an outpost");
    }

    [Fact]
    public void InitializeSettlement_StocksEquipment_WhenOutpostOrLarger()
    {
        var state = Fresh();
        var camp = Market.InitializeSettlement("Camp", "plains", 1, SettlementSize.Camp, state, Balance, new Random(1));
        var outpost = Market.InitializeSettlement("Outpost", "plains", 1, SettlementSize.Outpost, state, Balance, new Random(1));

        var campEquip = camp.Stock.Keys
            .Where(id => Balance.Items.TryGetValue(id, out var d) && d.Type is ItemType.Weapon or ItemType.Armor)
            .ToList();
        var outpostEquip = outpost.Stock.Keys
            .Where(id => Balance.Items.TryGetValue(id, out var d) && d.Type is ItemType.Weapon or ItemType.Armor)
            .ToList();

        Assert.Empty(campEquip);
        Assert.True(outpostEquip.Count >= 1);
    }

    [Fact]
    public void InitializeSettlement_StocksTools_WhenOutpostOrLarger()
    {
        var state = Fresh();
        var camp = Market.InitializeSettlement("Camp", "plains", 1, SettlementSize.Camp, state, Balance, new Random(1));
        var outpost = Market.InitializeSettlement("Outpost", "plains", 1, SettlementSize.Outpost, state, Balance, new Random(1));

        // Exclude medical_kit — it is always stocked at all settlement sizes separately
        var campTools = camp.Stock.Keys
            .Where(id => id != "medical_kit" && Balance.Items.TryGetValue(id, out var d) && d.Type == ItemType.Tool)
            .ToList();
        var outpostTools = outpost.Stock.Keys
            .Where(id => id != "medical_kit" && Balance.Items.TryGetValue(id, out var d) && d.Type == ItemType.Tool)
            .ToList();

        Assert.Empty(campTools);
        Assert.True(outpostTools.Count >= 1);
    }

    [Fact]
    public void InitializeSettlement_Tools_RespectBiome()
    {
        var state = Fresh();
        // plains tier 1 tools: traders_ledger, cartographers_kit
        // scrub-only tools should not appear in plains
        var settlement = Market.InitializeSettlement("Outpost", "plains", 1, SettlementSize.City, state, Balance, new Random(1));

        var toolIds = settlement.Stock.Keys
            .Where(id => Balance.Items.TryGetValue(id, out var d) && d.Type == ItemType.Tool)
            .ToList();

        foreach (var id in toolIds)
        {
            var def = Balance.Items[id];
            Assert.True(def.Biome == null || def.Biome == "plains",
                $"Tool {id} has biome {def.Biome}, expected plains or universal");
        }
    }

    [Fact]
    public void InitializeSettlement_Tools_ExcludesNoCostItems()
    {
        var state = Fresh();
        // lead_lined_case has no Cost — should never appear
        var settlement = Market.InitializeSettlement("City", "forest", 3, SettlementSize.City, state, Balance, new Random(1));

        Assert.False(settlement.Stock.ContainsKey("lead_lined_case"));
    }

    [Fact]
    public void InitializeSettlement_NoTradeGoods()
    {
        var state = Fresh();
        var settlement = Market.InitializeSettlement("City", "forest", 3, SettlementSize.City, state, Balance, new Random(1));

        // No trade goods should be in stock (they've been removed from the catalog)
        var tradeGoodCount = settlement.Stock.Keys
            .Count(id => Balance.Items.TryGetValue(id, out var d) && d.Type == ItemType.Haul);
        Assert.Equal(0, tradeGoodCount);
    }

    // Removed: Buy_Food_Success — food no longer sold by markets.
    // Rations are free at any settlement (Rations.Refill on entry).

    [Fact]
    public void Buy_Equipment_AutoEquips()
    {
        var state = Fresh();
        state.Gold = 100;
        var settlement = MakeSettlement();
        settlement.Prices["hunting_knife"] = 15;
        settlement.Stock["hunting_knife"] = 1;

        var result = Market.Buy(state, "hunting_knife", settlement, Balance, new Random(1));

        Assert.True(result.Success);
        Assert.NotNull(state.EquippedWeapon);
        Assert.Equal("hunting_knife", state.EquippedWeapon.DefId);
    }

    [Fact]
    public void Buy_AboveCombatTier_GoesToPackInsteadOfAutoEquipping()
    {
        var state = Fresh();
        state.Gold = 100;
        var settlement = MakeSettlement();
        settlement.Prices["hatchet"] = 15;
        settlement.Stock["hatchet"] = 1;

        // Untrained buying an axe: the sale goes through, but the weapon slot stays empty.
        var result = Market.Buy(state, "hatchet", settlement, Balance, new Random(1));

        Assert.True(result.Success);
        Assert.Null(state.EquippedWeapon);
        Assert.Contains(state.Pack, i => i.DefId == "hatchet" && !i.IsEquipped);
    }

    [Fact]
    public void Buy_AboveCombatTier_MustFitInPack()
    {
        var state = Fresh();
        state.Gold = 100;
        state.PackCapacity = 0;
        var settlement = MakeSettlement();
        settlement.Prices["hatchet"] = 15;
        settlement.Stock["hatchet"] = 1;

        // Auto-equip is what lets a purchase bypass pack capacity. Gear the player
        // cannot equip does not get that bypass, so a full pack refuses the sale.
        var result = Market.Buy(state, "hatchet", settlement, Balance, new Random(1));

        Assert.False(result.Success);
        Assert.Equal("Pack is full", result.Message);
        Assert.Equal(100, state.Gold);
        Assert.Equal(1, settlement.Stock["hatchet"]);
    }

    [Fact]
    public void Buy_AtCombatTier_StillAutoEquipsPastAFullPack()
    {
        var state = Fresh();
        state.Skills[Skill.Combat] = SkillTier.Trained;
        state.Gold = 100;
        state.PackCapacity = 0;
        var settlement = MakeSettlement();
        settlement.Prices["hatchet"] = 15;
        settlement.Stock["hatchet"] = 1;

        var result = Market.Buy(state, "hatchet", settlement, Balance, new Random(1));

        Assert.True(result.Success);
        Assert.Equal("hatchet", state.EquippedWeapon!.DefId);
    }

    [Fact]
    public void Buy_FailsWhenPackFull()
    {
        var state = Fresh();
        state.Gold = 100;
        // Fill pack to capacity then reduce capacity to zero to simulate full pack
        state.PackCapacity = 1;
        state.Pack.Add(new ItemInstance("hunting_knife", "Hunting Knife") { IsEquipped = true });
        state.PackCapacity = 1; // pack has 1 item, capacity 1 → full
        var settlement = MakeSettlement();
        settlement.Prices["hatchet"] = 15;
        settlement.Stock["hatchet"] = 1;

        // Hatchet is a weapon; EquippedWeapon is hunting_knife (already equipped), so no auto-equip
        var result = Market.Buy(state, "hatchet", settlement, Balance, new Random(1));
        Assert.False(result.Success);
        Assert.Equal(100, state.Gold);
    }

    [Fact]
    public void Buy_FailsWhenNotEnoughGold()
    {
        var state = Fresh();
        state.Gold = 0;
        var settlement = MakeSettlement();
        settlement.Prices["hunting_knife"] = 15;
        settlement.Stock["hunting_knife"] = 1;

        var result = Market.Buy(state, "hunting_knife", settlement, Balance, new Random(1));
        Assert.False(result.Success);
    }

    [Fact]
    public void ClaimHaul_Success()
    {
        var state = Fresh();
        var settlement = MakeSettlement();
        var haul = new ItemInstance("haul", "Spice Delivery")
        {
            HaulOfferId = "offer_1",
            HaulDefId = "test_haul",
            DestinationSettlementId = "dest_1",
            DestinationHint = "A plains settlement in the north",
            Payout = 30,
        };
        settlement.HaulOffers.Add(haul);

        var result = Market.ClaimHaul(state, "offer_1", settlement);

        Assert.True(result.Success);
        Assert.Contains(state.Pack, i => i.DefId == "haul");
        Assert.Contains("Spice Delivery", result.Message);
    }

    [Fact]
    public void ClaimHaul_FailsWhenPackFull()
    {
        var state = Fresh();
        state.PackCapacity = 0;
        var settlement = MakeSettlement();
        settlement.HaulOffers.Add(new ItemInstance("haul", "Test Haul")
        {
            HaulOfferId = "offer_1",
            HaulDefId = "test", DestinationSettlementId = "x",
            DestinationHint = "somewhere", Payout = 10,
        });

        var result = Market.ClaimHaul(state, "offer_1", settlement);
        Assert.False(result.Success);
    }

    [Fact]
    public void ClaimHaul_FailsWhenNotFound()
    {
        var state = Fresh();
        var settlement = MakeSettlement();

        var result = Market.ClaimHaul(state, "nonexistent", settlement);
        Assert.False(result.Success);
    }

    [Fact]
    public void ClaimHaul_RemovesFromOffers()
    {
        var state = Fresh();
        var settlement = MakeSettlement();
        settlement.HaulOffers.Add(new ItemInstance("haul", "Haul A")
        {
            HaulOfferId = "offer_a",
            HaulDefId = "a", DestinationSettlementId = "x",
            DestinationHint = "somewhere", Payout = 10,
        });
        settlement.HaulOffers.Add(new ItemInstance("haul", "Haul B")
        {
            HaulOfferId = "offer_b",
            HaulDefId = "b", DestinationSettlementId = "y",
            DestinationHint = "elsewhere", Payout = 20,
        });

        Market.ClaimHaul(state, "offer_a", settlement);

        Assert.Single(settlement.HaulOffers);
        Assert.Equal("Haul B", settlement.HaulOffers[0].DisplayName);
    }

    [Fact]
    public void Restock_ReplenishesMedicine()
    {
        var settlement = MakeSettlement();
        // shustov_tonic is a reusable Tool that cures irradiated — restocks normally
        settlement.Stock["shustov_tonic"] = 0;
        settlement.Prices["shustov_tonic"] = 40;
        settlement.LastRestockDay = 1;

        Market.Restock(settlement, SettlementSize.Town, currentDay: 10, Balance, new Random(1));

        Assert.True(settlement.Stock["shustov_tonic"] > 0);
    }

    [Fact]
    public void Sell_TakesTheItemAtThatIndex_NotTheFirstOfItsKind()
    {
        // The bug the index exists to kill: staging a sale by def id sold whichever
        // copy came first in the pack, which is the equipped one often enough to hurt.
        var state = Fresh();
        state.Pack.Clear();
        state.Pack.Add(new ItemInstance("hatchet", "Hatchet") { IsEquipped = true });
        state.Pack.Add(new ItemInstance("hatchet", "Hatchet"));

        var result = Market.Sell(state, 1, "hatchet", Balance);

        Assert.True(result.Success);
        var remaining = Assert.Single(state.Pack);
        Assert.True(remaining.IsEquipped);
    }

    [Fact]
    public void Sell_RefusesWhenThePackHasShiftedUnderTheCaller()
    {
        var state = Fresh();
        state.Pack.Clear();
        state.Pack.Add(new ItemInstance("hatchet", "Hatchet"));

        // Caller thinks slot 0 holds a medical kit; it doesn't. Refuse rather than
        // sell the hatchet they never clicked.
        var result = Market.Sell(state, 0, "medical_kit", Balance);

        Assert.False(result.Success);
        Assert.Single(state.Pack);
    }

    [Fact]
    public void Sell_RefusesAnIndexPastTheEndOfThePack()
    {
        var state = Fresh();
        state.Pack.Clear();

        var result = Market.Sell(state, 3, "hatchet", Balance);

        Assert.False(result.Success);
    }

    [Fact]
    public void Sell_PaysOutAndUnequips()
    {
        var state = Fresh();
        state.Pack.Clear();
        state.Gold = 0;
        state.Pack.Add(new ItemInstance("hatchet", "Hatchet") { IsEquipped = true });

        var result = Market.Sell(state, 0, "hatchet", Balance);

        Assert.True(result.Success);
        Assert.Empty(state.Pack);
        Assert.Null(state.EquippedWeapon);
        Assert.Equal(Market.GetSellPrice(Balance.Items["hatchet"], Balance), state.Gold);
    }

    [Fact]
    public void Sell_RefusesHauls()
    {
        var state = Fresh();
        state.Pack.Clear();
        state.Pack.Add(new ItemInstance("haul", "Crate of Something")
        {
            HaulOfferId = "offer-1",
            HaulDefId = "somewhere/crate",
        });

        var result = Market.Sell(state, 0, "haul", Balance);

        Assert.False(result.Success);
        Assert.Equal("Cannot sell hauls", result.Message);
        Assert.Single(state.Pack);
    }

    [Fact]
    public void GetSellPrice_ReturnsBaseTimesRatio()
    {
        var def = Balance.Items["scimitar"];
        var price = Market.GetSellPrice(def, Balance);
        var expected = Math.Max(1, (int)Math.Round(def.Cost!.Value * Balance.Trade.SellRatio));
        Assert.Equal(expected, price);
    }
}
