using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace Monetarist.Windows;

public class ConfigWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private readonly Configuration configuration;

    private static readonly string[] Cities =
    {
        "Limsa Lominsa", "Gridania", "Ul'dah", "Ishgard", "Kugane", "Crystarium", "Old Sharlayan", "Tuliyollal",
    };

    private static readonly string[] RoleLabels =
    {
        "Solo: one character travels, buys and sells",
        "Buyer: this character buys, another sells",
        "Seller: this character receives and sells",
    };

    private static readonly string[] TrackingLabels =
    {
        "Automatically (a card lets you say no)",
        "Ask me each time (a card lets you say yes)",
        "Off (record nothing)",
    };

    private static readonly string[] DetectionLabels =
    {
        "Both (recommended)",
        "Purchase message only",
        "Gil and inventory change only",
    };

    private static Vector4 GoldText => Theme.C.Gold;
    private static Vector4 DimText => Theme.C.Mute;
    private static Vector4 WarnText => Theme.C.Bad;

    private IDisposable? theme;

    private string buyListDraft;
    private string lastSeenList;

    public ConfigWindow(Plugin plugin) : base($"Monetarist Settings · {Plugin.Version}###MonetaristConfig")
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(560, 420),
            MaximumSize = new Vector2(1200, 1400),
        };
        this.plugin = plugin;
        configuration = plugin.Configuration;
        buyListDraft = configuration.BuyListText;
        lastSeenList = configuration.BuyListText;
    }

    public void Dispose() { }

    public override void PreDraw() => theme = Theme.Push(configuration.Palette, 1f);

    public override void PostDraw()
    {
        theme?.Dispose();
        theme = null;
    }

    // Section headings in the theme's accent, like the scanner's headings.
    private static bool Section(string label, bool open = false)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Theme.C.Accent);
        var shown = ImGui.CollapsingHeader(label, open ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);
        ImGui.PopStyleColor();
        return shown;
    }

    public override void Draw()
    {
        // A list arriving from the sheet replaces the draft unless you're mid-edit.
        if (lastSeenList != configuration.BuyListText)
        {
            if (buyListDraft == lastSeenList)
                buyListDraft = configuration.BuyListText;
            lastSeenList = configuration.BuyListText;
        }

        if (Section("Role and sharing", true))
            DrawSharing();

        ImGui.Spacing();

        if (Section("Buy list", true))
            DrawBuyList();

        ImGui.Spacing();

        if (Section("Taxes"))
            DrawTaxes();

        ImGui.Spacing();

        if (Section("Prices"))
            DrawPrices();

        ImGui.Spacing();

        if (Section("Purchase detection"))
            DrawDetection();

        ImGui.Spacing();

        if (Section("Sales"))
            DrawSales();

        ImGui.Spacing();

        if (Section("Display"))
            DrawDisplay();
    }

    private void DrawSharing()
    {
        ImGui.SetNextItemWidth(360);
        if (ImGui.BeginCombo("Role", RoleLabels[(int)configuration.Role]))
        {
            foreach (var role in Enum.GetValues<Role>())
            {
                if (ImGui.Selectable(RoleLabels[(int)role], role == configuration.Role))
                {
                    configuration.Role = role;
                    configuration.Save();
                    plugin.Trip.ForceUpdate();
                }
            }

            ImGui.EndCombo();
        }

        var url = configuration.SheetUrl;
        ImGui.SetNextItemWidth(-200);
        if (ImGui.InputTextWithHint("##SheetLink", "Paste the Game link here", ref url, 512, ImGuiInputTextFlags.Password))
        {
            configuration.SheetUrl = url.Trim();
            configuration.Save();
            plugin.Sheet.RefreshNow();
        }

        ImGui.SameLine();
        if (ImGui.Button("Paste link"))
        {
            configuration.SheetUrl = ImGui.GetClipboardText().Trim();
            configuration.Save();
            plugin.Sheet.RefreshNow();
        }

        ImGui.SameLine();
        if (ImGui.Button("Check now"))
            plugin.Sheet.RefreshNow();

        var sheet = plugin.Sheet;
        if (configuration.SheetUrl.Length > 0 && !configuration.SheetEnabled)
            ImGui.TextColored(WarnText, "That isn't a Game link. Copy it again from the sheet's welcome page (it ends in ?key=...).");
        else if (!configuration.SheetEnabled)
            ImGui.TextColored(DimText, "No sheet yet: purchases stay on this PC. Paste the Game link to share them.");
        else if (sheet.LastError != null)
            ImGui.TextColored(WarnText, sheet.LastError);
        else if (sheet.Data is { } data)
            ImGui.TextColored(GoldText, $"Connected · {data.Purchases.Count} purchase(s) on the sheet{(sheet.Pending > 0 ? $" · {sheet.Pending} waiting to send" : string.Empty)}{(configuration.Role == Role.Buyer && data.SellWorld.Length > 0 ? $" · selling on {data.SellWorld}" : string.Empty)}");
        else
            ImGui.TextColored(DimText, "Connecting...");

        ImGui.TextColored(DimText, "With a sheet, the buy list and \"Start trip\" are shared: change them on either client.");
    }

    private void DrawBuyList()
    {
        ImGui.TextColored(DimText, BuyList.FormatHelp);
        ImGui.InputTextMultiline("##BuyList", ref buyListDraft, 32768, new Vector2(-1, 180));

        var changed = buyListDraft != configuration.BuyListText;
        if (!changed)
            ImGui.BeginDisabled();
        if (ImGui.Button("Apply"))
        {
            plugin.SetBuyList(buyListDraft);
            lastSeenList = buyListDraft;
        }
        if (!changed)
            ImGui.EndDisabled();

        ImGui.SameLine();
        if (ImGui.Button("Paste from clipboard"))
            buyListDraft = ImGui.GetClipboardText();

        ImGui.SameLine();
        if (configuration.TripActive)
        {
            if (ImGui.Button("End trip"))
                plugin.EndTrip();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Stop recording purchases. The totals stay until you start the next trip.");
        }
        else
        {
            if (ImGui.Button("Start trip"))
                plugin.StartTrip();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Count from zero: items already in your bags and earlier purchases won't count.");
        }

        var result = plugin.BuyList;
        ImGui.TextColored(GoldText, $"{result.Entries.Count} item(s) on the list");
        if (configuration.TripStart > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(DimText, configuration.TripActive
                ? $"· trip running since {DateTimeOffset.FromUnixTimeMilliseconds(configuration.TripStart).LocalDateTime:g}"
                : $"· last trip ended {DateTimeOffset.FromUnixTimeMilliseconds(configuration.TripEnd).LocalDateTime:g}");
        }

        foreach (var error in result.Errors)
            ImGui.TextColored(WarnText, error);
    }

    private void DrawTaxes()
    {
        var buyerTax = configuration.BuyerTaxPercent;
        ImGui.SetNextItemWidth(100);
        if (ImGui.InputFloat("Buyer's tax %", ref buyerTax, 0.5f, 1f, "%.1f"))
        {
            configuration.BuyerTaxPercent = Math.Clamp(buyerTax, 0f, 10f);
            configuration.Save();
        }
        ImGui.TextColored(DimText, "0% only when the retainer you buy from is in the same city as the board you use.");

        var live = configuration.UseLiveSellerTax;
        if (ImGui.Checkbox("Use the live seller's tax for my retainer's city", ref live))
        {
            configuration.UseLiveSellerTax = live;
            configuration.Save();
        }

        if (configuration.UseLiveSellerTax)
        {
            ImGui.SetNextItemWidth(200);
            if (ImGui.BeginCombo("Retainer city", configuration.RetainerCity))
            {
                foreach (var city in Cities)
                {
                    var rate = plugin.Market.TaxRates is { } rates && rates.TryGetValue(city, out var r) ? $"  ({r:0}%)" : string.Empty;
                    if (ImGui.Selectable($"{city}{rate}", city == configuration.RetainerCity))
                    {
                        configuration.RetainerCity = city;
                        configuration.Save();
                    }
                }

                ImGui.EndCombo();
            }

            if (plugin.Market.TaxRates == null)
                ImGui.TextColored(DimText, "Live rates not loaded yet; using the manual rate below.");
        }

        var sellerTax = configuration.SellerTaxPercent;
        ImGui.SetNextItemWidth(100);
        if (ImGui.InputFloat(configuration.UseLiveSellerTax ? "Seller's tax % (fallback)" : "Seller's tax %", ref sellerTax, 0.5f, 1f, "%.1f"))
        {
            configuration.SellerTaxPercent = Math.Clamp(sellerTax, 0f, 10f);
            configuration.Save();
        }
    }

    private void DrawPrices()
    {
        var world = configuration.SellWorldOverride;
        ImGui.SetNextItemWidth(200);
        if (ImGui.InputTextWithHint("Sell world", "home world", ref world, 32))
        {
            configuration.SellWorldOverride = world;
            configuration.Save();
        }

        ImGui.SetNextItemWidth(320);
        if (ImGui.BeginCombo("Sell price based on", PriceStats.BasisLabels[(int)configuration.Basis]))
        {
            foreach (var basis in Enum.GetValues<SellBasis>())
            {
                if (ImGui.Selectable(PriceStats.BasisLabels[(int)basis], basis == configuration.Basis))
                {
                    configuration.Basis = basis;
                    configuration.Save();
                }
            }

            ImGui.EndCombo();
        }

        var k = configuration.OutlierK;
        ImGui.SetNextItemWidth(100);
        if (ImGui.InputFloat("Ignore sales above × median", ref k, 0.5f, 1f, "%.1f"))
        {
            configuration.OutlierK = Math.Max(1.5f, k);
            configuration.Save();
        }
        ImGui.TextColored(DimText, "Overpriced (likely RMT) sales are dropped; cheap ones are kept.");

        var warn = configuration.MarginWarnPercent;
        ImGui.SetNextItemWidth(100);
        if (ImGui.InputFloat("Thin margin below %", ref warn, 1f, 5f, "%.0f"))
        {
            configuration.MarginWarnPercent = Math.Max(0f, warn);
            configuration.Save();
        }

        var refresh = configuration.RefreshSeconds;
        ImGui.SetNextItemWidth(100);
        if (ImGui.InputInt("Refresh prices every (seconds)", ref refresh, 30, 60))
        {
            configuration.RefreshSeconds = Math.Clamp(refresh, 60, 3600);
            configuration.Save();
        }
    }

    private void DrawDetection()
    {
        if (configuration.Role == Role.Seller)
        {
            ImGui.TextColored(DimText, "Sellers don't record purchases; they read them from the sheet.");
            return;
        }

        ImGui.SetNextItemWidth(320);
        if (ImGui.BeginCombo("Track purchases", TrackingLabels[(int)configuration.Tracking]))
        {
            foreach (var mode in Enum.GetValues<TrackingMode>())
            {
                if (ImGui.Selectable(TrackingLabels[(int)mode], mode == configuration.Tracking))
                {
                    configuration.Tracking = mode;
                    configuration.Save();
                }
            }

            ImGui.EndCombo();
        }

        ImGui.TextColored(DimText, "After each purchase a card shows for a few seconds. Items not on your list are only counted if you press Track.");

        ImGui.SetNextItemWidth(260);
        if (ImGui.BeginCombo("Detect purchases by", DetectionLabels[(int)configuration.Detection]))
        {
            foreach (var mode in Enum.GetValues<DetectionMode>())
            {
                if (ImGui.Selectable(DetectionLabels[(int)mode], mode == configuration.Detection))
                {
                    configuration.Detection = mode;
                    configuration.Save();
                }
            }

            ImGui.EndCombo();
        }

        ImGui.TextColored(DimText, "Only purchases made on the market board during a trip are recorded.");

        var trip = plugin.Trip.TripPurchases;
        ImGui.TextColored(GoldText, $"This trip: {trip.Count} purchase(s), {plugin.Trip.Spent:N0} gil");
        foreach (var p in trip.Reverse().Take(8))
        {
            var cost = p.Paid > 0 ? $"paid {p.Paid:N0}" : p.UnitPrice > 0 ? $"@ {p.UnitPrice:N0} each" : "price unknown";
            ImGui.TextColored(DimText, $"{DateTimeOffset.FromUnixTimeMilliseconds(p.At).LocalDateTime:HH:mm} {p.Qty}x {p.Item}{(p.Hq ? " HQ" : string.Empty)} {cost} ({p.Method})");
        }

        if (ImGui.TreeNode("Detection log (for checking it works)"))
        {
            ImGui.TextColored(DimText, "Every game log message while the board is open. Share this if purchases are missed.");
            foreach (var line in plugin.Capture.Log)
                ImGui.TextUnformatted(line);
            if (ImGui.SmallButton("Copy log"))
                ImGui.SetClipboardText(string.Join(Environment.NewLine, plugin.Capture.Log));
            ImGui.TreePop();
        }
    }

    private int saleItem;
    private int saleQty = 1;
    private int saleGil;
    private string historyDump = string.Empty;

    private void DrawSales()
    {
        var trip = plugin.Trip;
        ImGui.TextColored(DimText, "Retainer sales of items on your list count from the trip's start, also after End trip.");
        ImGui.TextColored(GoldText, $"This trip: sold {trip.SoldUnits:N0}, earned {trip.Earned:N0} gil after fees");
        foreach (var s in trip.TripSales.Reverse().Take(8))
            ImGui.TextColored(DimText, $"{DateTimeOffset.FromUnixTimeMilliseconds(s.At).LocalDateTime:HH:mm} {s.Qty}x {s.Item}{(s.Hq ? " HQ" : string.Empty)} for {s.Net:N0} ({s.Method})");

        ImGui.Spacing();
        ImGui.TextUnformatted("Add a sale by hand (sold while offline, or before this was installed):");
        var entries = trip.Entries;
        if (entries.Count == 0)
        {
            ImGui.TextColored(DimText, "Your buy list is empty.");
        }
        else
        {
            saleItem = Math.Clamp(saleItem, 0, entries.Count - 1);
            ImGui.SetNextItemWidth(220);
            if (ImGui.BeginCombo("##saleItem", Label(entries[saleItem])))
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    if (ImGui.Selectable(Label(entries[i]), i == saleItem))
                        saleItem = i;
                }

                ImGui.EndCombo();
            }

            ImGui.SameLine();
            ImGui.SetNextItemWidth(70);
            ImGui.InputInt("qty##saleQty", ref saleQty, 0);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(100);
            ImGui.InputInt("gil after fees##saleGil", ref saleGil, 0);
            ImGui.SameLine();
            if (ImGui.Button("Add sale") && saleQty > 0 && saleGil > 0)
            {
                var e = entries[saleItem];
                if (plugin.Sales.Add(e.ItemId, e.Hq, saleQty, saleGil, "by hand"))
                {
                    saleQty = 1;
                    saleGil = 0;
                }
            }
        }

        ImGui.Spacing();
        if (ImGui.TreeNode("Sale History reader (testing)"))
        {
            ImGui.TextColored(DimText, "Open a retainer's Sale History at a summoning bell, then press Read. Share the result so offline sales can be imported automatically.");
            if (ImGui.SmallButton("Read Sale History"))
            {
                historyDump = plugin.Sales.DumpHistory();
                ImGui.SetClipboardText(historyDump);
            }

            if (historyDump.Length > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(GoldText, "Copied to clipboard.");
                ImGui.TextWrapped(historyDump.Length > 1500 ? historyDump[..1500] + "..." : historyDump);
            }

            ImGui.TreePop();
        }

        var warn = configuration.WarnUndercut;
        if (ImGui.Checkbox("Warn when my listings are undercut", ref warn))
        {
            configuration.WarnUndercut = warn;
            configuration.Save();
        }

        var retainers = plugin.Trip.MyRetainers;
        ImGui.TextColored(DimText, retainers.Count > 0
            ? $"Your retainers: {string.Join(", ", retainers)}"
            : "Your retainers aren't known yet: open a summoning bell once.");

        if (ImGui.SmallButton("Copy detection log"))
            ImGui.SetClipboardText(string.Join(Environment.NewLine, plugin.Capture.Log));
    }

    private static string Label(BuyEntry e) => e.Hq ? $"{e.Name} (HQ)" : e.Name;

    private void DrawDisplay()
    {
        ImGui.SetNextItemWidth(200);
        if (ImGui.BeginCombo("Colour theme", Theme.Labels[(int)configuration.Palette]))
        {
            foreach (var palette in Enum.GetValues<Palette>())
            {
                if (ImGui.Selectable(Theme.Labels[(int)palette], palette == configuration.Palette))
                {
                    configuration.Palette = palette;
                    configuration.Save();
                }
            }

            ImGui.EndCombo();
        }

        ImGui.SameLine();
        ImGui.TextColored(DimText, "Same themes as the scanner.");

        var opacity = configuration.HudOpacity * 100f;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderFloat("HUD background", ref opacity, 30f, 100f, "%.0f%%"))
            configuration.HudOpacity = opacity / 100f;
        if (ImGui.IsItemDeactivatedAfterEdit())
            configuration.Save();

        var hud = configuration.ShowHud;
        if (ImGui.Checkbox("Show trip HUD", ref hud))
        {
            configuration.ShowHud = hud;
            configuration.Save();
        }

        var lockHud = configuration.LockHud;
        if (ImGui.Checkbox("Lock HUD position", ref lockHud))
        {
            configuration.LockHud = lockHud;
            configuration.Save();
        }

        var hide = configuration.HideCompleted;
        if (ImGui.Checkbox("Hide finished items", ref hide))
        {
            configuration.HideCompleted = hide;
            configuration.Save();
        }

        var dtr = configuration.ShowDtrBar;
        if (ImGui.Checkbox("Show progress in Server Info Bar", ref dtr))
        {
            configuration.ShowDtrBar = dtr;
            configuration.Save();
        }
    }
}
