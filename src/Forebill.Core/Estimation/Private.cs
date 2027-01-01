using System.Text.RegularExpressions;

namespace Forebill.Estimation;

/// <summary>Files that should never be in git. Only their names are looked at, never what is in them.</summary>
public static partial class Fixes
{
    /// <summary>A name in the list of files that says: git keeps this one. The text is always empty.</summary>
    public static string InGit(string path) => $".git/{path}:kept";
    /// <summary>The path behind such a name, or null for any other file.</summary>
    public static string? KeptInGit(string name) => name.StartsWith(".git/") && name.EndsWith(":kept") ? name[5..^5] : null;

    static bool IsState(string path) => Regex.IsMatch(Name(path), @"\.tfstate(\.[\w-]+)?$", RegexOptions.CultureInvariant);
    static bool IsKey(string path) => Regex.IsMatch(Name(path), @"^id_(rsa|dsa|ecdsa|ed25519)$|\.(pfx|p12|ppk|jks|keystore)$", RegexOptions.CultureInvariant);
    static bool IsEnv(string path) => Regex.IsMatch(Name(path), @"^\.env(\.[\w-]+)*$", RegexOptions.CultureInvariant) && !Regex.IsMatch(Name(path), @"\.(example|sample|template|dist|defaults?|test|ci|schema)$", RegexOptions.CultureInvariant);
    public static bool IsPrivate(string path) => (IsState(path) || IsKey(path) || IsEnv(path)) && !Regex.IsMatch("/" + path, "/(node_modules|tests?|testdata|fixtures|examples?|samples)/", RegexOptions.CultureInvariant);

    static void KeptPrivate(IReadOnlyDictionary<string, string> files, Action<string, string, string, string, Risk, List<Edit>, string?> tell)
    {
        foreach (var path in files.Keys.Select(KeptInGit).OfType<string>().Where(IsPrivate).Order(StringComparer.Ordinal))
        {
            string how = $"Run git rm --cached {(path.Contains(' ') ? $"\"{path}\"" : path)} and add the name to .gitignore";
            if (IsState(path)) tell(path, "private-files", "Take the state of Terraform out of git", "Terraform writes passwords into this file as readable text. Everyone who can read the project can read them, and two people who work at once can break the state.", Risk.Check, [], $"Move the state to a remote backend with terraform init -migrate-state. {how}. Then replace the passwords that are in it, because git remembers the old file");
            else if (IsKey(path)) tell(path, "private-files", "Take the private key out of git", "The name belongs to a private key. Whoever can read the project may open what the key opens. Forebill did not look inside.", Risk.Check, [], $"{how}. Make a new key and turn the old one off, because git remembers the old file");
            else tell(path, "env-file", "Take the file with settings out of git", "Files with this name usually hold passwords for one computer or one server. Forebill did not look inside. If it only has harmless defaults, keep it on purpose.", Risk.Check, [], $"{how}. Replace every password that was in it, because git remembers the old file. Keep a copy without values as .env.example");
        }
    }

    /// <summary>Images and types that keep data.</summary>
    internal static bool HoldsData(string type) => Regex.IsMatch(type, "postgres|postgis|timescale|mysql|mariadb|mongo|redis|valkey|elasticsearch|opensearch|rabbitmq|kafka|minio|mssql|clickhouse", Ro, Limit);
}
