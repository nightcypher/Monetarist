using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Chat;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.ImGuiNotification.EventArgs;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace Monetarist;

// Watches this client's own market board purchases two ways and merges them:
// the game's purchase log message (item, quantity, sometimes gil) and the inventory/gil
// delta seen while the board is open (gil actually paid, tax included).
// Each purchase then waits on a notification card where the player can flip whether it counts.
public sealed class PurchaseCapture : IDisposable
{
    // LogMessage rows that read "You purchase ..." with lnum1 = item, lnum2 = quantity, lnum3 = gil.
    private static readonly HashSet<uint> PurchaseWithGil = new() { 1687, 6043 };
    private static readonly HashSet<uint> PurchaseNoGil = new() { 734, 735 };

    private const uint HqOffset = 1_000_000;
    private static readonly TimeSpan BoardGrace = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PairWindow = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan CardTime = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(200);
    private static readonly string[] BoardAddons = { "ItemSearchResult", "ItemSearch" };

    private sealed class Card
    {
        public required bool DefaultTrack;
        public bool? Decision;
        public bool Resolved;
        public readonly List<Purchase> Purchases = new();
        public IActiveNotification? Active;
    }

    private readonly Plugin plugin;
    private readonly Dictionary<string, int> lastCounts = new();
    private readonly List<(DateTime At, BuyEntry Entry, int Qty)> itemGains = new();
    private readonly List<(DateTime At, long Gil)> gilSpends = new();
    private readonly List<(DateTime At, Purchase Purchase)> fresh = new();
    private readonly Dictionary<bool, Card> openCards = new();
    private readonly LinkedList<string> log = new();

    private long lastGil = -1;
    private DateTime boardSeen = DateTime.MinValue;
    private DateTime lastUpdate = DateTime.MinValue;

    public PurchaseCapture(Plugin plugin)
    {
        this.plugin = plugin;
        Plugin.ChatGui.LogMessage += OnLogMessage;
    }

    public IEnumerable<string> Log => log;

    public int Waiting => fresh.Count + openCards.Values.Sum(c => c.Purchases.Count);

    private Configuration Configuration => plugin.Configuration;

    private bool Active => Configuration.Role != Role.Seller && Configuration.TripActive && Configuration.Tracking != TrackingMode.Off;

    private bool BoardRecent => DateTime.UtcNow - boardSeen < BoardGrace;

    public void ResetCounts()
    {
        lastCounts.Clear();
        lastGil = -1;
    }

    public unsafe void Update()
    {
        var now = DateTime.UtcNow;
        if (now - lastUpdate < Interval)
            return;
        lastUpdate = now;

        Commit(now);
        if (!Active || !Plugin.ClientState.IsLoggedIn)
        {
            ResetCounts();
            return;
        }

        if (BoardAddons.Any(name => Plugin.GameGui.GetAddonByName(name) is { IsNull: false, IsVisible: true }))
            boardSeen = now;

        var inventory = InventoryManager.Instance();
        if (inventory == null)
            return;

        var gil = (long)inventory->GetGil();
        var watchInventory = Configuration.Detection != DetectionMode.Chat && BoardRecent;
        if (watchInventory && lastGil >= 0 && gil < lastGil)
            gilSpends.Add((now, lastGil - gil));
        lastGil = gil;

        foreach (var entry in plugin.Trip.Entries)
        {
            var count = inventory->GetInventoryItemCount(entry.ItemId, entry.Hq);
            if (watchInventory && lastCounts.TryGetValue(entry.Key, out var last) && count > last)
                itemGains.Add((now, entry, count - last));
            lastCounts[entry.Key] = count;
        }

        PairInventory(now);
    }

