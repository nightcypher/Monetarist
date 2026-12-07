using System;

namespace Monetarist;

public enum Role
{
    Solo,
    Buyer,
    Seller,
}

public enum TrackingMode
{
    Automatic,
    Ask,
    Off,
}

public enum DetectionMode
{
    Both,
    Chat,
    Inventory,
}

[Serializable]
public class Purchase
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public long At { get; set; }
    public string Buyer { get; set; } = string.Empty;
    public string World { get; set; } = string.Empty;
    public uint ItemId { get; set; }
    public string Item { get; set; } = string.Empty;
    public bool Hq { get; set; }
    public int Qty { get; set; }

    // Listing price per unit as reported by the purchase message (before buyer's tax), 0 if unknown.
    public double UnitPrice { get; set; }

    // Gil that actually left the bag for this purchase (tax included), 0 if unknown.
    public double Paid { get; set; }

    public string Method { get; set; } = string.Empty;
    public bool Uploaded { get; set; }

    public string KeyOf() => $"{ItemId}:{(Hq ? "HQ" : "NQ")}";

    public double Cost(double buyerTaxPercent) => Paid > 0 ? Paid : UnitPrice * Qty * (1 + buyerTaxPercent / 100);

    public Purchase Copy() => (Purchase)MemberwiseClone();
}

[Serializable]
public class Sale
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public long At { get; set; }
    public string Seller { get; set; } = string.Empty;
    public uint ItemId { get; set; }
    public string Item { get; set; } = string.Empty;
    public bool Hq { get; set; }
    public int Qty { get; set; }

    // Gil received, after the market's fees.
    public long Net { get; set; }

    public string Method { get; set; } = string.Empty;
    public bool Uploaded { get; set; }

    public string KeyOf() => $"{ItemId}:{(Hq ? "HQ" : "NQ")}";
}
