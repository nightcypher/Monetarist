using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Monetarist;

public sealed record SheetStatus(string Key, string Item, string Character, int Have, long Updated);

public sealed record SheetData(
    IReadOnlyList<Purchase> Purchases,
    IReadOnlyList<Sale> Sales,
    IReadOnlyList<SheetStatus> Status,
    long TripStart,
    long TripEnd,
    string ListText,
    long ListUpdated,
    string SellWorld,
    DateTime Fetched);

public sealed record ItemReport(string Key, string Item, int Want, int Bought, int Have, double AvgPaid, double Sell, double ProfitEach);

// Talks to the Google Apps Script web app in sheet/Code.gs. Runs off the framework thread;
// the main thread reads Data and drains Uploaded.
public sealed class SheetSync : IDisposable
{
    private static readonly TimeSpan PostGap = TimeSpan.FromSeconds(2);

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly CancellationTokenSource cts = new();
    private readonly SemaphoreSlim wake = new(0);
    private readonly ConcurrentQueue<JsonObject> outbox = new();
    private readonly ConcurrentQueue<string> uploaded = new();
    private readonly Func<(string Link, int PollSeconds)> settings;
    private readonly Task loop;

    private volatile SheetData? data;
    private volatile string? lastError;
    private DateTime lastPoll = DateTime.MinValue;

    public SheetSync(Func<(string Link, int PollSeconds)> settings)
    {
        this.settings = settings;
        loop = Task.Run(() => RunAsync(cts.Token));
    }

    public SheetData? Data => data;
    public string? LastError => lastError;
    public int Pending => outbox.Count;

    public bool TryTakeUploaded(out string id) => uploaded.TryDequeue(out id!);

    public void Upload(IEnumerable<Purchase> purchases)
    {
        var rows = new JsonArray();
        var ids = new List<string>();
        foreach (var p in purchases)
        {
            rows.Add(new JsonObject
            {
                ["id"] = p.Id,
                ["at"] = p.At,
                ["buyer"] = p.Buyer,
                ["world"] = p.World,
                ["itemId"] = p.ItemId,
                ["item"] = p.Item,
                ["quality"] = p.Hq ? "HQ" : "NQ",
                ["qty"] = p.Qty,
                ["unitPrice"] = p.UnitPrice,
                ["paid"] = p.Paid,
                ["method"] = p.Method,
            });
            ids.Add(p.Id);
        }

        if (ids.Count == 0)
            return;
        Send(new JsonObject { ["action"] = "add", ["rows"] = rows, ["_ids"] = new JsonArray(ids.Select(i => (JsonNode)i!).ToArray()) });
    }

    public void UploadSales(IEnumerable<Sale> sales)
    {
        var rows = new JsonArray();
        var ids = new List<string>();
        foreach (var s in sales)
        {
            rows.Add(new JsonObject
            {
                ["id"] = s.Id,
                ["at"] = s.At,
                ["seller"] = s.Seller,
                ["itemId"] = s.ItemId,
                ["item"] = s.Item,
                ["quality"] = s.Hq ? "HQ" : "NQ",
                ["qty"] = s.Qty,
                ["net"] = s.Net,
                ["method"] = s.Method,
            });
            ids.Add(s.Id);
        }

        if (ids.Count == 0)
            return;
        Send(new JsonObject { ["action"] = "sales", ["rows"] = rows, ["_ids"] = new JsonArray(ids.Select(i => (JsonNode)i!).ToArray()) });
    }

    public void SetStatus(string character, string world, IEnumerable<ItemReport> items)
    {
        var rows = new JsonArray(items.Select(i => (JsonNode)new JsonObject
        {
            ["key"] = i.Key,
            ["item"] = i.Item,
            ["want"] = i.Want,
            ["bought"] = i.Bought,
            ["have"] = i.Have,
            ["avgPaid"] = Math.Round(i.AvgPaid),
            ["sell"] = Math.Round(i.Sell),
            ["profitEach"] = Math.Round(i.ProfitEach),
        }).ToArray());
        Send(new JsonObject { ["action"] = "status", ["character"] = character, ["world"] = world, ["items"] = rows });
    }

    public static bool TryParseLink(string link, out string url, out string key)
    {
        url = key = string.Empty;
        if (!Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return false;

        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2 && kv[0] == "key")
                key = Uri.UnescapeDataString(kv[1]);
        }

