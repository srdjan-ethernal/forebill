using System.Text.RegularExpressions;

namespace Forebill.Estimation;

/// <summary>Settings that a program needs, and the list of them for the next person who starts it.</summary>
public static partial class Fixes
{
    /// <summary>The list of settings without their values.</summary>
    public static bool IsExample(string path) => Name(path) is ".env.example" or ".env.sample" or ".env.template" or ".env.dist";

    static readonly Regex Needed = new(@"(?<!\$)\$\{([A-Za-z_]\w*)(?::?\?[^}]*)?\}|(?<!\$)\$([A-Za-z_]\w*)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    static void Unwritten(IReadOnlyDictionary<string, string> files, Action<string, string, string, string, Risk, List<Edit>, string?> tell)
    {
        foreach (var folder in files.Where(f => IsCompose(f.Key) && !Skipped(f.Key)).GroupBy(f => f.Key[..^Name(f.Key).Length]).OrderBy(g => g.Key, StringComparer.Ordinal))
            try
            {
                // Comments name settings too, and nobody needs those.
                string text = string.Join('\n', folder.SelectMany(f => f.Value.Split('\n')).Select(l => Regex.Replace(l, @"(^|\s)#.*$", "", RegexOptions.None, Limit)));
                var need = Needed.Matches(text).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Where(n => n is not ("PWD" or "HOME" or "USER" or "PATH" or "COMPOSE_PROJECT_NAME")).Distinct().ToList(); if (need.Count == 0) continue;
                // A setting with a default in one place is known there, and may still be missing in another.
                string? list = files.Keys.Where(k => IsExample(k) && k[..^Name(k).Length] == folder.Key).Order(StringComparer.Ordinal).FirstOrDefault(); string had = list is null ? "" : files[list];
                var missing = need.Where(n => !Regex.IsMatch(had, $@"^\s*#?\s*(export\s+)?{n}\s*=", RegexOptions.Multiline | RegexOptions.CultureInvariant, Limit)).ToList(); if (missing.Count == 0 || list is null && missing.Count < 2) continue;
                string lines = string.Concat(missing.Select(n => n + "=\n")), why = $"{List(missing)} {(missing.Count == 1 ? "has" : "have")} no default, and when nobody sets {(missing.Count == 1 ? "it" : "them")}, Docker Compose puts an empty text there or does not start. Whoever starts the project next cannot know that.";
                if (list is null) { tell(folder.Key + ".env.example", "unwritten-setting", "Write down the settings that the project needs", why, Risk.Safe, [New(folder.Key + ".env.example", "# Copy this file to .env and fill in the values. Keep .env out of git.\n" + lines, folder.First().Value)], null); continue; }
                string nl = had.Contains("\r\n") ? "\r\n" : "\n"; tell(list, "unwritten-setting", $"Add {Some(missing.Count, "setting", "settings")} to the list", why, Risk.Safe, [new(list, had.Count(c => c == '\n') + 1, had.Length, had.Length, "", (had == "" || had.EndsWith('\n') ? "" : nl) + lines.Replace("\n", nl))], null);
            }
            catch (RegexMatchTimeoutException) { }
    }
}
