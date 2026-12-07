using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Dalamud.Game.Chat;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace Monetarist;

// Watches this client's retainer sales. While online the game posts one log message per sale;
// sales made while offline only show up in each retainer's Sale History window.
public sealed class SaleCapture : IDisposable
{
    // "The {qty} {item} you put up for sale in the {town} markets have sold for {gil} gil (after fees)."
    // lnum1 = town, lnum2 = item (+1,000,000 for HQ), lnum3 = quantity, lnum5 = gil after fees. 748 is the single-item form.
    private const uint SoldMany = 745;
    private const uint SoldOne = 748;

    // "Gil earned from market sales has been entrusted to your retainer." Shown after sales made while away.
    private const uint SoldWhileAway = 4578;

    private const uint HqOffset = 1_000_000;
    private const string HistoryAddon = "RetainerHistory";

    private readonly Plugin plugin;

    public SaleCapture(Plugin plugin)
    {
        this.plugin = plugin;
        Plugin.ChatGui.LogMessage += OnLogMessage;
    }

    // True once the game says sales happened while this client was offline; the HUD asks you to check Sale History.
    public bool SoldAway { get; set; }

    private Configuration Configuration => plugin.Configuration;

    private void OnLogMessage(ILogMessage message)
    {
        var id = message.LogMessageId;
        if (id == SoldWhileAway)
        {
            SoldAway = true;
            plugin.Capture.Note($"sale #{id}: sales happened while you were away");
            return;
        }

        if (id != SoldMany && id != SoldOne)
            return;

        var ints = new List<int>();
        for (var i = 0; i < message.ParameterCount; i++)
        {
            if (message.TryGetIntParameter(i, out var v))
                ints.Add(v);
        }

        plugin.Capture.Note($"sale #{id} [{string.Join(", ", ints)}]");
        if (ints.Count < 3)
            return;

        var rawItem = (uint)ints[1];
        var hq = rawItem > HqOffset;
        var itemId = hq ? rawItem - HqOffset : rawItem;
        var qty = id == SoldOne ? 1 : Math.Max(1, ints[2]);
        var net = ints.Count >= 5 ? ints[4] : ints[^1];
        Add(itemId, hq, qty, net, "chat");
    }

    // Counts a sale toward the trip when the item is on the list. Returns false (and logs why) otherwise.
    public bool Add(uint itemId, bool hq, int qty, long net, string method)
    {
        var name = Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.Name.ExtractText() ?? $"Item #{itemId}";
        var label = $"{qty}x {name}{(hq ? " HQ" : string.Empty)} for {net:N0}";
        if (Configuration.TripStart <= 0)
        {
            plugin.Capture.Note($"  {label}: no trip yet, not counted");
            return false;
        }

        var key = $"{itemId}:{(hq ? "HQ" : "NQ")}";
        if (!plugin.Trip.Entries.Any(e => e.Key == key))
        {
            plugin.Capture.Note($"  {label}: not on your list, not counted");
            return false;
        }

        Configuration.Sales.Add(new Sale
        {
            At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Seller = plugin.Trip.CharacterName,
            ItemId = itemId,
            Item = name,
            Hq = hq,
            Qty = qty,
            Net = net,
            Method = method,
        });
        if (Configuration.Sales.Count > 2000)
            Configuration.Sales.RemoveRange(0, Configuration.Sales.Count - 2000);
        Configuration.Save();
        plugin.Trip.ForceUpdate();
        plugin.Capture.Note($"  {method}: sold {label}");
        return true;
    }

    // Reads the open Sale History window and returns what's in it, so its layout can be learned for importing.
    public unsafe string DumpHistory()
    {
        var sb = new StringBuilder();
        var stage = AtkStage.Instance();
        if (stage != null)
        {
            var loaded = stage->RaptureAtkUnitManager->AtkUnitManager.AllLoadedUnitsList;
            var names = new List<string>();
            for (var i = 0; i < loaded.Count; i++)
            {
                var unit = loaded.Entries[i].Value;
                if (unit != null && unit->IsVisible)
                    names.Add(unit->NameString);
            }

            sb.AppendLine($"Open windows: {string.Join(", ", names)}");
        }

        var ptr = Plugin.GameGui.GetAddonByName(HistoryAddon);
        if (ptr.IsNull)
        {
            sb.AppendLine($"{HistoryAddon} isn't open. Open a retainer's Sale History at a summoning bell first.");
            return sb.ToString();
        }

        var addon = (AtkUnitBase*)ptr.Address;
        sb.AppendLine($"{HistoryAddon}: {addon->AtkValuesCount} values");
        for (var i = 0; i < addon->AtkValuesCount; i++)
        {
            var v = addon->AtkValues[i];
            var text = v.Type switch
            {
                AtkValueType.Int => v.Int.ToString(),
                AtkValueType.UInt => v.UInt.ToString(),
                AtkValueType.Bool => v.Byte.ToString(),
                AtkValueType.String or AtkValueType.ManagedString or AtkValueType.String8 => v.String.ToString(),
                _ => string.Empty,
            };
            sb.AppendLine($"  [{i}] {v.Type} {text}");
        }

        sb.AppendLine("Text:");
        DumpNodes(&addon->UldManager, sb, 1);
        return sb.ToString();
    }

    private static unsafe void DumpNodes(AtkUldManager* manager, StringBuilder sb, int depth)
    {
        if (depth > 6)
            return;

        for (var i = 0; i < manager->NodeListCount; i++)
        {
            var node = manager->NodeList[i];
            if (node == null)
                continue;

            if (node->Type == NodeType.Text)
            {
                var text = ((AtkTextNode*)node)->NodeText.ToString();
                if (text.Length > 0)
                    sb.AppendLine($"{new string(' ', depth * 2)}{node->NodeId}: {text}");
            }
            else if ((int)node->Type >= 1000)
            {
                var component = ((AtkComponentNode*)node)->Component;
                if (component != null)
                    DumpNodes(&component->UldManager, sb, depth + 1);
            }
        }
    }

    public void Dispose() => Plugin.ChatGui.LogMessage -= OnLogMessage;
}
