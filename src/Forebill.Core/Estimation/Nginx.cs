using System.Text.RegularExpressions;

namespace Forebill.Estimation;

/// <summary>Checks of nginx files. They read the text and never run it.</summary>
public static partial class Fixes
{
    static readonly Regex NginxPath = new(@"(^|/)([^/]*nginx[^/]*\.conf|default\.conf|[^/]+\.nginx)(\.template)?$|(^|/)([^/]*nginx[^/]*|conf\.d)/(.*/)?[^/]+\.conf(\.template)?$|(^|/)sites-(available|enabled)/[^/]+$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    static readonly Regex SafetyHeader = new("^(Strict-Transport-Security|X-Frame-Options|X-Content-Type-Options|Content-Security-Policy)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    public static bool IsNginx(string path) => NginxPath.IsMatch(path) && !Regex.IsMatch(path, @"\.(ya?ml|json|tf|html?|sh|md|lua|js)$", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    sealed record Word(string Text, int Start, int End);
    /// <summary>One line or block of an nginx file. Inside is the place after the opening bracket.</summary>
    sealed record Directive(string Name, List<Word> Args, int Start, int End, List<Directive>? Body, int Inside, Directive? Parent)
    {
        public string Line => string.Join(' ', Args.Select(a => a.Text));
        public IEnumerable<Directive> All => (Body ?? []).SelectMany(d => d.All.Prepend(d));
        public IEnumerable<Directive> Own(string name) => (Body ?? []).Where(d => d.Name == name);
        /// <summary>The value that counts here: the nearest one in this block or a block around it.</summary>
        public Directive? Near(string name) => Own(name).LastOrDefault() ?? Parent?.Near(name);
    }

    /// <summary>Reads an nginx file. Null when it is not one, or when a template language stands in it.</summary>
    static Directive? ReadNginx(string text)
    {
        if (text.Contains("{{") || text.Contains("{%") || text.Contains("<%")) return null;
        int i = 0; bool bad = false; var root = new Directive("", [], 0, text.Length, [], 0, null); Block(root, 0); return bad || root.Body!.Count == 0 ? null : root;

        void Block(Directive into, int depth)
        {
            if (depth > 20) { bad = true; return; }
            var words = new List<Word>();
            while (i < text.Length && !bad)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c)) i++;
                else if (c == '#') while (i < text.Length && text[i] != '\n') i++;
                else if (c == ';') { i++; if (words.Count > 0) into.Body!.Add(new(words[0].Text, words[1..], words[0].Start, i, null, 0, into)); words = []; }
                else if (c == '}') { if (depth == 0 || words.Count > 0) bad = true; i++; return; }
                else if (c == '{')
                {
                    i++; if (words.Count == 0) { bad = true; return; }
                    var d = new Directive(words[0].Text, words[1..], words[0].Start, i, [], i, into); words = [];
                    if (d.Name.EndsWith("_by_lua_block")) { for (int open = 1; open > 0 && i < text.Length; i++) open += text[i] == '{' ? 1 : text[i] == '}' ? -1 : 0; }
                    else Block(d, depth + 1);
                    into.Body!.Add(d);
                }
                else
                {
                    int from = i;
                    if (c is '"' or '\'') { i++; while (i < text.Length && text[i] != c) i += text[i] == '\\' ? 2 : 1; i = Math.Min(i + 1, text.Length); words.Add(new(text[(from + 1)..Math.Max(from + 1, i - 1)], from, i)); continue; }
                    while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not (';' or '{' or '}')) { if (text[i] == '\\') i++; else if (text[i] == '$' && i + 1 < text.Length && text[i + 1] == '{') while (i < text.Length && text[i] != '}') i++; i++; }
                    i = Math.Min(i, text.Length); words.Add(new(text[from..i], from, i));
                }
            }
            if (depth > 0 || words.Count > 0) bad = true;
        }
    }

    /// <summary>Settings can stand in one file and count in another, so all nginx files of a project are read together.</summary>
    static void Nginx(IReadOnlyDictionary<string, string> files, Action<string, string, string, string, Risk, List<Edit>, string?> tell)
    {
        var read = files.Where(f => IsNginx(f.Key) && !Skipped(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => (Path: f.Key, Text: f.Value, Root: ReadNginx(f.Value)!)).Where(f => f.Root is not null).ToList();
        var every = read.SelectMany(f => f.Root.All).ToList(); bool Nowhere(string name) => every.All(d => d.Name != name && !d.Name.StartsWith(name + "_"));
        bool main = every.Any(d => d.Name == "http");
        foreach (var (path, text, root) in read)
        {
            var all = root.All.ToList(); var servers = all.Where(d => d.Name == "server" && d.Body is not null).ToList(); if (servers.Count == 0 && !all.Any(d => d.Name is "http" or "location")) continue;
            void Put(string check, string title, string why, Risk risk, List<Edit> edits, string? manual) => tell(path, check, title, why, risk, edits, manual);
            Edit At(int start, int end, string to) => new(path, text[..start].Count(c => c == '\n') + 1, start, end, text[start..end], to);
            static string Name(Directive s) => s.Near("server_name")?.Args.FirstOrDefault(a => a.Text is not ("_" or ""))?.Text ?? "the site";
            static string List(IEnumerable<string> names) { var l = names.Distinct().ToList(); return string.Join(", ", l.Take(4)) + (l.Count > 4 ? $" and {l.Count - 4} more" : ""); }
            // The first lines of a block, with the indent that the block already uses. Null when something else stands behind the bracket.
            Edit? Into(Directive block, string lines)
            {
                int eol = text.IndexOf('\n', block.Inside); if (eol < 0 || text[block.Inside..eol].Trim() != "") return null;
                string Indent(int at) { int line = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1; return text[line..at] is var x && x.All(char.IsWhiteSpace) ? x : ""; }
                string deep = block.Body!.FirstOrDefault() is { } first && Indent(first.Start) is { Length: > 0 } own ? own : Indent(block.Start) + "    ", nl = text.Contains("\r\n") ? "\r\n" : "\n";
                return new(path, text[..block.Start].Count(c => c == '\n') + 1, block.Inside, block.Inside, "", string.Concat(lines.Split('\n').Select(l => nl + deep + l)));
            }
            bool Answers(Directive s) => s.All.Any(d => d.Name is "root" or "alias" or "proxy_pass" or "try_files" or "fastcgi_pass" or "uwsgi_pass" or "grpc_pass");
            // Where a setting for the whole site belongs. Without a main file each site gets its own.
            var places = all.Where(d => d.Name == "http").ToList() is { Count: > 0 } h ? h : main ? [] : servers.Where(Answers).ToList();
            void Setting(string check, string title, string why, Risk risk, string lines, string manual) { if (places.Count == 0) return; var edits = places.Select(p => Into(p, lines)).OfType<Edit>().ToList(); bool ready = edits.Count == places.Count; Put(check, title, why, risk, ready ? edits : [], ready ? null : manual); }

            // Speed of the page.
            if (Nowhere("gzip")) Setting("compression", "Send pages compressed", "Text, scripts and styles go out at full size. Compressed they are usually less than a third, so pages open faster on a phone. Skip it if something in front of nginx already compresses.", Risk.Check, "gzip on;\ngzip_vary on;\ngzip_proxied any;\ngzip_min_length 1024;\ngzip_types text/plain text/css application/json application/javascript text/javascript application/xml image/svg+xml;", "Add gzip on, with gzip_types for text, scripts and styles");
            static bool Secure(Directive l) => l.Name == "listen" && l.Args.Any(a => a.Text == "ssl");
            var slow = servers.Where(s => s.Own("listen").Any(Secure) && !s.Own("listen").Any(l => l.Args.Any(a => a.Text is "http2" or "quic")) && s.Near("http2")?.Line != "on").SelectMany(s => s.Own("listen").Where(Secure)).ToList();
            if (slow.Count > 0 && every.All(d => d.Name != "http2" && !(d.Name == "listen" && d.Args.Any(a => a.Text == "http2"))))
                Put("http2", "Use HTTP/2", "The browser loads files over a few separate connections. With HTTP/2 it loads them together over one. This form works in old and new versions of nginx. From 1.25.1 on, nginx prefers the line http2 on; and writes a warning for this one.", Risk.Check, [.. slow.Select(l => At(l.Args[^1].End, l.Args[^1].End, " http2"))], null);
            if (servers.Any(s => (s.Near("root") is not null || s.All.Any(d => d.Name == "root")) && !s.Own("location").Any(l => l.Line == "/" && l.Own("proxy_pass").Any())) && Nowhere("expires") && !every.Any(d => d.Name == "add_header" && d.Args.FirstOrDefault()?.Text.Equals("Cache-Control", StringComparison.OrdinalIgnoreCase) == true))
                Put("browser-cache", "Let browsers keep files", "Nothing tells the browser how long a file stays good, so it asks again for scripts, styles and images on later visits.", Risk.Check, [], "Add a location for files that have a version or a hash in their name, with expires 1y. Keep pages themselves on no-cache");
            var cold = all.Where(d => d.Name == "upstream" && d.Body is not null && !d.Own("keepalive").Any() && d.Args.Count > 0 && every.Any(p => p.Name == "proxy_pass" && Regex.IsMatch(p.Line, $@"^https?://{Regex.Escape(d.Args[0].Text)}(/|$)", RegexOptions.None, Limit))).Select(d => d.Args[0].Text).ToList();
            if (cold.Count > 0) Put("upstream-connections", "Keep connections to the application open", $"Older versions of nginx open a new connection to {List(cold)} for every request. That costs time on each one, and under load the machine can run out of ports.", Risk.Check, [], "Add keepalive 32 to the upstream, and proxy_http_version 1.1 with proxy_set_header Connection \"\" where it is used. Leave locations for WebSockets as they are");

            // Security.
            var old = all.Where(d => d.Name == "ssl_protocols" && d.Args.Any(a => a.Text is "SSLv2" or "SSLv3" or "TLSv1" or "TLSv1.1")).ToList();
            if (old.Count > 0) Put("old-tls", "Stop accepting old encryption", "TLS 1.0 and 1.1 have known weaknesses, and browsers stopped using them in 2020. Very old devices can no longer connect.", Risk.Check, [.. old.Select(d => At(d.Args[0].Start, d.Args[^1].End, "TLSv1.2 TLSv1.3"))], null);
            if (Nowhere("server_tokens")) Setting("server-version", "Do not show the version of nginx", "Every answer names the exact version, which tells an attacker which known holes to try.", Risk.Safe, "server_tokens off;", "Add server_tokens off");
            var lists = all.Where(d => d.Name == "autoindex" && d.Line == "on").ToList();
            if (lists.Count > 0) Put("folder-listing", "Do not show the list of files", "Anyone can see every file in the folder, also the ones that no page links to. Keep it if this is a public download folder.", Risk.Check, [.. lists.Select(d => At(d.Args[0].Start, d.Args[0].End, "off"))], null);
            var leak = all.Where(d => d.Name == "location" && d.Args.Count > 0 && (d.Args.Count == 1 || d.Args[0].Text == "^~") && d.Args[^1].Text is { Length: > 1 } p && p[0] == '/' && !p.EndsWith('/') && d.Own("alias").Any(a => a.Line.EndsWith('/'))).ToList();
            if (leak.Count > 0) Put("path-escape", "Close the way out of the folder", $"{List(leak.Select(d => d.Args[^1].Text))} has no slash at the end, but its alias has one. A request such as {leak[0].Args[^1].Text}../ then reaches files next to the folder.", Risk.Check, [.. leak.Select(d => At(d.Args[^1].Start, d.Args[^1].End, d.Args[^1].Text + "/"))], null);
            var free = all.Where(d => d.Name == "proxy_pass" && Regex.IsMatch(d.Line, @"^(https?://)?\$\{?(arg_|http_|cookie_|host\b)", RegexOptions.None, Limit)).ToList();
            if (free.Count > 0) Put("open-proxy", "Fix the address behind the site", $"The visitor chooses where the request goes ({List(free.Select(d => d.Line))}). A stranger can use the server to reach systems inside your network.", Risk.Decide, [], "Write the name of the application, or choose it with a map that lists the allowed names");
            var turn = all.Where(d => d.Name is "return" or "rewrite" && d.Args.Count > 1).SelectMany(d => d.Args.Skip(1)).Where(a => Regex.IsMatch(a.Text, @"\$\{?(document_)?uri\b", RegexOptions.None, Limit)).ToList();
            if (turn.Count > 0) Put("redirect-text", "Send redirects with the address as it came", "This variable holds the decoded address. A link with a hidden line break in it can add headers to the answer, such as a cookie.", Risk.Check, [.. turn.Select(a => { string q = text[a.Start..a.End]; return At(a.Start, a.End, Regex.Replace(q, @"\$(document_)?uri\b(\$is_args\$args|\?\$(args|query_string))?|\$\{(document_)?uri\}", "$$request_uri", RegexOptions.None, Limit)); })], null);
            // A block with its own add_header line loses all lines of the blocks around it.
            var lost = all.Where(d => d.Name == "location" && d.Own("add_header").Any() && Above(d) is { Count: > 0 } up && up.Any(n => d.Own("add_header").All(o => !n.Equals(o.Args.FirstOrDefault()?.Text, StringComparison.OrdinalIgnoreCase))) && !d.Own("include").Any()).ToList();
            static List<string> Above(Directive d) { for (var p = d.Parent; p is not null; p = p.Parent) if (p.Own("add_header").Any()) return [.. p.Own("add_header").Select(o => o.Args.FirstOrDefault()?.Text ?? "").Where(n => SafetyHeader.IsMatch(n))]; return []; }
            if (lost.Count > 0) Put("lost-headers", "Give all pages the safety headers", $"{List(lost.Select(d => d.Line))} {(lost.Count == 1 ? "has its" : "have their")} own add_header line, and nginx then drops {List(Above(lost[0]))} there without a warning.", Risk.Check, [], "Repeat the safety headers in these locations, or keep them in one file and include it");
            static bool Port(Directive s, string port) => s.Own("listen").Any(l => l.Args.Count > 0 && Regex.IsMatch(l.Args[0].Text, $@"(^|:){port}$", RegexOptions.None, TimeSpan.FromSeconds(1)));
            var names = every.Where(d => d.Name == "server" && d.Body is not null && (Port(d, "443") || d.Own("listen").Any(Secure))).SelectMany(d => d.Own("server_name").SelectMany(n => n.Args.Select(a => a.Text))).Where(n => n is not ("_" or "")).ToHashSet();
            var plain = servers.Where(s => Port(s, "80") && !Port(s, "443") && Answers(s) && s.Own("server_name").SelectMany(n => n.Args).Any(a => names.Contains(a.Text)) && !s.All.Any(d => d.Name is "return" or "rewrite" && (d.Line.Contains("https://") || d.Line.Contains("$scheme")))).ToList();
            if (plain.Count > 0) Put("plain-http", "Send visitors to the encrypted site", $"{List(plain.Select(Name))} answers on both addresses. Without encryption others on the same network can read passwords and cookies.", Risk.Check, [], "Replace the locations on port 80 with: return 301 https://$host$request_uri; and keep the one for /.well-known/acme-challenge/ if you have it");
            var told = all.Where(d => d.Name is "proxy_set_header" or "set" or "fastcgi_param" or "add_header" && d.Args.Count == 2).ToList(); var secrets = Hidden(told.Select(d => (d.Args[0].Text.Replace('-', '_'), d.Args[1].Text)));
            if (secrets.Count > 0 || RealKey.IsMatch(text)) Put("secret-in-code", "Take the secret out of the code", (secrets.Count > 0 ? $"{List(secrets)} stands in the file as readable text" : "The file contains a text with the shape of a real key") + ", also in the history of the project.", Risk.Check, [], "Keep it in a file that is not in git and include it, and replace the old value");

            // Logs.
            var silent = all.Where(d => d.Name == "access_log" && d.Line == "off" && d.Parent!.Name is "" or "http" or "server" || d.Name == "error_log" && d.Line.StartsWith("/dev/null")).ToList();
            if (silent.Count > 0) Put("site-logs", "Keep the logs of the site", $"{(silent.Any(d => d.Name == "error_log") ? "Errors are" : "Requests are")} thrown away. After a failure or a break-in there is nothing to look at.", Risk.Decide, [], "Remove the line, and turn logs off only for the health check");
        }
    }
}
