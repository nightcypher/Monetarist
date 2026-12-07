using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;

namespace Monetarist.Windows;

public class HudWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private readonly Configuration configuration;

    private static Vector4 GoldText => Theme.C.Gold;
    private static Vector4 DimText => Theme.C.Mute;
    private static Vector4 GoodText => Theme.C.Good;
    private static Vector4 ThinText => Theme.C.Gold;
    private static Vector4 GoneText => Theme.C.Bad;
    private static Vector4 DoneText => Theme.Fade(Theme.C.Good, 0.6f);

    private IDisposable? theme;

    public HudWindow(Plugin plugin)
        : base("Monetarist###MonetaristHud", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoCollapse)
    {
        this.plugin = plugin;
        configuration = plugin.Configuration;
    }

    public void Dispose() { }

    public override void PreDraw()
    {
        WindowName = $"Monetarist {Plugin.Version} · {configuration.Role}###MonetaristHud";
        if (configuration.LockHud)
            Flags |= ImGuiWindowFlags.NoMove;
        else
            Flags &= ~ImGuiWindowFlags.NoMove;
        theme = Theme.Push(configuration.Palette, configuration.HudOpacity);
    }

    public override void PostDraw()
    {
        theme?.Dispose();
        theme = null;
    }

    public override void OnClose()
    {
        configuration.ShowHud = false;
        configuration.Save();
    }

    public override void Draw()
    {
        var trip = plugin.Trip;
        if (!trip.Loaded)
        {
            ImGui.TextColored(DimText, "Waiting for your character to load...");
            return;
        }

        DrawHeader(trip);
        ImGui.Separator();

        if (trip.Rows.Count == 0)
        {
            ImGui.TextColored(DimText, "Your buy list is empty.");
            if (ImGui.Button("Open settings"))
                plugin.ToggleConfigUi();
            return;
        }

        DrawTable(trip);
        DrawFooter(trip);
    }

    private void DrawHeader(TripTracker trip)
    {
        if (!trip.IsSeller)
        {
            var recording = configuration.TripActive && configuration.Tracking != TrackingMode.Off;
            Theme.Icon(FontAwesomeIcon.Gem, recording ? Theme.C.Accent : DimText);
            ImGui.TextColored(recording ? GoodText : DimText, recording
                ? configuration.Tracking == TrackingMode.Ask ? "Recording (asks each time)" : "Recording purchases"
                : !configuration.TripActive ? "Not recording: no trip running" : "Not recording: tracking is off");
            var waiting = plugin.Capture.Waiting;
            if (waiting > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(GoldText, $"· {waiting} waiting on a card");
            }
        }

        ImGui.TextColored(trip.Visiting ? GoldText : DimText, trip.Visiting ? $"Visiting {trip.CurrentWorld}" : $"On {trip.CurrentWorld}");
        ImGui.SameLine();
        ImGui.TextColored(DimText, $"· home {trip.HomeWorld} · selling on {trip.SellWorld}");

        if (trip.IsSeller)
        {
            ImGui.TextUnformatted($"Buyer spent {trip.Spent:N0}");
            ImGui.SameLine();
            ImGui.TextColored(trip.Incoming > 0 ? GoldText : DimText, $"· {trip.Incoming} still to receive");
        }
        else
        {
            ImGui.TextUnformatted($"Gil {trip.Gil:N0}");
            ImGui.SameLine();
            ImGui.TextColored(DimText, $"· spent {trip.Spent:N0} ·");
            ImGui.SameLine();
            ImGui.TextColored(trip.CostLeft > trip.Gil ? GoneText : GoodText, $"left to buy up to {trip.CostLeft:N0}");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Remaining quantity × max price, with buyer's tax. You'll usually pay less.");
        }

        ImGui.TextColored(trip.SlotsNeeded > trip.FreeSlots ? GoneText : DimText, $"Slots {trip.FreeSlots} free · {trip.SlotsNeeded} needed");
        ImGui.SameLine();
        ImGui.TextColored(DimText, $"· {trip.ItemsDone}/{trip.Rows.Count} done");

        if (trip.SoldUnits > 0)
        {
            Theme.Icon(FontAwesomeIcon.Coins, GoldText);
            ImGui.TextUnformatted($"Sold {trip.SoldUnits:N0} · earned {trip.Earned:N0} ·");
            ImGui.SameLine();
            ImGui.TextColored(trip.RealProfit >= 0 ? GoodText : GoneText, $"profit {trip.RealProfit:+#,0;-#,0;0}");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Gil received from sales (after market fees) minus what those units cost you.");
        }

        if (trip.UndercutCount > 0)
        {
            Theme.Icon(FontAwesomeIcon.ExclamationTriangle, GoneText);
            ImGui.TextColored(GoneText, $"Undercut on {trip.UndercutCount} item(s) on {trip.SellWorld}");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Someone lists below your cheapest retainer listing. Prices come from Universalis, so they're as fresh as the last time anyone viewed the item.");
        }

        if (!trip.IsSeller)
        {
            var here = trip.Rows.Count(r => r.Remaining > 0 && r.Entry.BuyOn(trip.CurrentWorld));
            if (here > 0)
                ImGui.TextColored(GoldText, $"{here} item(s) to buy on {trip.CurrentWorld}");
        }
    }

    private void DrawTable(TripTracker trip)
    {
        var seller = trip.IsSeller;
        var selling = trip.SoldUnits > 0;
        var listing = trip.Rows.Any(r => r.MyPrice > 0);
        const ImGuiTableFlags flags = ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV;
        if (!ImGui.BeginTable("##MonetaristRows", 8 + (seller ? 1 : 0) + (selling ? 1 : 0) + (listing ? 1 : 0), flags))
            return;

        ImGui.TableSetupColumn("Item");
        ImGui.TableSetupColumn("Buy on");
        ImGui.TableSetupColumn("Bought");
        if (seller)
            ImGui.TableSetupColumn("Received");
        ImGui.TableSetupColumn("Max");
        ImGui.TableSetupColumn("Paid");
        ImGui.TableSetupColumn(trip.SellWorld);
        ImGui.TableSetupColumn("Profit/u");
        ImGui.TableSetupColumn("Margin");
        if (selling)
            ImGui.TableSetupColumn("Sold");
        if (listing)
            ImGui.TableSetupColumn("Listed");
        ImGui.TableHeadersRow();

        foreach (var row in trip.Rows)
        {
            if (configuration.HideCompleted && row.State == RowState.Done)
                continue;

            var color = row.State switch
            {
                RowState.Good => GoodText,
                RowState.Thin => ThinText,
                RowState.Gone => GoneText,
                RowState.Done => DoneText,
                _ => DimText,
            };

            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            var name = row.Entry.Hq ? $"{row.Entry.Name} (HQ)" : row.Entry.Name;
            ImGui.TextColored(color, row.State == RowState.Done ? $"{name} (done)" : name);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(RowTooltip(row));

            ImGui.TableNextColumn();
            DrawLegs(trip, row);

            ImGui.TableNextColumn();
            // Bought, not bag count: items already traded or listed on a retainer still count.
            ImGui.TextColored(color, $"{row.Bought}/{row.Entry.Quantity}");

            if (seller)
            {
                ImGui.TableNextColumn();
                ImGui.TextColored(row.Have < row.Bought ? GoldText : color, $"{row.Have}");
            }

            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{row.Entry.MaxPrice:N0}");

            ImGui.TableNextColumn();
            if (row.AvgCost > 0)
                ImGui.TextColored(row.AvgCost > PriceStats.CostEach(row.Entry.MaxPrice, configuration.BuyerTaxPercent) + 0.5 ? ThinText : DimText, $"{row.AvgCost:N0}");
            else
                ImGui.TextColored(DimText, "-");

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.SellPrice > 0 ? $"{row.SellPrice:N0}" : "-");

            ImGui.TableNextColumn();
            ImGui.TextColored(color, row.SellPrice > 0 ? $"{row.Profit:+#,0;-#,0;0}{(row.ProfitFromActual ? string.Empty : "*")}" : "-");

            ImGui.TableNextColumn();
            ImGui.TextColored(color, row.SellPrice > 0 ? $"{row.MarginPercent:0}%" : "-");

            if (selling)
            {
                ImGui.TableNextColumn();
                if (row.Sold > 0)
                {
                    ImGui.TextColored(row.Sold >= row.Bought && row.Bought > 0 ? GoodText : GoldText, $"{row.Sold}/{row.Bought}");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"Earned {row.Earned:N0} gil after fees, {row.Earned / (double)row.Sold:N0} each.");
                }
                else
                {
                    ImGui.TextColored(DimText, "-");
                }
            }

            if (listing)
            {
                ImGui.TableNextColumn();
                DrawListed(row);
            }
        }

        ImGui.EndTable();
        ImGui.TextColored(DimText, "Profit is per unit after both taxes, from the average paid; * = at your max price (nothing bought yet).");
    }

    private static void DrawListed(TripRow row)
    {
        if (row.MyPrice <= 0)
        {
            ImGui.TextColored(DimText, "-");
            return;
        }

        var age = row.ListingsUploaded > DateTime.MinValue ? $" Listings as of {Ago(row.ListingsUploaded)}." : string.Empty;
        if (row.UndercutPrice > 0)
        {
            ImGui.TextColored(GoneText, $"{row.MyPrice:N0} > {row.UndercutPrice:N0}");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Undercut: {row.UndercutBy} lists at {row.UndercutPrice:N0}, your cheapest is {row.MyPrice:N0}.{age}");
        }
        else
        {
            ImGui.TextColored(GoodText, $"{row.MyPrice:N0}");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Your listing is the cheapest.{age}");
        }
    }

    private static void DrawLegs(TripTracker trip, TripRow row)
    {
        var legs = row.Entry.Legs;
        if (legs.Count == 0)
        {
            ImGui.TextColored(DimText, "-");
            return;
        }

        var here = row.Remaining > 0 && row.Entry.BuyOn(trip.CurrentWorld);
        var first = here ? trip.CurrentWorld : legs[0].World;
        var more = legs.Count > 1 ? $" +{legs.Count - 1}" : string.Empty;
        ImGui.TextColored(here ? GoldText : Theme.C.Buy, $"{first}{more}");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(string.Join(Environment.NewLine, legs.Select(l => $"{l.World}: {l.Quantity}")));
    }

    private string RowTooltip(TripRow row)
    {
        var state = row.State switch
        {
            RowState.Gone => "Margin gone: this loses gil after taxes.",
            RowState.Thin => $"Thin margin: under {configuration.MarginWarnPercent:0}%.",
            RowState.NoData => "No sell-world price yet.",
            RowState.Done => "All done.",
            _ => "Profitable.",
        };
        var odd = row.OddSales > 0 ? $"\n{row.OddSales} odd sale(s) ignored in the median." : string.Empty;
        return $"{state}\nStack size {row.Entry.StackSize}. Still to buy: {row.Remaining}.{odd}";
    }

    private void DrawFooter(TripTracker trip)
    {
        var market = plugin.Market;
        ImGui.TextColored(DimText, $"Tax: buy {configuration.BuyerTaxPercent:0.#}%, sell {trip.SellerTaxPercent:0.#}%{(trip.SellerTaxIsLive ? $" ({configuration.RetainerCity})" : string.Empty)}");

        if (market.LastError != null)
            ImGui.TextColored(GoneText, $"Universalis: {market.LastError}");
        else if (market.World == trip.SellWorld && market.LastFetch > DateTime.MinValue)
            ImGui.TextColored(DimText, $"Prices updated {Ago(market.LastFetch)}");
        else
            ImGui.TextColored(DimText, "Fetching prices...");

        if (configuration.SheetEnabled)
        {
            var sheet = plugin.Sheet;
            if (sheet.LastError != null)
                ImGui.TextColored(GoneText, $"Sheet: {sheet.LastError}");
            else if (sheet.Data is { } data)
                ImGui.TextColored(DimText, $"Sheet synced {Ago(data.Fetched)}{(sheet.Pending > 0 ? $" · {sheet.Pending} waiting to send" : string.Empty)}");
            else
                ImGui.TextColored(DimText, "Connecting to the sheet...");
        }

        if (configuration.TripActive)
        {
            if (ImGui.SmallButton("End trip"))
                plugin.EndTrip();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Stop recording purchases. The totals stay until you start the next trip.");
        }
        else
        {
            if (ImGui.SmallButton("Start trip"))
                plugin.StartTrip();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(configuration.SheetEnabled
                    ? "Start a new trip for both clients: counts and spending start from zero."
                    : "Count from zero: items already in your bags won't count as bought.");
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("Refresh"))
        {
            market.RefreshNow();
            plugin.Sheet.RefreshNow();
        }

        ImGui.SameLine();
        if (ImGui.SmallButton("Settings"))
            plugin.ToggleConfigUi();
    }

    private static string Ago(DateTime utc)
    {
        var age = DateTime.UtcNow - utc;
        return age.TotalMinutes < 1 ? "just now" : $"{age.TotalMinutes:0} min ago";
    }
}
