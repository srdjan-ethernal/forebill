using Forebill.Loading;
using Forebill.Pricing;

namespace Forebill.Estimation;

public readonly record struct Money(decimal Low, decimal Expected, decimal High)
{
    public static Money operator +(Money a, Money b) => new(a.Low + b.Low, a.Expected + b.Expected, a.High + b.High);
    public static Money operator -(Money a, Money b) => new(a.Low - b.Low, a.Expected - b.Expected, a.High - b.High);
    public decimal Spread => High - Low;
}

/// <summary>Low, expected and high amounts for one month.</summary>
public readonly record struct Quantity(decimal Low, decimal Expected, decimal High)
{
    public static implicit operator Quantity(decimal v) => new(v, v, v);
    public static Quantity operator *(Quantity a, Quantity b) => new(a.Low * b.Low, a.Expected * b.Expected, a.High * b.High);
    public static Quantity operator +(Quantity a, Quantity b) => new(a.Low + b.Low, a.Expected + b.Expected, a.High + b.High);
    public bool IsExact => Low == High;
}

/// <summary>Where the quantity comes from. This is what decides how much a number can be trusted.</summary>
public enum Basis
{
    /// <summary>Written in the code: it costs this much no matter what.</summary>
    Code,
    /// <summary>The code allows a range, for example the minimum and maximum of a scaling group.</summary>
    Scaling,
    /// <summary>Given by the user in forebill.hcl.</summary>
    Given,
    /// <summary>Forebill's own assumption about traffic or data.</summary>
    Assumed,
}

public sealed record Line(string Name, string Unit, Quantity Quantity, Price Price, Money Cost, Basis Basis, string? UsageKey, string? Note);

public enum State { Priced, Free, NotPriced }

public sealed class ResourceCost
{
    public required Resource Resource { get; init; }
    public List<Line> Lines { get; } = [];
    public State State { get; set; } = State.Priced;
    public string? Reason { get; set; }
    public List<string> Notes { get; } = [];
    public Money Total => Lines.Aggregate(default(Money), (a, l) => a + l.Cost);
}

public sealed class Estimate
{
    public required Project Project { get; init; }
    public required List<ResourceCost> Resources { get; init; }
    public Money Total => Resources.Aggregate(default(Money), (a, r) => a + r.Total);
    public decimal FromCode => Resources.SelectMany(r => r.Lines).Where(l => l.Basis == Basis.Code).Sum(l => l.Cost.Expected);
    public IEnumerable<ResourceCost> NotPriced => Resources.Where(r => r.State == State.NotPriced);
    /// <summary>The lines whose assumption moves the total most, largest first.</summary>
    public IEnumerable<(ResourceCost Resource, Line Line)> Drivers => Resources.SelectMany(r => r.Lines.Select(l => (r, l))).Where(x => x.l.Cost.Spread > 0.005m).OrderByDescending(x => x.l.Cost.Spread);
    public string? PricesPublished => Resources.Where(r => r.Lines.Count > 0).Select(r => PriceBook.ForRegion(r.Resource.Region)?.Published).Min();
    public string Clouds => string.Join(", ", Resources.Where(r => r.Lines.Count > 0).Select(r => Pricing.Clouds.Of(r.Resource.Region).Name()).Distinct());
}