    private void PairInventory(DateTime now)
    {
        if (itemGains.Count > 0 && gilSpends.Count > 0)
        {
            var spent = gilSpends.Sum(g => g.Gil);
            // Several list items landing in one window (rare) share the gil by their max price.
            var weight = itemGains.Sum(g => (double)g.Qty * Math.Max(1, g.Entry.MaxPrice));
            foreach (var (_, entry, qty) in itemGains)
            {
                var paid = spent * (qty * (double)Math.Max(1, entry.MaxPrice)) / weight;
                Record(entry.ItemId, entry.Hq, qty, 0, Math.Round(paid), itemGains.Count > 1 ? "inventory (split)" : "inventory");
            }

            itemGains.Clear();
            gilSpends.Clear();
            return;
        }

        itemGains.RemoveAll(g => now - g.At > PairWindow);
        gilSpends.RemoveAll(g => now - g.At > PairWindow);
    }

    private void OnLogMessage(ILogMessage message)
    {
        if (!Active || Configuration.Detection == DetectionMode.Inventory || !BoardRecent)
            return;

        var id = message.LogMessageId;
        var ints = new List<int>();
        for (var i = 0; i < message.ParameterCount; i++)
        {
            if (message.TryGetIntParameter(i, out var v))
                ints.Add(v);
        }

        var known = PurchaseWithGil.Contains(id) || PurchaseNoGil.Contains(id);
        AddLog($"{(known ? "purchase" : "other")} #{id} [{string.Join(", ", ints)}]");
        if (!known || ints.Count == 0)
            return;

        var rawItem = (uint)ints[0];
        var hq = rawItem > HqOffset;
        var itemId = hq ? rawItem - HqOffset : rawItem;
        var qty = id == 735 || ints.Count < 2 ? 1 : Math.Max(1, ints[1]);
        var gil = PurchaseWithGil.Contains(id) && ints.Count >= 3 ? ints[2] : 0;

        Record(itemId, hq, qty, gil > 0 ? (double)gil / qty : 0, 0, "chat");
    }

    private void Record(uint itemId, bool hq, int qty, double unitPrice, double paid, string method)
    {
        var now = DateTime.UtcNow;
        var key = $"{itemId}:{(hq ? "HQ" : "NQ")}";

        // The log message and the inventory delta describe the same purchase; fill in each other's gaps.
        foreach (var (at, p) in fresh)
        {
            if (now - at > MergeWindow || p.KeyOf() != key || p.Qty != qty || p.Method.StartsWith(method[..4]))
                continue;
            if (p.UnitPrice <= 0)
                p.UnitPrice = unitPrice;
            if (p.Paid <= 0)
                p.Paid = paid;
            p.Method = "chat+inventory";
            AddLog($"  merged into {qty}x {p.Item}{(p.Paid > 0 ? $", paid {p.Paid:N0}" : p.UnitPrice > 0 ? $" @ {p.UnitPrice:N0}" : string.Empty)}");
            return;
        }

        var name = Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.Name.ExtractText() ?? $"Item #{itemId}";
        var purchase = new Purchase
        {
            At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Buyer = plugin.Trip.CharacterName,
            World = plugin.Trip.CurrentWorld,
            ItemId = itemId,
            Item = name,
            Hq = hq,
            Qty = qty,
            UnitPrice = unitPrice,
            Paid = paid,
            Method = method,
        };
        fresh.Add((now, purchase));
        AddLog($"  {method}: {qty}x {name}{(hq ? " HQ" : string.Empty)}{(paid > 0 ? $", paid {paid:N0}" : unitPrice > 0 ? $" @ {unitPrice:N0}" : string.Empty)}");
    }

    private void Commit(DateTime now)
    {
        var ready = fresh.Where(f => now - f.At > MergeWindow).ToList();
        foreach (var item in ready)
        {
            fresh.Remove(item);
            var onList = plugin.Trip.Entries.Any(e => e.Key == item.Purchase.KeyOf());
            AddToCard(onList && Configuration.Tracking == TrackingMode.Automatic, onList, item.Purchase);
        }
    }

