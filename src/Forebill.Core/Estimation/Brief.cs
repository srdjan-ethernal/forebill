using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Forebill.Estimation;

/// <summary>
/// The three things to do first, in plain words. The checks find the problems. A language model on this computer only chooses among them
/// and says why in its own words. A sentence with a number that the check did not give is replaced by the text of the check.
/// </summary>
public static class Brief
{
    public sealed record Item(Fix Fix, string Why, bool ByModel);
    const int Most = 14;
    const string Task = """
        You help the owner of a small company. Below are problems that were found in their software, one on each line with a number.
        Choose the three to solve first: what can lose data, let someone in, or stop the service comes before what is only slow or untidy.
        For each one write one short sentence about what could happen to the company. No technical words, no amounts, no promises.
        Answer with JSON.
        """;

    /// <summary>The problems in the order of the checks, the most serious first. What this project decided before moves a problem within its rank, or one rank down.</summary>
    public static List<Fix> Rank(IEnumerable<Fix> all, Habits? habits = null) => [.. all.Select((f, i) => (f, i)).OrderBy(x => (Fixes.Improvements.TryGetValue(x.f.Check, out var c) ? c.Weight : 3) + Math.Max(0, habits?.Lean(x.f.Check) ?? 0)).ThenBy(x => habits?.Lean(x.f.Check) ?? 0).ThenBy(x => x.f.Area switch { Area.Security => 0, Area.Reliability => 1, Area.Logs => 2, _ => 3 }).ThenBy(x => x.f.Check is "data-loss" or "whole-table" ? 0 : 1).ThenBy(x => x.i).Select(x => x.f)];

    public static async Task<List<Item>> Make(IReadOnlyList<Fix> all, HttpClient? client = null, Habits? habits = null)
    {
        // One of each kind, so that ten open ports do not hide everything else.
        var list = Rank(all, habits).DistinctBy(f => f.Check).Take(Most).ToList(); var plain = list.Take(3).Select(f => new Item(f, f.Why, false)).ToList(); if (list.Count <= 1) return plain;
        try
        {
            var one = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["number"] = new JsonObject { ["type"] = "integer", ["enum"] = new JsonArray([.. list.Select((_, i) => (JsonNode)(i + 1))]) }, ["why"] = new JsonObject { ["type"] = "string", ["maxLength"] = 200 } }, ["required"] = new JsonArray("number", "why"), ["additionalProperties"] = false };
            int want = Math.Min(3, list.Count); var schema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["first"] = new JsonObject { ["type"] = "array", ["minItems"] = want, ["maxItems"] = want, ["items"] = one } }, ["required"] = new JsonArray("first"), ["additionalProperties"] = false };
            var answer = JsonNode.Parse(await Ask.Complete(Ask.General, Task, string.Join('\n', list.Select((f, i) => $"{i + 1}. {f.Area}: {f.Title}. {Short(f.Why)}")), schema, client, 400)) as JsonObject;
            var chosen = new List<Item>();
            foreach (var x in answer?["first"] as JsonArray ?? [])
                if (x?["number"]?.GetValue<int>() is { } n && n >= 1 && n <= list.Count && chosen.All(c => c.Fix != list[n - 1])) { var f = list[n - 1]; string say = Regex.Replace(x["why"]?.GetValue<string>() ?? "", @"\s+", " ").Trim(); bool good = Honest(say, f); chosen.Add(new(f, good ? say : f.Why, good)); }
            return chosen.Count == 0 ? plain : [.. chosen, .. plain.Where(p => chosen.All(c => c.Fix != p.Fix)).Take(want - chosen.Count)];
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or FormatException or TaskCanceledException) { return plain; }
    }

    static string Short(string s) => s.Length <= 160 ? s : s[..160];
    static bool Honest(string say, Fix f) => say.Length is >= 15 and <= 200 && !Regex.IsMatch(say, @"[$€£%<>`]|https?:") && Regex.Matches(say, @"\d+").All(m => (f.Title + " " + f.Why).Contains(m.Value));

    public static string Text(IReadOnlyList<Item> items, int total, Habits? habits = null)
    {
        if (items.Count == 0) return "Nothing to improve was found.\n";
        var s = new System.Text.StringBuilder(items.Count == 1 ? "What to do first\n" : $"The {(items.Count == 2 ? "two" : "three")} things to do first\n");
        for (int i = 0; i < items.Count; i++) { var f = items[i].Fix; s.Append($"\n{i + 1}. {f.Title} ({f.Address})\n   {items[i].Why}\n   {(f.Edits.Count > 0 ? "Forebill can write this change" : "By hand: " + f.Manual)}, {Report.Effect(f)}.\n{(habits?.Say(f.Check) is { Length: > 0 } before ? $"   {before}\n" : "")}"); }
        s.Append('\n').Append(items.Any(x => x.ByModel) ? "A language model on this computer chose the order and wrote the reasons. The checks found the problems.\n" : "No language model answered, so this is the order of the checks.\n");
        if (total > items.Count) s.Append($"{total} improvements in all. See them with: forebill review\n");
        return s.ToString();
    }
}
