using Dalamud.Configuration;
using System;
using System.Collections.Generic;

namespace Monetarist;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 0;

    public string BuyListText { get; set; } = string.Empty;

    // Inventory counts captured by "Start trip", keyed by BuyEntry.Key, so stock you
    // already owned before leaving doesn't count as bought.
    public Dictionary<string, int> Baseline { get; set; } = new();

    // Most units of each item seen this trip (in bags, plus sold), so listing items on a retainer
    // doesn't make them look like they never arrived.
    public Dictionary<string, int> Received { get; set; } = new();

    public float BuyerTaxPercent { get; set; } = 5f;
    public float SellerTaxPercent { get; set; } = 5f;
    public bool UseLiveSellerTax { get; set; } = true;
    public string RetainerCity { get; set; } = "Limsa Lominsa";

    public string SellWorldOverride { get; set; } = string.Empty;
    public SellBasis Basis { get; set; } = SellBasis.Lower;
    public float OutlierK { get; set; } = 3f;
    public float MarginWarnPercent { get; set; } = 10f;
    public int RefreshSeconds { get; set; } = 180;

    public bool ShowHud { get; set; } = true;
    public bool LockHud { get; set; } = false;
    public bool HideCompleted { get; set; } = false;
    public bool ShowDtrBar { get; set; } = true;
    public bool WarnUndercut { get; set; } = true;

    // Each character's retainer names, remembered from the game, to spot your own listings on Universalis.
    public Dictionary<string, List<string>> Retainers { get; set; } = new();
    public Palette Palette { get; set; } = Palette.Strawberry;
    public float HudOpacity { get; set; } = 0.92f;

    public Role Role { get; set; } = Role.Solo;
    public DetectionMode Detection { get; set; } = DetectionMode.Both;
    public TrackingMode Tracking { get; set; } = TrackingMode.Automatic;

    // The "Game link" from the sheet's welcome page: the web app URL with ?key=... on the end.
    public string SheetUrl { get; set; } = string.Empty;
    public int SheetPollSeconds { get; set; } = 60;

    // Unix ms of the trip the sheet says is current; newer remote trips re-capture the baseline.
    public long TripStart { get; set; }
    public long TripEnd { get; set; }

    public bool TripActive => TripStart > TripEnd;

    // Unix ms of the buy list text last applied, so a newer list on the sheet replaces it.
    public long BuyListUpdated { get; set; }

    public List<Purchase> Purchases { get; set; } = new();
    public List<Sale> Sales { get; set; } = new();

    public bool SheetEnabled => SheetSync.TryParseLink(SheetUrl, out _, out _);

    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}
