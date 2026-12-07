using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Lumina.Excel.Sheets;

namespace Monetarist;

public sealed record BuyLeg(string World, int Quantity);

public sealed record BuyEntry(uint ItemId, string Name, bool Hq, int MaxPrice, int Quantity, int StackSize, IReadOnlyList<BuyLeg> Legs)
{
    public string Key => $"{ItemId}:{(Hq ? "HQ" : "NQ")}";

    public bool BuyOn(string world) => Legs.Any(l => l.World.Equals(world, StringComparison.OrdinalIgnoreCase));
}

public sealed record BuyListResult(List<BuyEntry> Entries, List<string> Errors);

public static partial class BuyList
{
    public const string FormatHelp =
        "Paste the scanner's shopping list (its \"Copy list\" button) as-is, or one item per line:\n" +
        "name, max price, quantity[, HQ]. Separate with commas, tabs, | or ;. Prices take k/m (12k, 1.5m)\n" +
        "but no thousands separators. Lines starting with # are ignored. An item ID works in place of the name.";

    private const char HqGlyph = '';

    [GeneratedRegex(@"^(?<name>.+?)\s*[,\t|;]\s*(?<price>\d+(?:\.\d+)?[km]?)\s*[,\t|;]\s*(?<qty>\d+)\s*(?:[,\t|;]\s*(?<q>hq|nq))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex LinePattern();

    // The scanner's "Copy list" text: a "World (12,345 gil)" heading, then indented
    // "Name NQ ×12 (2 listings) @ 1,234–1,500" lines. Numbers follow the browser's locale.
    [GeneratedRegex(@"^\s+(?<name>.+?) (?<q>NQ|HQ) ×(?<qty>\d+)(?: \(\d+ listings\))? @ (?<lo>\d[^–]*?)(?:–(?<hi>\d.*?))?\s*$")]
    private static partial Regex ScannerItem();

    [GeneratedRegex(@"^(?<world>\S.*?) \([^)]* gil\)\s*$")]
    private static partial Regex ScannerWorld();

    [GeneratedRegex(@"^Item #(?<id>\d+)$")]
    private static partial Regex UnnamedItem();

    [GeneratedRegex(@",\s*\d{1,3}$")]
    private static partial Regex ThousandsSeparator();

    private static Dictionary<string, Item>? byName;
    private static Dictionary<uint, Item>? byId;

    private sealed class Draft
    {
        public required Item Item;
        public required bool Hq;
        public int MaxPrice;
        public int Quantity;
        public readonly List<BuyLeg> Legs = new();
    }

    public static BuyListResult Parse(string text)
    {
        EnsureIndex();
        var drafts = new List<Draft>();
        var byKey = new Dictionary<string, Draft>();
        var errors = new List<string>();
        var world = string.Empty;

        var lines = text.Replace("\r", string.Empty).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var raw = lines[i];
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("Gil flip shopping list") || line.StartsWith("Total:"))
                continue;

            var scanner = ScannerItem().Match(raw);
            if (scanner.Success)
            {
                var name = scanner.Groups["name"].Value.Trim();
                var hq = scanner.Groups["q"].Value == "HQ";
                var qty = int.Parse(scanner.Groups["qty"].Value, CultureInfo.InvariantCulture);
                var price = LocaleInt(scanner.Groups[scanner.Groups["hi"].Success ? "hi" : "lo"].Value);
                if (Resolve(i, name, hq, errors) is not { } item)
                    continue;

                var key = Key(item, hq);
                if (!byKey.TryGetValue(key, out var draft))
                {
                    draft = new Draft { Item = item, Hq = hq };
                    byKey[key] = draft;
                    drafts.Add(draft);
                }

                draft.Quantity += qty;
                draft.MaxPrice = Math.Max(draft.MaxPrice, price);
                if (world.Length > 0 && world != "Unknown world")
                    draft.Legs.Add(new BuyLeg(world, qty));
                continue;
            }

            var heading = ScannerWorld().Match(line);
            if (heading.Success)
            {
                world = heading.Groups["world"].Value;
                continue;
            }

            var match = LinePattern().Match(line);
            if (!match.Success)
            {
                errors.Add($"Line {i + 1}: expected \"name, max price, quantity\"");
                continue;
            }

            var plainName = match.Groups["name"].Value.Trim();
            var plainHq = match.Groups["q"].Value.Equals("hq", StringComparison.OrdinalIgnoreCase);
            if (plainName.EndsWith(HqGlyph))
            {
                plainHq = true;
                plainName = plainName.TrimEnd(HqGlyph).Trim();
            }
            else if (plainName.EndsWith(" HQ", StringComparison.OrdinalIgnoreCase) && !byName!.ContainsKey(plainName))
            {
                plainHq = true;
                plainName = plainName[..^3].Trim();
            }

            if (Resolve(i, plainName, plainHq, errors) is not { } plainItem)
                continue;

            var plainKey = Key(plainItem, plainHq);
            if (byKey.ContainsKey(plainKey))
            {
                errors.Add($"Line {i + 1}: {plainItem.Name.ExtractText()} ({(plainHq ? "HQ" : "NQ")}) is already on the list");
                continue;
            }

            var plain = new Draft
            {
                Item = plainItem,
                Hq = plainHq,
                MaxPrice = ParsePrice(match.Groups["price"].Value),
                Quantity = int.Parse(match.Groups["qty"].Value, CultureInfo.InvariantCulture),
            };
            byKey[plainKey] = plain;
            drafts.Add(plain);
        }

        var entries = drafts.Select(d => new BuyEntry(
            d.Item.RowId,
            d.Item.Name.ExtractText(),
            d.Hq && d.Item.CanBeHq,
            d.MaxPrice,
            d.Quantity,
            (int)Math.Max(1, d.Item.StackSize),
            d.Legs)).ToList();

        return new BuyListResult(entries, errors);
    }

