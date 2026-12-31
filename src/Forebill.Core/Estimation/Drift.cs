using System.Text.RegularExpressions;

namespace Forebill.Estimation;

/// <summary>What a change does to the quality of a project: problems that it adds, and problems that it solves.</summary>
public sealed record Drift(List<Fix> Added, List<Fix> Solved, int Stayed)
{
    public static Drift Of(IReadOnlyList<Fix> before, IReadOnlyList<Fix> after)
    {
        // One change can answer a problem twice, so the first one with a name counts.
        var old = before.GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.First()); var now = after.Select(f => f.Id).ToHashSet();
        var added = after.Where(f => !old.TryGetValue(f.Id, out var was) || Grew(was, f)).ToList();
        // A migration that has run is history: it is neither open nor solved.
        return new(added, [.. old.Values.Where(f => !now.Contains(f.Id) && !Fixes.IsMigration(f.Address))], after.Except(added).Count(f => !Fixes.IsMigration(f.Address)));
    }

    // A text file has one entry for each check, such as "Pin 3 actions". One more action is a new problem.
    static bool Grew(Fix was, Fix now)
    {
        if (!Fixes.IsText(now.Address) && now.Check != "secret-in-code") return false;
        static int Number(string s) => Regex.Match(s, @"\d+") is { Success: true } m && int.TryParse(m.Value, out int n) ? n : 0;
        int a = Number(was.Title), b = Number(now.Title); return b > a || a + b == 0 && now.Why.Length > was.Why.Length;
    }
}
