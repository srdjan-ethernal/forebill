using System.Text.RegularExpressions;

namespace Forebill.Estimation;

/// <summary>Checks of web pages and pipelines. They read the text and never run it.</summary>
public static partial class Fixes
{
    static readonly RegexOptions Ro = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    public static bool IsPage(string path) => path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);
    public static bool IsDockerfile(string path) => path.Split('/')[^1] is var n && (n == "Dockerfile" || n == "Containerfile" || n.StartsWith("Dockerfile.") || n.EndsWith(".Dockerfile")) && !path.EndsWith(".dockerignore");

    static bool Skipped(string path) => path.StartsWith("..") || path.StartsWith(".terraform/") || path.StartsWith(".forebill/");

    static List<Fix> Texts(IReadOnlyDictionary<string, string> files, Func<string, string, bool> allowed, bool whole)
    {
        var list = new List<Fix>();
        void Tell(string path, string check, string title, string why, Risk risk, List<Edit> edits, string? manual) { if (allowed(check, path)) list.Add(new($"{path}/{check}", path, title, why, risk, default, edits, manual, []) { Area = Improvements[check].Area }); }
        foreach (var (path, text) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (Skipped(path)) continue;
            void Put(string check, string title, string why, Risk risk, List<Edit> edits, string? manual) => Tell(path, check, title, why, risk, edits, manual);
            Edit At(int start, int end, string to) => new(path, text[..start].Count(c => c == '\n') + 1, start, end, text[start..end], to);
            try { if (IsPage(path)) Page(text, Put, At); else if (IsPipeline(path)) { if (IsGitHub(path)) Pipeline(text, Put, At); Flow(path, text, Put); } else if (IsCompose(path)) Compose(path, text, Put); else if (IsDockerfile(path)) Image(path, text, files, Put, At); else if (IsSettings(path)) Settings(path, text, files, Put, At); else if (IsPackages(path)) Packages(path, text, files, Put); else if (IsSpring(path)) Spring(path, text, files, Put, At); else if (IsDjango(path)) Django(path, text, files, Put, At); }
            catch (RegexMatchTimeoutException) { }
        }
        try { Nginx(files, Tell); } catch (RegexMatchTimeoutException) { }
        Migrations(files, whole, Tell); Updates(files, Tell); Secrets(files, Tell); KeptPrivate(files, Tell); Unwritten(files, Tell);
        return list;
    }

    delegate void Found(string check, string title, string why, Risk risk, List<Edit> edits, string? manual);
    static string List(IEnumerable<string> names) { var l = names.Distinct().ToList(); return string.Join(", ", l.Take(4)) + (l.Count > 4 ? $" and {l.Count - 4} more" : ""); }
    static string Some(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    static void Page(string text, Found put, Func<int, int, string, Edit> at)
    {
        // Comments and the text of scripts are not part of the page.
        string page = Regex.Replace(text, @"<!--.*?-->|(?<=<script\b[^>]*>).*?(?=</script)", m => new string(' ', m.Length), Ro | RegexOptions.Singleline, Limit);
        var head = Regex.Match(page, @"<head\b[^>]*>(.*?)</head", Ro | RegexOptions.Singleline, Limit); if (!head.Success) return;
        int open = head.Groups[1].Index;
        if (!Regex.IsMatch(head.Value, @"<meta\b[^>]*name\s*=\s*[""']?viewport", Ro, Limit))
            put("page-viewport", "Fit the page to phones", "Without this line phones show a tiny version of the desktop page.", Risk.Check, [at(open, open, (text.Contains("\r\n") ? "\r\n" : "\n") + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")], null);
        var wait = Regex.Matches(head.Value, @"<script\b(?=[^>]*\bsrc\s*=)[^>]*>", Ro, Limit).Where(m => !Regex.IsMatch(m.Value, @"\s(async|defer)\b|type\s*=\s*[""']?(module|importmap)", Ro, Limit)).ToList();
        if (wait.Count > 0)
            put("page-scripts", $"{Some(wait.Count, "script holds", "scripts hold")} back the page", "The browser shows nothing until these files are loaded and run. With defer it loads them next to the page and runs them in the same order afterwards. Check that no script inside the page needs them earlier.", Risk.Check, [.. wait.Select(m => at(head.Index + m.Index + 7, head.Index + m.Index + 7, " defer"))], null);
        var images = Regex.Matches(page, @"<img\b[^>]*>", Ro, Limit).ToList(); bool Has(Match m, string a) => Regex.IsMatch(m.Value, $@"\s{a}\s*(=|\s|/?>)", Ro, Limit);
        int alt = images.Count(m => !Has(m, "alt")), size = images.Count(m => !Has(m, "width") || !Has(m, "height"));
        if (alt + size > 0)
            put("page-images", "Finish the images", string.Join(" ", new[] { size > 0 ? $"{Some(size, "image has", "images have")} no width and height, so the text jumps while the page loads." : "", alt > 0 ? $"{Some(alt, "image has", "images have")} no description for people who cannot see it." : "" }.Where(x => x != "")), Risk.Safe, [], "Add width, height and alt to these images");
        var late = images.Skip(3).Where(m => !Has(m, "loading")).ToList();
        if (late.Count > 0)
            put("page-lazy", "Load images when they are needed", $"The page has {images.Count} images and loads all of them at once. This lets the browser wait with those after the third.", Risk.Check, [.. late.Select(m => at(m.Index + 4, m.Index + 4, " loading=\"lazy\""))], null);
        if (Regex.Match(page, @"<html\b[^>]*>", Ro, Limit) is { Success: true } html && !Regex.IsMatch(html.Value, @"\slang\s*=", Ro, Limit))
            put("page-language", "Name the language of the page", "Screen readers and translators need it.", Risk.Safe, [], "Write it in the html tag, such as <html lang=\"en\">");
    }

    static void Pipeline(string text, Found put, Func<int, int, string, Edit> at)
    {
        var lines = text.Split('\n'); var add = new List<Edit>(); int pos = 0; string nl = text.Contains("\r\n") ? "\r\n" : "\n";
        static int Indent(string l) => l.Length - l.TrimStart(' ').Length;
        for (int i = 0; i < lines.Length; pos += lines[i].Length + 1, i++)
        {
            if (!Regex.IsMatch(lines[i], @"^ +runs-on:\s*\S")) continue;
            int deep = Indent(lines[i]); bool Inside(string l) => l.Trim() == "" || l.TrimStart().StartsWith('#') || Indent(l) >= deep;
            var job = lines.Take(i).Reverse().TakeWhile(Inside).Concat(lines.Skip(i + 1).TakeWhile(Inside));
            if (job.Any(l => Indent(l) == deep && l.TrimStart().StartsWith("timeout-minutes:"))) continue;
            int end = pos + lines[i].TrimEnd('\r').Length; add.Add(at(end, end, $"{nl}{new string(' ', deep)}timeout-minutes: 30"));
        }
        if (add.Count > 0) put("job-timeout", $"Stop {Some(add.Count, "job that hangs", "jobs that hang")}", "Without a limit GitHub waits six hours, and the next release waits with it. Raise the number if a job really needs more than 30 minutes.", Risk.Check, add, null);
        for (int i = 0; i < lines.Length; i++)
        {
            if (Regex.Match(lines[i], @"uses:\s*[""']?actions/setup-(node|python|java)@") is not { Success: true } m) continue;
            int dash = lines[i].TrimStart().StartsWith('-') ? Indent(lines[i]) : Math.Max(0, Indent(lines[i]) - 2);
            var step = lines.Skip(i + 1).TakeWhile(l => l.Trim() == "" || Indent(l) > dash);
            if (step.Any(l => Regex.IsMatch(l, @"\bcache:")) || text.Contains("actions/cache@")) continue;
            string kind = m.Groups[1].Value; put("job-cache", "Keep downloaded packages between runs", "Every run downloads the same packages again.", Risk.Check, [], $"Add cache: {(kind == "node" ? "npm" : kind == "python" ? "pip" : "maven")} under with: of actions/setup-{kind}"); break;
        }
    }
}
