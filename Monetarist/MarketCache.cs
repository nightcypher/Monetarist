using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Monetarist;

public sealed record Listing(int Price, int Qty, bool Hq, string Retainer);

// Uploaded is when someone last refreshed this item's listings on Universalis (by viewing it in game).
public sealed record MarketItem(double MinNq, double MinHq, double[] SalesNq, double[] SalesHq, Listing[] Listings, DateTime Uploaded, DateTime Fetched);

// Background Universalis poller. Draw and Framework.Update only ever read the snapshot fields.
public sealed class MarketCache : IDisposable
{
    private const string Api = "https://universalis.app/api/v2";
    private const int HistoryEntries = 60;

    // Enough listings to find your own retainers' among the cheapest ones, for undercut warnings.
    private const int ListingsToRead = 20;
    private const int ChunkSize = 100;
    private static readonly TimeSpan MinGap = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan TaxInterval = TimeSpan.FromHours(1);

    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly CancellationTokenSource cts = new();
    private readonly SemaphoreSlim wake = new(0);
    private readonly Func<int> refreshSeconds;
    private readonly object requestLock = new();
    private readonly Task loop;

    private string? requestedWorld;
    private uint[] requestedIds = Array.Empty<uint>();
    private string? taxWorld;
    private DateTime taxFetched = DateTime.MinValue;

    private volatile IReadOnlyDictionary<uint, MarketItem> items = new Dictionary<uint, MarketItem>();
    private volatile IReadOnlyDictionary<string, double>? taxRates;
    private volatile string? itemsWorld;
    private volatile string? lastError;
    private long lastFetchTicks;

    public MarketCache(Func<int> refreshSeconds)
    {
        this.refreshSeconds = refreshSeconds;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Monetarist/0.0.0.1");
        loop = Task.Run(() => RunAsync(cts.Token));
    }

    public IReadOnlyDictionary<uint, MarketItem> Items => items;
    public IReadOnlyDictionary<string, double>? TaxRates => taxRates;
    public string? World => itemsWorld;
    public string? LastError => lastError;
    public DateTime LastFetch => new(Interlocked.Read(ref lastFetchTicks), DateTimeKind.Utc);

    public void Request(string world, IEnumerable<uint> ids)
    {
        var sorted = ids.Distinct().OrderBy(id => id).ToArray();
        lock (requestLock)
        {
            if (world == requestedWorld && sorted.SequenceEqual(requestedIds))
                return;
            requestedWorld = world;
            requestedIds = sorted;
        }

        wake.Release();
    }

    public void RefreshNow() => wake.Release();

    private async Task RunAsync(CancellationToken ct)
    {
        var lastAttempt = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var interval = TimeSpan.FromSeconds(Math.Max(60, refreshSeconds()));
                var due = lastAttempt + interval - DateTime.UtcNow;
                if (due > TimeSpan.Zero)
                    await wake.WaitAsync(due, ct);

                var gap = lastAttempt + MinGap - DateTime.UtcNow;
                if (gap > TimeSpan.Zero)
                    await Task.Delay(gap, ct);

                // Drain wake-ups that piled up while waiting; this pass covers them.
                while (wake.CurrentCount > 0)
                    await wake.WaitAsync(ct);

                string? world;
                uint[] ids;
                lock (requestLock)
                {
                    world = requestedWorld;
                    ids = requestedIds;
                }

                if (world == null)
                {
                    lastAttempt = DateTime.MinValue;
                    await wake.WaitAsync(ct);
                    continue;
                }

                lastAttempt = DateTime.UtcNow;
                await FetchTaxAsync(world, ct);
                if (ids.Length > 0)
                    await FetchItemsAsync(world, ids, ct);
                lastError = null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                lastError = ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests }
                    ? "Universalis is rate limiting; backing off"
                    : ex.Message;
                Plugin.Log.Warning(ex, "Universalis fetch failed");
            }
        }
    }

    private async Task FetchItemsAsync(string world, uint[] ids, CancellationToken ct)
    {
        var fetched = new Dictionary<uint, MarketItem>();
        var now = DateTime.UtcNow;
        var w = Uri.EscapeDataString(world);

        foreach (var chunk in ids.Chunk(ChunkSize))
        {
            var idList = string.Join(',', chunk);
            using var current = await GetJsonAsync($"{Api}/{w}/{idList}?listings={ListingsToRead}&entries=0", ct);
            using var history = await GetJsonAsync($"{Api}/history/{w}/{idList}?entriesWithin=604800&entriesToReturn={HistoryEntries}", ct);

            var currentById = ByItemId(current.RootElement);
            var historyById = ByItemId(history.RootElement);

            foreach (var id in chunk)
            {
                double minNq = 0, minHq = 0;
                var listings = new List<Listing>();
                var uploaded = DateTime.MinValue;
                if (currentById.TryGetValue(id, out var cur))
                {
                    minNq = Number(cur, "minPriceNQ");
                    minHq = Number(cur, "minPriceHQ");
                    if (Number(cur, "lastUploadTime") is var ms and > 0)
                        uploaded = DateTimeOffset.FromUnixTimeMilliseconds((long)ms).UtcDateTime;
                    if (cur.TryGetProperty("listings", out var rows) && rows.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var l in rows.EnumerateArray())
                        {
                            listings.Add(new Listing(
                                (int)Number(l, "pricePerUnit"),
                                (int)Number(l, "quantity"),
                                l.TryGetProperty("hq", out var lh) && lh.ValueKind == JsonValueKind.True,
                                l.TryGetProperty("retainerName", out var rn) ? rn.GetString() ?? string.Empty : string.Empty));
                        }
                    }
                }

                var nq = new List<double>();
                var hq = new List<double>();
                if (historyById.TryGetValue(id, out var hist) && hist.TryGetProperty("entries", out var entries))
                {
                    foreach (var e in entries.EnumerateArray())
                    {
                        var price = Number(e, "pricePerUnit");
                        if (price <= 0)
                            continue;
                        var isHq = e.TryGetProperty("hq", out var h) && h.ValueKind == JsonValueKind.True;
                        (isHq ? hq : nq).Add(price);
                    }
                }

                fetched[id] = new MarketItem(minNq, minHq, nq.ToArray(), hq.ToArray(), listings.ToArray(), uploaded, now);
            }
        }

        items = fetched;
        itemsWorld = world;
        Interlocked.Exchange(ref lastFetchTicks, now.Ticks);
    }

    private async Task FetchTaxAsync(string world, CancellationToken ct)
    {
        if (world == taxWorld && DateTime.UtcNow - taxFetched < TaxInterval)
            return;

        using var doc = await GetJsonAsync($"{Api}/tax-rates?world={Uri.EscapeDataString(world)}", ct);
        var rates = new Dictionary<string, double>();
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.Number)
                    rates[p.Name] = p.Value.GetDouble();
            }
        }

        taxRates = rates.Count > 0 ? rates : null;
        taxWorld = world;
        taxFetched = DateTime.UtcNow;
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    // Universalis returns a bare item object for one ID and an "items" map for several.
    private static Dictionary<uint, JsonElement> ByItemId(JsonElement root)
    {
        var result = new Dictionary<uint, JsonElement>();
        if (root.TryGetProperty("items", out var map) && map.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in map.EnumerateObject())
            {
                if (uint.TryParse(p.Name, out var id))
                    result[id] = p.Value;
            }
        }
        else if (root.TryGetProperty("itemID", out var single) && single.TryGetUInt32(out var id))
        {
            result[id] = root;
        }

        return result;
    }

    private static double Number(JsonElement e, string name)
    {
        return e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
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