    // Returns null (and records why) when the line can't be bought; downgrades impossible HQ to NQ.
    private static Item? Resolve(int index, string name, bool hq, List<string> errors)
    {
        if (!TryResolve(name, out var item))
        {
            var hint = ThousandsSeparator().IsMatch(name) ? " (write prices as 12000 or 12k, without commas)" : string.Empty;
            errors.Add($"Line {index + 1}: no item called \"{name}\"{hint}");
            return null;
        }

        var itemName = item.Name.ExtractText();
        if (item.ItemSearchCategory.RowId == 0)
        {
            errors.Add($"Line {index + 1}: {itemName} can't be sold on the market board");
            return null;
        }

        if (hq && !item.CanBeHq)
            errors.Add($"Line {index + 1}: {itemName} has no HQ version, so it's tracked as NQ");

        return item;
    }

    private static string Key(Item item, bool hq) => $"{item.RowId}:{(hq && item.CanBeHq ? "HQ" : "NQ")}";

    private static int LocaleInt(string raw)
    {
        var digits = new string(raw.Where(char.IsAsciiDigit).ToArray());
        return digits.Length == 0 ? 0 : (int)Math.Min(int.MaxValue, long.Parse(digits[..Math.Min(digits.Length, 10)], CultureInfo.InvariantCulture));
    }

    private static int ParsePrice(string raw)
    {
        var multiplier = 1d;
        var last = char.ToLowerInvariant(raw[^1]);
        if (last == 'k')
            multiplier = 1_000;
        else if (last == 'm')
            multiplier = 1_000_000;
        if (multiplier > 1)
            raw = raw[..^1];

        return (int)Math.Min(int.MaxValue, Math.Round(double.Parse(raw, CultureInfo.InvariantCulture) * multiplier));
    }

    private static bool TryResolve(string name, out Item item)
    {
        var unnamed = UnnamedItem().Match(name);
        if (unnamed.Success)
            name = unnamed.Groups["id"].Value;
        if (uint.TryParse(name, out var id) && byId!.TryGetValue(id, out item))
            return true;
        return byName!.TryGetValue(name, out item);
    }

    private static void EnsureIndex()
    {
        if (byName != null)
            return;

        var names = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        var ids = new Dictionary<uint, Item>();
        foreach (var item in Plugin.DataManager.GetExcelSheet<Item>())
        {
            var name = item.Name.ExtractText();
            if (name.Length == 0)
                continue;

            ids[item.RowId] = item;
            // Several rows can share a name; the marketable one is the one you mean.
            if (!names.TryGetValue(name, out var existing) || (existing.ItemSearchCategory.RowId == 0 && item.ItemSearchCategory.RowId != 0))
                names[name] = item;
        }

        byId = ids;
        byName = names;
    }
}
