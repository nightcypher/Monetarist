using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace Monetarist;

public enum RowState
{
    NoData,
    Good,
    Thin,
    Gone,
    Done,
}

public sealed record TripRow(
    BuyEntry Entry,
    int Have,
    int Bought,
    int Remaining,
    double AvgCost,
    double SellPrice,
    double Profit,
    double MarginPercent,
    bool ProfitFromActual,
    int OddSales,
    RowState State,
    int Sold,
    long Earned,
    int MyPrice,
    int UndercutPrice,
    string UndercutBy,
    DateTime ListingsUploaded);

public sealed class TripTracker
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    private readonly Configuration configuration;
    private readonly MarketCache market;
    private DateTime lastUpdate = DateTime.MinValue;

    public TripTracker(Configuration configuration, MarketCache market)
    {
        this.configuration = configuration;
        this.market = market;
    }

    public IReadOnlyList<BuyEntry> Entries { get; set; } = Array.Empty<BuyEntry>();
    public IReadOnlyList<TripRow> Rows { get; private set; } = Array.Empty<TripRow>();
    public IReadOnlyList<Purchase> TripPurchases { get; private set; } = Array.Empty<Purchase>();
    public SheetData? Sheet { get; set; }

    public bool Loaded { get; private set; }
    public string CharacterName { get; private set; } = string.Empty;
    public string CurrentWorld { get; private set; } = string.Empty;
    public string HomeWorld { get; private set; } = string.Empty;
    public string SellWorld { get; private set; } = string.Empty;
    public uint FreeSlots { get; private set; }
    public long Gil { get; private set; }
    public double CostLeft { get; private set; }
    public double Spent { get; private set; }
    public int SlotsNeeded { get; private set; }
    public int ItemsDone { get; private set; }
    public int Incoming { get; private set; }
    public int SoldUnits { get; private set; }
    public long Earned { get; private set; }

    // Gil received from sales minus what those units cost (average paid, or max price if unknown).
    public double RealProfit { get; private set; }

    public IReadOnlyList<Sale> TripSales { get; private set; } = Array.Empty<Sale>();
    public IReadOnlyList<string> MyRetainers { get; private set; } = Array.Empty<string>();
    public int UndercutCount { get; private set; }
    public double SellerTaxPercent { get; private set; }
    public bool SellerTaxIsLive { get; private set; }

    public bool Visiting => Loaded && CurrentWorld != HomeWorld;
    public bool IsSeller => configuration.Role == Role.Seller;

    public void ForceUpdate() => lastUpdate = DateTime.MinValue;

    public unsafe void Update()
    {
        var now = DateTime.UtcNow;
        if (now - lastUpdate < Interval)
            return;
        lastUpdate = now;

        var player = Plugin.PlayerState;
        var inventory = InventoryManager.Instance();
        Loaded = Plugin.ClientState.IsLoggedIn && player.IsLoaded && inventory != null;
        if (!Loaded)
            return;

        CurrentWorld = player.CurrentWorld.ValueNullable?.Name.ExtractText() ?? string.Empty;
        HomeWorld = player.HomeWorld.ValueNullable?.Name.ExtractText() ?? string.Empty;
        CharacterName = $"{player.CharacterName}@{HomeWorld}";
        // A buyer prices against the seller's world, which the seller's game writes to the sheet.
        SellWorld = configuration.SellWorldOverride.Trim() is { Length: > 0 } over ? over
            : configuration.Role == Role.Buyer && Sheet?.SellWorld is { Length: > 0 } shared ? shared
            : HomeWorld;
        FreeSlots = inventory->GetEmptySlotsInBag();
        Gil = inventory->GetGil();

        if (SellWorld.Length > 0)
            market.Request(SellWorld, Entries.Select(e => e.ItemId));

        SellerTaxIsLive = false;
        SellerTaxPercent = configuration.SellerTaxPercent;
        if (configuration.UseLiveSellerTax && market.TaxRates is { } rates && rates.TryGetValue(configuration.RetainerCity, out var live))
        {
            SellerTaxPercent = live;
            SellerTaxIsLive = true;
        }

        TripPurchases = CollectPurchases();
        var byKey = TripPurchases.GroupBy(p => p.KeyOf()).ToDictionary(
            g => g.Key,
            g => (Qty: g.Sum(p => p.Qty), Cost: g.Sum(p => p.Cost(configuration.BuyerTaxPercent))));

        // Sales count from the trip's start, including after "End trip": that's when selling happens.
        TripSales = CollectSales();
        var soldByKey = TripSales.GroupBy(s => s.KeyOf()).ToDictionary(
            g => g.Key,
            g => (Qty: g.Sum(s => s.Qty), Net: g.Sum(s => s.Net)));
        double realProfit = 0;

        ReadRetainers();

        var prices = market.World == SellWorld ? market.Items : null;
        var k = Math.Max(1.5, configuration.OutlierK);
        var rows = new List<TripRow>(Entries.Count);
        double costLeft = 0;
        var slotsNeeded = 0;
        var done = 0;
        var incoming = 0;
        var peaked = false;

        foreach (var entry in Entries)
        {
            var count = inventory->GetInventoryItemCount(entry.ItemId, entry.Hq);
            var inBags = Math.Max(0, count - configuration.Baseline.GetValueOrDefault(entry.Key));
            soldByKey.TryGetValue(entry.Key, out var sold);

            // Received only goes up: units listed on a retainer leave the bags but still arrived.
            var have = Math.Max(configuration.Received.GetValueOrDefault(entry.Key), inBags + sold.Qty);
            if (have != configuration.Received.GetValueOrDefault(entry.Key))
            {
                configuration.Received[entry.Key] = have;
                peaked = true;
            }

            byKey.TryGetValue(entry.Key, out var bought);
            var avgCost = bought.Qty > 0 ? bought.Cost / bought.Qty : 0;

            // A buyer's own bags are the truth for what's bought; a seller only learns it from the sheet.
            var boughtQty = IsSeller ? bought.Qty : Math.Max(have, bought.Qty);
            var remaining = Math.Max(0, entry.Quantity - boughtQty);
            var maxCost = PriceStats.CostEach(entry.MaxPrice, configuration.BuyerTaxPercent);

            costLeft += remaining * maxCost;
            if (IsSeller)
            {
                var toReceive = Math.Max(0, boughtQty - have);
                incoming += toReceive;
                slotsNeeded += (toReceive + entry.StackSize - 1) / entry.StackSize;
            }
            else
            {
                slotsNeeded += (remaining + entry.StackSize - 1) / entry.StackSize;
            }

            var finished = IsSeller ? have >= entry.Quantity : remaining == 0;
            if (finished)
                done++;

            var costEach = avgCost > 0 ? avgCost : maxCost;
            double sell = 0, profit = 0, margin = 0;
            var odd = 0;
            var state = RowState.NoData;
            if (prices != null && prices.TryGetValue(entry.ItemId, out var item))
            {
                var stats = PriceStats.Clean(entry.Hq ? item.SalesHq : item.SalesNq, k);
                sell = PriceStats.SellPrice(configuration.Basis, entry.Hq ? item.MinHq : item.MinNq, stats, k);
                odd = stats?.Dropped ?? 0;
                if (sell > 0)
                {
                    profit = PriceStats.NetEach(sell, SellerTaxPercent) - costEach;
                    margin = costEach > 0 ? profit / costEach * 100 : 0;
                    state = profit <= 0 ? RowState.Gone : margin < configuration.MarginWarnPercent ? RowState.Thin : RowState.Good;
                }
            }

            if (finished)
                state = RowState.Done;

            realProfit += sold.Net - sold.Qty * costEach;

            // Your cheapest listing on the sell world, and anyone else's that's cheaper.
            int myPrice = 0, undercut = 0;
            var undercutBy = string.Empty;
            var uploaded = DateTime.MinValue;
            if (prices != null && prices.TryGetValue(entry.ItemId, out var listed) && MyRetainers.Count > 0)
            {
                uploaded = listed.Uploaded;
                var same = listed.Listings.Where(l => l.Hq == entry.Hq && l.Price > 0).ToList();
                var mine = same.Where(l => MyRetainers.Contains(l.Retainer)).ToList();
                if (mine.Count > 0)
                {
                    myPrice = mine.Min(l => l.Price);
                    var lower = same.Where(l => !MyRetainers.Contains(l.Retainer) && l.Price < myPrice).OrderBy(l => l.Price).FirstOrDefault();
                    if (lower != null)
                    {
                        undercut = lower.Price;
                        undercutBy = lower.Retainer;
                    }
                }
            }

            rows.Add(new TripRow(entry, have, boughtQty, remaining, avgCost, sell, profit, margin, avgCost > 0, odd, state, sold.Qty, sold.Net, myPrice, undercut, undercutBy, uploaded));
        }

        Rows = rows;
        if (peaked)
            configuration.Save();
        CostLeft = costLeft;
        Spent = byKey.Values.Sum(v => v.Cost);
        SlotsNeeded = slotsNeeded;
        ItemsDone = done;
        Incoming = incoming;
        SoldUnits = rows.Sum(r => r.Sold);
        Earned = rows.Sum(r => r.Earned);
        RealProfit = realProfit;
        UndercutCount = rows.Count(r => r.UndercutPrice > 0);
    }

    // This trip's purchases: the sheet's rows plus anything captured here that hasn't round-tripped yet.
    private List<Purchase> CollectPurchases()
    {
        var all = new Dictionary<string, Purchase>();
        if (Sheet != null)
        {
            foreach (var p in Sheet.Purchases)
                all[p.Id] = p;
        }

        foreach (var p in configuration.Purchases)
            all.TryAdd(p.Id, p);

        return all.Values.Where(p => p.At >= configuration.TripStart && p.Qty > 0).OrderBy(p => p.At).ToList();
    }

    // Retainer names load with the retainer list (at login or a summoning bell); they're remembered per character.
    private unsafe void ReadRetainers()
    {
        var manager = RetainerManager.Instance();
        if (manager != null && manager->IsReady && CharacterName.Length > 0)
        {
            var names = new List<string>();
            for (uint i = 0; i < manager->GetRetainerCount(); i++)
            {
                var retainer = manager->GetRetainerBySortedIndex(i);
                if (retainer != null && retainer->RetainerId != 0 && retainer->NameString.Length > 0)
                    names.Add(retainer->NameString);
            }

            if (names.Count > 0 && (!configuration.Retainers.TryGetValue(CharacterName, out var known) || !known.SequenceEqual(names)))
            {
                configuration.Retainers[CharacterName] = names;
                configuration.Save();
            }
        }

        MyRetainers = configuration.Retainers.TryGetValue(CharacterName, out var saved) ? saved : Array.Empty<string>();
    }

    // Like purchases: the sheet's sales (the seller's) plus any made here that haven't round-tripped yet.
    private List<Sale> CollectSales()
    {
        if (configuration.TripStart <= 0)
            return new List<Sale>();

        var all = new Dictionary<string, Sale>();
        if (Sheet != null)
        {
            foreach (var s in Sheet.Sales)
                all[s.Id] = s;
        }

        foreach (var s in configuration.Sales)
            all.TryAdd(s.Id, s);

        return all.Values.Where(s => s.At >= configuration.TripStart && s.Qty > 0).OrderBy(s => s.At).ToList();
    }

    public unsafe void CaptureBaseline()
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null)
            return;

        configuration.Baseline.Clear();
        configuration.Received.Clear();
        foreach (var entry in Entries)
        {
            configuration.Baseline[entry.Key] = inventory->GetInventoryItemCount(entry.ItemId, entry.Hq);
        }

        configuration.Save();
        ForceUpdate();
    }

    // An item added to the list mid-trip starts from what's in the bags now, so stock you already had isn't "bought".
    public unsafe void BaselineNewEntries()
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null || configuration.TripStart <= 0 || !Plugin.ClientState.IsLoggedIn)
            return;

        var added = false;
        foreach (var entry in Entries)
        {
            if (configuration.Baseline.ContainsKey(entry.Key))
                continue;
            configuration.Baseline[entry.Key] = inventory->GetInventoryItemCount(entry.ItemId, entry.Hq);
            added = true;
        }

        if (added)
        {
            configuration.Save();
            ForceUpdate();
        }
    }

    public void ClearBaseline()
    {
        configuration.Baseline.Clear();
        configuration.Received.Clear();
        configuration.Save();
        ForceUpdate();
    }
}
