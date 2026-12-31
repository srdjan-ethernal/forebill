using System.Text.Json;
using System.Text.Json.Nodes;
using Forebill.Estimation;

namespace Forebill.Cli;

/// <summary>The log of every change that Forebill wrote into a folder: one JSON object on each line of .forebill/log.jsonl.</summary>
static class Journal
{
    static string Place(string folder) => Path.Combine(folder, ".forebill", "log.jsonl");

    public static void Write(string folder, IEnumerable<Fix> fixes)
    {
        Directory.CreateDirectory(Path.Combine(folder, ".forebill")); string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        File.AppendAllLines(Place(folder), fixes.Select(f => new JsonObject
        {
            ["time"] = now, ["area"] = f.Area.ToString().ToLowerInvariant(), ["check"] = f.Check, ["address"] = f.Address, ["title"] = f.Title, ["risk"] = f.Risk.ToString().ToLowerInvariant(), ["dollars_a_month"] = Math.Round(-f.Saving.Expected, 2),
            ["files"] = new JsonArray([.. f.Edits.Select(e => (JsonNode)$"{e.File}:{e.Line}").DistinctBy(x => x.ToString())]),
        }.ToJsonString()));
    }

    /// <summary>The checks whose changes were written, one for each change.</summary>
    public static List<string> Checks(string folder)
    {
        var list = new List<string>(); if (!File.Exists(Place(folder))) return list;
        foreach (var line in File.ReadLines(Place(folder))) try { if (JsonNode.Parse(line)?["check"]?.GetValue<string>() is { } c) list.Add(c); } catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        return list;
    }

    public static string Read(string folder)
    {
        if (!File.Exists(Place(folder))) return "Forebill has not changed anything in this folder yet.\n";
        var text = new System.Text.StringBuilder(); int lost = 0;
        foreach (var line in File.ReadLines(Place(folder)).Where(l => l.Trim() != ""))
            try { var j = JsonNode.Parse(line)!; text.Append($"{j["time"]}  {j["area"],-12} {j["address"]}: {j["title"]}  ({string.Join(", ", j["files"]!.AsArray())})\n"); }
            catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException) { lost++; }
        if (lost > 0) text.Append($"{lost} lines could not be read.\n");
        return text.ToString();
    }
}
