namespace Forebill.Pricing;

/// <summary>When a version leaves standard support and starts to cost more. Dates from AWS as listed by endoflife.date on 2026-12-28.</summary>
public static class Lifecycle
{
    public sealed record Version(string Engine, string Name, string Number, DateOnly Ends, string PriceKey);

    public static readonly IReadOnlyList<Version> All =
    [
        .. new[] { ("1.24", "2024-01-31"), ("1.25", "2024-05-01"), ("1.26", "2024-06-11"), ("1.27", "2024-07-24"), ("1.28", "2024-11-26"), ("1.29", "2025-03-23"), ("1.30", "2025-07-23"), ("1.31", "2025-11-26"), ("1.32", "2026-03-23"), ("1.33", "2026-07-29"), ("1.34", "2026-12-02"), ("1.35", "2027-03-27"), ("1.36", "2027-08-02"), ("1.37", "2027-12-01") }.Select(v => new Version("eks", "Kubernetes " + v.Item1, v.Item1, DateOnly.Parse(v.Item2), "eks/extended")),
        .. new[] { ("11", "2024-02-29"), ("12", "2025-02-28"), ("13", "2026-02-28"), ("14", "2027-02-28"), ("15", "2028-02-29"), ("16", "2029-02-28") }.Select(v => new Version("postgres", "PostgreSQL " + v.Item1, v.Item1, DateOnly.Parse(v.Item2), "rds/extended/postgres" + v.Item1)),
        new("mysql", "MySQL 5.7", "5.7", new(2024, 2, 29), "rds/extended/mysql5.7"), new("mysql", "MySQL 8.0", "8.0", new(2026, 7, 31), "rds/extended/mysql8.0"),
        new("aurora-postgresql", "Aurora PostgreSQL 11", "11", new(2024, 2, 29), "rds/extended/aurorapostgres11"), new("aurora-postgresql", "Aurora PostgreSQL 12", "12", new(2025, 2, 28), "rds/extended/aurorapostgres12"), new("aurora-postgresql", "Aurora PostgreSQL 13", "13", new(2026, 2, 28), "rds/extended/aurorapostgres13"),
        new("aurora-mysql", "Aurora MySQL 2", "5.7", new(2024, 10, 31), "rds/extended/auroramysql2"),
    ];

    public static Version? Find(string engine, string version) => version == "" ? null : All.FirstOrDefault(v => v.Engine == engine && (version == v.Number || version.StartsWith(v.Number + ".", StringComparison.Ordinal)));

    /// <summary>vCPUs of an AWS size name. Bare names such as "large" are the same in every family that RDS sells.</summary>
    public static int? Cpus(string type)
    {
        string size = type.Split('.')[^1];
        if (size is "micro" or "small" or "medium") return type.Contains(".t4g") || type.Contains(".t3") || type.Contains(".r") || type.Contains(".m") ? 2 : 1;
        if (size == "large") return 2;
        if (size == "xlarge") return 4;
        return size.EndsWith("xlarge") && int.TryParse(size[..^6], out int n) ? n * 4 : null;
    }
}
