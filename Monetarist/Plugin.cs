using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Monetarist.Windows;

namespace Monetarist;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IDtrBar DtrBar { get; private set; } = null!;
    [PluginService] internal static INotificationManager NotificationManager { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    // Shown in window titles so it's obvious which build is loaded; "dev" marks a locally loaded DLL.
    public static string Version => $"v{typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "?"}{(PluginInterface.IsDev ? " dev" : string.Empty)}";

    private const string CommandName = "/monetarist";
    private static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(30);

    public Configuration Configuration { get; init; }
    public MarketCache Market { get; init; }
    public SheetSync Sheet { get; init; }
    public TripTracker Trip { get; init; }
    public PurchaseCapture Capture { get; init; }
    public SaleCapture Sales { get; init; }
    public BuyListResult BuyList { get; private set; } = new(new(), new());

    public readonly WindowSystem WindowSystem = new("Monetarist");
    private ConfigWindow ConfigWindow { get; init; }
    private HudWindow HudWindow { get; init; }

    private readonly IDtrBarEntry dtrEntry;
    private readonly HashSet<string> queued = new();
    private SheetData? seenSheet;
    private string lastStatus = string.Empty;
    private DateTime lastStatusSent = DateTime.MinValue;
    private readonly HashSet<string> warnedUndercuts = new();
    private long pushedTripStart;
    private long pushedTripEnd;
    private long pushedList;

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        Market = new MarketCache(() => Configuration.RefreshSeconds);
        Sheet = new SheetSync(() => (Configuration.SheetUrl, Configuration.SheetPollSeconds));
        Trip = new TripTracker(Configuration, Market);
        Capture = new PurchaseCapture(this);
        Sales = new SaleCapture(this);
        ApplyBuyList();

        ConfigWindow = new ConfigWindow(this);
        HudWindow = new HudWindow(this);

        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(HudWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Toggle the trip HUD. '/monetarist config' opens settings, '/monetarist start' and '/monetarist end' start and end a trip.",
        });

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;

        dtrEntry = DtrBar.Get("Monetarist");
        dtrEntry.OnClick = _ => ToggleMainUi();

        Framework.Update += OnFrameworkUpdate;

        Log.Information("Monetarist loaded.");
    }

    public void Dispose()
    {
        dtrEntry.Remove();

        Framework.Update -= OnFrameworkUpdate;

        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;

        WindowSystem.RemoveAllWindows();

        ConfigWindow.Dispose();
        HudWindow.Dispose();
        Sales.Dispose();
        Capture.Dispose();
        Sheet.Dispose();
        Market.Dispose();

        CommandManager.RemoveHandler(CommandName);
    }

    public void ApplyBuyList()
    {
        BuyList = Monetarist.BuyList.Parse(Configuration.BuyListText);
        Trip.Entries = BuyList.Entries;
        Capture.ResetCounts();
        Trip.ForceUpdate();
    }

    public void SetBuyList(string text)
    {
        Configuration.BuyListText = text;
        Configuration.BuyListUpdated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Configuration.Save();
        ApplyBuyList();
        Trip.BaselineNewEntries();
        if (Configuration.SheetEnabled)
            Sheet.SetList(text, Configuration.BuyListUpdated, Trip.CharacterName);
    }

    public void StartTrip()
    {
        Configuration.TripStart = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Trip.CaptureBaseline();
        if (Configuration.SheetEnabled)
            Sheet.StartTrip(Configuration.TripStart, Trip.CharacterName);
    }

    public void EndTrip()
    {
        Configuration.TripEnd = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Configuration.Save();
        Trip.ForceUpdate();
        if (Configuration.SheetEnabled)
            Sheet.EndTrip(Configuration.TripEnd, Trip.CharacterName);
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "config":
                ConfigWindow.Toggle();
                break;
            case "start":
                StartTrip();
                break;
            case "end":
                EndTrip();
                break;
            default:
                ToggleMainUi();
                break;
        }
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        HudWindow.IsOpen = Configuration.ShowHud;
        PumpSheet();
        Capture.Update();
        Trip.Update();
        PushStatus();
        WarnUndercuts();
        UpdateDtr();
    }

    private void PumpSheet()
    {
        var changed = false;
        while (Sheet.TryTakeUploaded(out var id))
        {
            var p = Configuration.Purchases.Find(x => x.Id == id);
            if (p != null)
            {
                p.Uploaded = true;
                changed = true;
            }

            var s = Configuration.Sales.Find(x => x.Id == id);
            if (s != null)
            {
                s.Uploaded = true;
                changed = true;
            }

            queued.Remove(id);
        }

        if (!Configuration.SheetEnabled)
        {
            if (changed)
                Configuration.Save();
            return;
        }

        var newUploads = Configuration.Purchases.Where(p => !p.Uploaded && !queued.Contains(p.Id)).ToList();
        if (newUploads.Count > 0)
        {
            newUploads.ForEach(p => queued.Add(p.Id));
            Sheet.Upload(newUploads);
        }

        var newSales = Configuration.Sales.Where(s => !s.Uploaded && !queued.Contains(s.Id)).ToList();
        if (newSales.Count > 0)
        {
            newSales.ForEach(s => queued.Add(s.Id));
            Sheet.UploadSales(newSales);
        }

        var data = Sheet.Data;
        if (data != null && data != seenSheet)
        {
            seenSheet = data;
            Trip.Sheet = data;

            // Whoever presses "Start trip" starts it for both clients.
            if (data.TripStart > Configuration.TripStart)
            {
                Configuration.TripStart = data.TripStart;
                Trip.CaptureBaseline();
                changed = true;
            }

            if (data.TripEnd > Configuration.TripEnd)
            {
                Configuration.TripEnd = data.TripEnd;
                changed = true;
            }

            if (data.ListUpdated > Configuration.BuyListUpdated && data.ListText.Length > 0)
            {
                Configuration.BuyListText = data.ListText;
                Configuration.BuyListUpdated = data.ListUpdated;
                ApplyBuyList();
                Trip.BaselineNewEntries();
                changed = true;
            }

            // A sheet linked mid-trip, or one that missed an update, catches up from this client.
            if (Configuration.TripStart > data.TripStart && pushedTripStart != Configuration.TripStart)
            {
                pushedTripStart = Configuration.TripStart;
                Sheet.StartTrip(Configuration.TripStart, Trip.CharacterName);
            }

            if (Configuration.TripEnd > data.TripEnd && pushedTripEnd != Configuration.TripEnd)
            {
                pushedTripEnd = Configuration.TripEnd;
                Sheet.EndTrip(Configuration.TripEnd, Trip.CharacterName);
            }

            var listAt = Math.Max(1, Configuration.BuyListUpdated);
            if (Configuration.BuyListText.Length > 0 && (listAt > data.ListUpdated || data.ListText.Length == 0) && pushedList != listAt)
            {
                pushedList = listAt;
                Sheet.SetList(Configuration.BuyListText, listAt, Trip.CharacterName);
            }

            Trip.ForceUpdate();
        }

        if (changed)
            Configuration.Save();
    }

    // One card per item and competing price, so the same undercut doesn't nag twice.
    private void WarnUndercuts()
    {
        if (!Configuration.WarnUndercut || !Trip.Loaded)
            return;

        foreach (var row in Trip.Rows.Where(r => r.UndercutPrice > 0))
        {
            var id = $"{row.Entry.Key}:{row.UndercutPrice}:{row.MyPrice}";
            if (!warnedUndercuts.Add(id))
                continue;

            NotificationManager.AddNotification(new Notification
            {
                Title = "Monetarist · undercut",
                Content = $"{(row.Entry.Hq ? $"{row.Entry.Name} (HQ)" : row.Entry.Name)}: {row.UndercutBy} lists at {row.UndercutPrice:N0}, yours is {row.MyPrice:N0} on {Trip.SellWorld}.",
                Type = NotificationType.Warning,
                InitialDuration = TimeSpan.FromSeconds(12),
            });
        }
    }

    // The seller (or a solo player) reports each item's state so the buyer and the dashboard can see it.
    private void PushStatus()
    {
        if (!Configuration.SheetEnabled || Configuration.Role == Role.Buyer || !Trip.Loaded || Trip.Rows.Count == 0)
            return;
        if (DateTime.UtcNow - lastStatusSent < StatusInterval)
            return;

        var items = Trip.Rows.Select(r => new ItemReport(
            r.Entry.Key,
            r.Entry.Hq ? $"{r.Entry.Name} (HQ)" : r.Entry.Name,
            r.Entry.Quantity,
            r.Bought,
            // Arrived and not sold yet; the dashboard adds its own sales back.
            Math.Max(0, r.Have - r.Sold),
            r.AvgCost,
            r.SellPrice,
            r.SellPrice > 0 ? r.Profit : 0)).ToList();
        var signature = string.Join('|', items.Select(i => $"{i.Key}={i.Want},{i.Bought},{i.Have},{Math.Round(i.AvgPaid)},{Math.Round(i.Sell)}"));
        if (signature == lastStatus)
            return;

        lastStatus = signature;
        lastStatusSent = DateTime.UtcNow;
        Sheet.SetStatus(Trip.CharacterName, Trip.HomeWorld, items);
    }

    private void UpdateDtr()
    {
        if (Configuration.ShowDtrBar && Trip.Loaded && Trip.Rows.Count > 0)
        {
            dtrEntry.Shown = true;
            dtrEntry.Text = $"Monetarist {Trip.ItemsDone}/{Trip.Rows.Count}";
            dtrEntry.Tooltip = Trip.IsSeller
                ? $"Buyer has spent {Trip.Spent:N0} gil\nStill to receive: {Trip.Incoming}\nSlots needed: {Trip.SlotsNeeded} of {Trip.FreeSlots} free"
                : $"Spent this trip: {Trip.Spent:N0} gil\nLeft to buy: up to {Trip.CostLeft:N0} gil\nGil on hand: {Trip.Gil:N0}\nSlots needed: {Trip.SlotsNeeded} of {Trip.FreeSlots} free";
        }
        else
        {
            dtrEntry.Shown = false;
        }
    }

    public void ToggleConfigUi() => ConfigWindow.Toggle();

    public void ToggleMainUi()
    {
        Configuration.ShowHud = !Configuration.ShowHud;
        Configuration.Save();
    }
}