    private void AddToCard(bool defaultTrack, bool onList, Purchase purchase)
    {
        if (openCards.TryGetValue(defaultTrack, out var card) && !card.Resolved && card.Active != null)
        {
            card.Purchases.Add(purchase);
            card.Active.Content = CardText(card, onList);
            card.Active.ExtendBy(TimeSpan.FromSeconds(4));
            return;
        }

        card = new Card { DefaultTrack = defaultTrack };
        card.Purchases.Add(purchase);
        openCards[defaultTrack] = card;

        var active = Plugin.NotificationManager.AddNotification(new Notification
        {
            Title = defaultTrack ? "Monetarist · tracking" : "Monetarist · not tracked yet",
            Content = CardText(card, onList),
            Type = defaultTrack ? NotificationType.Success : NotificationType.Info,
            InitialDuration = CardTime,
            UserDismissable = true,
        });
        card.Active = active;
        active.DrawActions += args => DrawCardButton(card);
        active.Dismiss += args => Resolve(card, args);
    }

    private static string CardText(Card card, bool onList)
    {
        var cost = card.Purchases.Sum(p => p.Paid > 0 ? p.Paid : p.UnitPrice * p.Qty);
        var gil = cost > 0 ? $" · {cost:N0} gil" : string.Empty;
        var head = card.Purchases.Count == 1
            ? $"Bought {card.Purchases[0].Qty} × {Label(card.Purchases[0])}{gil}"
            : $"{card.Purchases.Count} purchases{gil}\n{string.Join(", ", card.Purchases.Select(p => $"{Label(p)} ×{p.Qty}"))}";
        var tail = card.DefaultTrack ? "Counts toward the trip." : onList ? "Press Track to count it." : "Not on your list. Press Track to count it anyway.";
        return $"{head}\n{tail}";
    }

    private static string Label(Purchase p) => p.Hq ? $"{p.Item} (HQ)" : p.Item;

    private static void DrawCardButton(Card card)
    {
        if (card.Resolved)
            return;
        if (ImGui.Button(card.DefaultTrack ? "Don't track" : "Track"))
        {
            card.Decision = !card.DefaultTrack;
            card.Active?.DismissNow();
        }
    }

    private void Resolve(Card card, INotificationDismissArgs? args)
    {
        if (card.Resolved)
            return;
        card.Resolved = true;
        if (openCards.TryGetValue(card.DefaultTrack, out var open) && open == card)
            openCards.Remove(card.DefaultTrack);

        var track = card.Decision ?? card.DefaultTrack;
        AddLog($"  {(track ? "tracked" : "not tracked")}: {card.Purchases.Count} purchase(s){(args?.Reason == NotificationDismissReason.Timeout ? " (timed out)" : string.Empty)}");
        if (!track)
            return;

        Configuration.Purchases.AddRange(card.Purchases);
        if (Configuration.Purchases.Count > 2000)
            Configuration.Purchases.RemoveRange(0, Configuration.Purchases.Count - 2000);
        Configuration.Save();
        plugin.Trip.ForceUpdate();
    }

    public void Note(string line) => AddLog(line);

    private void AddLog(string line)
    {
        log.AddFirst($"{DateTime.Now:HH:mm:ss} {line}");
        while (log.Count > 40)
            log.RemoveLast();
    }

    public void Dispose()
    {
        Plugin.ChatGui.LogMessage -= OnLogMessage;

        // Unloading mid-card keeps each card's default, so a reload never loses purchases.
        foreach (var (_, purchase) in fresh)
        {
            var onList = plugin.Trip.Entries.Any(e => e.Key == purchase.KeyOf());
            if (onList && Configuration.Tracking == TrackingMode.Automatic)
                Configuration.Purchases.Add(purchase);
        }

        foreach (var card in openCards.Values.ToList())
        {
            Resolve(card, null);
            card.Active?.DismissNow();
        }

        Configuration.Save();
    }
}
