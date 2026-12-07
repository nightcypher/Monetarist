using System;
using System.Collections.Generic;
using System.Linq;

namespace Monetarist;

public enum SellBasis
{
    Lower,
    Median,
    Cheapest,
    Average,
}

public sealed record SaleStats(double Median, double Average, int Kept, int Dropped);

// Mirrors clean() and calc() in the flip-tracker scanner so both tools quote the same sell price.
public static class PriceStats
{
    public static readonly string[] BasisLabels =
    {
        "Lower of cheapest listing and median sale",
        "Median recent sale",
        "Cheapest current listing",
        "Average recent sale (odd sales removed)",
    };

    // Sales far above the median are usually gil being moved between players (RMT) and are cut at k.
    // Cheap sales are real supply, so the low cut sits k*3 below the median and only removes junk.
    private const double LowFactor = 3;

    public static SaleStats? Clean(IReadOnlyList<double> prices, double k)
    {
        if (prices.Count == 0)
            return null;

        var sorted = prices.OrderBy(p => p).ToArray();
        var m = sorted.Length / 2;
        var median = sorted.Length % 2 == 1 ? sorted[m] : (sorted[m - 1] + sorted[m]) / 2;
        var hi = median * k;
        var lo = median / (k * LowFactor);

        var kept = 0;
        var sum = 0d;
        foreach (var p in prices)
        {
            if (p <= hi && p >= lo)
            {
                kept++;
                sum += p;
            }
        }

        return new SaleStats(median, kept > 0 ? sum / kept : median, kept, prices.Count - kept);
    }

    public static double SellPrice(SellBasis basis, double cheapest, SaleStats? stats, double k)
    {
        var listOk = cheapest > 0 && (stats == null || cheapest <= stats.Median * k);
        return basis switch
        {
            SellBasis.Cheapest => listOk ? cheapest : stats?.Median ?? 0,
            SellBasis.Median => stats?.Median ?? 0,
            SellBasis.Average => stats?.Average ?? 0,
            _ => stats != null ? (listOk ? Math.Min(cheapest, stats.Median) : stats.Median) : cheapest,
        };
    }

    public static double CostEach(double buyPrice, double buyerTaxPercent) => buyPrice * (1 + buyerTaxPercent / 100);

    public static double NetEach(double sellPrice, double sellerTaxPercent) => sellPrice * (1 - sellerTaxPercent / 100);
}
