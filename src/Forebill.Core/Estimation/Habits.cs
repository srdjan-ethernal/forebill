namespace Forebill.Estimation;

/// <summary>
/// What the people of this project decided before: which kinds of changes they wrote into the code, and which problems they kept on purpose.
/// It only counts. Nothing is trained and nothing leaves the folder.
/// </summary>
public sealed record Habits(IReadOnlyDictionary<string, int> Written, IReadOnlyDictionary<string, int> Kept)
{
    public static readonly Habits None = new(new Dictionary<string, int>(), new Dictionary<string, int>());
    public static Habits Of(IEnumerable<string> written, Config config) => new(written.Where(c => c != "").GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count()), config.Exemptions.Where(e => e.Rule is not null).GroupBy(e => e.Rule!).ToDictionary(g => g.Key, g => g.Count()));

    /// <summary>Below 0 when this project usually makes such a change, above 0 when it usually does not. One decision is not a habit.</summary>
    public int Lean(string check) => (Written.GetValueOrDefault(check), Kept.GetValueOrDefault(check)) switch { ( >= 2, 0) => -1, (0, >= 2) => 1, _ => 0 };
    public string Say(string check) => Lean(check) switch { -1 => $"You made this kind of change {Written[check]} times before.", 1 => $"You kept this kind of problem on purpose {Kept[check]} times.", _ => "" };

    /// <summary>Checks that could be turned off, because everyone keeps saying no to them.</summary>
    public string Tips() => string.Concat(Kept.Where(k => k.Value >= 3 && Written.GetValueOrDefault(k.Key) == 0).OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"You kept {k.Key} on purpose {k.Value} times. To stop looking for it, write this into {Config.FileName}: check \"{k.Key}\" {{ level = \"off\" }}\n"));
}
