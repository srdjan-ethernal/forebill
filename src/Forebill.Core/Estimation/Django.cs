using System.Text.RegularExpressions;

namespace Forebill.Estimation;

/// <summary>Checks of the settings of Python applications that use Django. They read the text and never run it.</summary>
public static partial class Fixes
{
    /// <summary>settings.py, or a file in a folder with the name settings. The text decides if it belongs to Django.</summary>
    public static bool IsDjango(string path) => path.EndsWith(".py") && (Name(path) == "settings.py" || ("/" + path).EndsWith("/settings/" + Name(path)));

    static void Django(string path, string text, IReadOnlyDictionary<string, string> files, Found put, Func<int, int, string, Edit> at)
    {
        static bool Desk(string p) => Regex.IsMatch(Name(p), @"(^|[_.-])(dev\w*|local\w*|tests?|testing|ci|example|sample)\.py$", Ro, Limit);
        if (!Regex.IsMatch(text, @"\bdjango\b|INSTALLED_APPS|ALLOWED_HOSTS", RegexOptions.CultureInvariant, Limit)) return;
        // Only lines at the edge count. What stands under an "if" is somebody's decision.
        Match Line(string pattern) => Regex.Match(text, "^" + pattern, RegexOptions.CultureInvariant | RegexOptions.Multiline, Limit);
        bool desk = Desk(path), key = Line(@"SECRET_KEY[ \t]*=[ \t]*([""'])[^""'\r\n]{8,}\1").Success;
        var told = desk ? [] : Hidden(Regex.Matches(text, @"^[^#\r\n]*[""'](\w*PASSWORD)[""'][ \t]*:[ \t]*[""']([^""'\r\n]+)[""']", RegexOptions.CultureInvariant | RegexOptions.Multiline, Limit).Select(m => (m.Groups[1].Value, m.Groups[2].Value)));
        if (key && !desk) told.Insert(0, "SECRET_KEY");
        if (told.Count > 0 || RealKey.IsMatch(text)) put("secret-in-code", "Take the secret out of the code", (told.Count > 0 ? $"{List(told)} {(told.Distinct().Count() > 1 ? "stand" : "stands")} in the file as readable text" : "The file contains a text with the shape of a real key") + ", also in the history of the project." + (told.Contains("SECRET_KEY") ? " With this key someone can sign in as any user." : ""), Risk.Check, [], "Read it with os.environ[\"...\"] and replace the old value. A new SECRET_KEY signs everyone out once");
        if (desk) return;

        string folder = path[..^Name(path).Length]; bool replaced = files.Any(f => f.Key != path && f.Key.StartsWith(folder) && IsDjango(f.Key) && !Desk(f.Key) && Regex.IsMatch(f.Value, @"^DEBUG[ \t]*=[ \t]*False\b", RegexOptions.CultureInvariant | RegexOptions.Multiline, Limit));
        if (!replaced && Line(@"DEBUG[ \t]*=[ \t]*(True)\b") is { Success: true } open)
        {
            bool can = Line(@"import os\b").Success; var g = open.Groups[1];
            put("error-details", "Do not show the inside of the program", "With DEBUG a visitor who meets an error sees the code, the settings and the questions to the database." + (can ? " After this change, set DEBUG=1 on your own computer." : ""), Risk.Check, can ? [at(g.Index, g.Index + g.Length, "os.environ.get(\"DEBUG\") == \"1\"")] : [], can ? null : "Write DEBUG = os.environ.get(\"DEBUG\") == \"1\", and set it only on your own computer");
        }
        if (Line(@"ALLOWED_HOSTS[ \t]*=[ \t]*\[[ \t]*[""']\*[""'][ \t]*,?[ \t]*\]").Success) put("any-host", "Name the addresses of the site", "The program answers to any name. A false name can end up in the links that it sends, for example in the mail for a new password.", Risk.Check, [], "List your own addresses in ALLOWED_HOSTS");
        if (Line(@"CORS_(ALLOW_ALL_ORIGINS|ORIGIN_ALLOW_ALL)[ \t]*=[ \t]*True\b").Success)
            put("any-origin", "Say which sites may call this one", "Any web page may read the answers of this program in the browser of a visitor." + (Line(@"CORS_ALLOW_CREDENTIALS[ \t]*=[ \t]*True\b").Success ? " Cookies go with it, so a foreign page can act as the person who is signed in." : ""), Risk.Check, [], "List the sites in CORS_ALLOWED_ORIGINS");
    }
}
