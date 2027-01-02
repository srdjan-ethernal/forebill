using System.Collections.Concurrent;
using Forebill.Estimation;

namespace Forebill.Cli;

/// <summary>What git knows about the parts of a system: which commits changed each one, and who made them.</summary>
static class Trail
{
    sealed record Touch(string Name, string Commit, string Date, long Order, string Subject, string Person);
    public sealed record People(string Name, List<(string Name, int Changes)> List, string Last);

    /// <summary>The commits that changed the lines of each part. Lines are those of the last commit, so changes that are not committed do not move them.</summary>
    static List<Touch> Read(Session s, Map map, IReadOnlyList<string> names, string? since, int most)
    {
        if (since?.StartsWith('-') == true) throw new UserError($"{since} is not a commit"); if (since is not null) try { History.Git(s.Path, "rev-parse", "--verify", "--quiet", since + "^{commit}"); } catch (UserError) { throw new UserError($"git knows no commit {since} here"); }
        var found = new ConcurrentBag<Touch>(); var jobs = names.SelectMany(n => map.Places(n).Where(p => !p.File.StartsWith("..")).Select(p => (Name: n, Place: p))).ToList();
        Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = 4 }, j =>
        {
            var args = new List<string> { "log", $"-{most}", "--format=%x1e%h%x1f%ad%x1f%ct%x1f%s%x1f%aN", "--date=short", "-s" }; if (since is not null) args.Add(since + "..HEAD");
            if (j.Place.From > 0) args.Add($"-L{j.Place.From},{j.Place.To}:./{j.Place.File}"); else args.AddRange(["--", "./" + j.Place.File]);
            string text; try { text = History.Git(s.Path, [.. args]); } catch (UserError) { return; }
            foreach (var r in text.Split('\x1e', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split('\x1f')).Where(r => r.Length == 5)) found.Add(new(j.Name, r[0], r[1], long.Parse(r[2]), r[3].Trim(), r[4].Split('\n')[0].Trim()));
        });
        return [.. found.DistinctBy(t => (t.Name, t.Commit))];
    }

    static Map Committed(Session s)
    {
        if (s.Files is null) throw new UserError("this needs a folder in git"); var v = History.Load(s.Path, "HEAD", s.Region);
        if (v.Project.Diagnostics.FirstOrDefault(d => d.Severity == Loading.Severity.Error) is { } wrong) throw new UserError(wrong.Message); return Map.Of(v.Project, v.Files);
    }

    public static async Task<string> Suspect(Session s, string name, string? since, int count, bool words)
    {
        var map = Committed(s); var part = map.Find(name) ?? throw new UserError($"{name} is not one part of the last commit. forebill impact lists them all");
        var touched = Read(s, map, [.. map.Behind(part.Name).Take(60).Select(b => b.Name)], since, Math.Clamp(count, 1, 100));
        var list = Suspects.Of(map, part.Name, touched.Select(t => (t.Name, t.Commit, t.Date, t.Order, t.Subject)), count); return (words ? await list.InWords() : list).Text(since is null ? "" : $" since {since}");
    }

    /// <summary>People by part, the ones with the most changes first. Programs that commit by themselves do not count.</summary>
    public static List<People> Who(Session s, string? name)
    {
        var map = Committed(s); var names = name is null ? map.Parts.Select(p => p.Name).Take(80).ToList() : [(map.Find(name) ?? throw new UserError($"{name} is not one part of the last commit. forebill impact lists them all")).Name];
        return [.. Read(s, map, names, null, 200).Where(t => !t.Person.EndsWith("[bot]")).GroupBy(t => t.Name).Select(g => new People(g.Key, [.. g.GroupBy(t => t.Person).Select(p => (Name: p.Key, Changes: p.Count(), New: p.Max(t => t.Order))).OrderByDescending(p => p.Changes).ThenByDescending(p => p.New).Select(p => (p.Name, p.Changes))], g.MaxBy(t => t.Order)!.Date)).OrderBy(x => x.List.Count).ThenBy(x => x.Name, StringComparer.Ordinal)];
    }

    /// <summary>Whom to ask about each part, or nothing when this is no folder in git.</summary>
    public static Dictionary<string, string>? Names(Session s) { try { return Who(s, null).ToDictionary(x => x.Name, x => string.Join(", ", x.List.Take(2).Select(p => p.Name)) + (x.List.Count == 1 ? ", the only one who ever changed it" : "")); } catch (UserError) { return null; } }
}