        url = uri.GetLeftPart(UriPartial.Path);
        return key.Length > 0;
    }

    public void StartTrip(long at, string by) => Send(new JsonObject { ["action"] = "startTrip", ["at"] = at, ["by"] = by });

    public void EndTrip(long at, string by) => Send(new JsonObject { ["action"] = "endTrip", ["at"] = at, ["by"] = by });

    public void SetList(string text, long at, string by) => Send(new JsonObject { ["action"] = "setList", ["text"] = text, ["at"] = at, ["by"] = by });

    public void RefreshNow()
    {
        lastPoll = DateTime.MinValue;
        wake.Release();
    }

    private void Send(JsonObject body)
    {
        outbox.Enqueue(body);
        wake.Release();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var (link, pollSeconds) = settings();
                var poll = TimeSpan.FromSeconds(Math.Max(30, pollSeconds));
                var due = lastPoll + poll - DateTime.UtcNow;
                if (outbox.IsEmpty && due > TimeSpan.Zero)
                    await wake.WaitAsync(due, ct);

                if (!TryParseLink(settings().Link, out var url, out var key))
                {
                    lastPoll = DateTime.UtcNow;
                    continue;
                }

                var posted = false;
                while (outbox.TryPeek(out var body))
                {
                    var ids = body["_ids"]?.AsArray().Select(n => n!.GetValue<string>()).ToList();
                    var payload = body.DeepClone().AsObject();
                    payload.Remove("_ids");
                    payload["key"] = key;
                    using var doc = await PostAsync(url, payload, ct);
                    outbox.TryDequeue(out _);
                    ids?.ForEach(uploaded.Enqueue);
                    posted = true;
                    await Task.Delay(PostGap, ct);
                }

                if (posted || DateTime.UtcNow - lastPoll >= poll)
                {
                    lastPoll = DateTime.UtcNow;
                    using var doc = await GetAsync($"{url}?action=list&key={Uri.EscapeDataString(key)}", ct);
                    data = Parse(doc.RootElement);
                }

                lastError = null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                lastPoll = DateTime.UtcNow;
                Plugin.Log.Warning(ex, "Sheet sync failed");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    // Apps Script answers POSTs with a redirect to the result; HttpClient follows it as a GET, which is what Google expects.
    private async Task<JsonDocument> PostAsync(string url, JsonObject body, CancellationToken ct)
    {
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "text/plain");
        using var response = await http.PostAsync(url, content, ct);
        return await ReadAsync(response, ct);
    }

    private async Task<JsonDocument> GetAsync(string url, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, ct);
        return await ReadAsync(response, ct);
    }

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(ct);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The sheet link didn't answer. Copy the Game link from the sheet's welcome page again.");
        }

        if (doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False)
        {
            var error = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : "unknown error";
            doc.Dispose();
            throw new InvalidOperationException($"Sheet says: {error}");
        }

        return doc;
    }

    private static SheetData Parse(JsonElement root)
    {
        var purchases = new List<Purchase>();
        if (root.TryGetProperty("purchases", out var rows))
        {
            foreach (var r in rows.EnumerateArray())
            {
                purchases.Add(new Purchase
                {
                    Id = Str(r, "id"),
                    At = (long)Num(r, "at"),
                    Buyer = Str(r, "buyer"),
                    World = Str(r, "world"),
                    ItemId = (uint)Num(r, "itemId"),
                    Item = Str(r, "item"),
                    Hq = Str(r, "quality").Equals("HQ", StringComparison.OrdinalIgnoreCase),
                    Qty = (int)Num(r, "qty"),
                    UnitPrice = Num(r, "unitPrice"),
                    Paid = Num(r, "paid"),
                    Method = Str(r, "method"),
                    Uploaded = true,
                });
            }
        }

        var sales = new List<Sale>();
        if (root.TryGetProperty("sales", out var salesRows))
        {
            foreach (var r in salesRows.EnumerateArray())
            {
                sales.Add(new Sale
                {
                    Id = Str(r, "id"),
                    At = (long)Num(r, "at"),
                    Seller = Str(r, "seller"),
                    ItemId = (uint)Num(r, "itemId"),
                    Item = Str(r, "item"),
                    Hq = Str(r, "quality").Equals("HQ", StringComparison.OrdinalIgnoreCase),
                    Qty = (int)Num(r, "qty"),
                    Net = (long)Num(r, "net"),
                    Method = Str(r, "method"),
                    Uploaded = true,
                });
            }
        }

        var status = new List<SheetStatus>();
        if (root.TryGetProperty("status", out var srows))
        {
            foreach (var r in srows.EnumerateArray())
                status.Add(new SheetStatus(Str(r, "key"), Str(r, "item"), Str(r, "character"), (int)Num(r, "have"), (long)Num(r, "updated")));
        }

        return new SheetData(
            purchases,
            sales,
            status,
            (long)Num(root, "tripStart"),
            (long)Num(root, "tripEnd"),
            Str(root, "listText"),
            (long)Num(root, "listUpdated"),
            Str(root, "sellWorld"),
            DateTime.UtcNow);
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : v.ToString() : string.Empty;

    private static double Num(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v))
            return 0;
        if (v.ValueKind == JsonValueKind.Number)
            return v.GetDouble();
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0;
    }

    public void Dispose()
    {
        cts.Cancel();
        try
        {
            loop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        cts.Dispose();
        http.Dispose();
        wake.Dispose();
    }
}
