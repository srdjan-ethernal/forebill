using System.Text.RegularExpressions;

namespace Forebill.Estimation;

/// <summary>Checks of Dockerfiles. They read the text and never build it.</summary>
public static partial class Fixes
{
    /// <summary>One instruction with its place in the file. Lines that end with \ belong together.</summary>
    sealed record Step(string Text, int Start, int End);

    static List<Step> Steps(string text)
    {
        var list = new List<Step>(); int at = 0;
        while (at < text.Length)
        {
            int start = at, end; bool more = false; var words = new List<string>();
            do
            {
                int eol = text.IndexOf('\n', at); end = eol < 0 ? text.Length : eol; string line = text[at..end].TrimEnd('\r', ' ', '\t'); at = end + 1; bool note = line.TrimStart().StartsWith('#');
                if (!note) { more = line.EndsWith('\\'); words.Add(line.TrimEnd('\\').Trim()); }
            } while (more && at < text.Length);
            string all = string.Join(' ', words.Where(w => w != "")); if (all == "") continue;
            while (end > start && char.IsWhiteSpace(text[end - 1])) end--; list.Add(new(all, start, end));
        }
        return list;
    }

    static void Image(string path, string text, IReadOnlyDictionary<string, string> files, Found put, Func<int, int, string, Edit> at)
    {
        var steps = Steps(text); string nl = text.Contains("\r\n") ? "\r\n" : "\n"; bool scripts = steps.Any(s => s.Text.Contains("<<"));
        var stages = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var moving = new List<string>(); string last = ""; bool user = false, all = false, slow = false, everything = false; int from = 0; Edit? order = null;
        for (int i = 0; i < steps.Count; i++)
        {
            string s = steps[i].Text;
            if (Regex.Match(s, @"^FROM\s+(?:--\S+\s+)*(\S+)(?:\s+AS\s+(\S+))?", Ro, Limit) is { Success: true } f)
            {
                last = f.Groups[1].Value; user = all = false; from = i; string tail = last.Split('/')[^1];
                if (!stages.Contains(last) && last != "scratch" && !last.Contains('$') && !last.Contains('@') && (!tail.Contains(':') || tail.EndsWith(":latest"))) moving.Add(last);
                if (f.Groups[2].Success) stages.Add(f.Groups[2].Value);
            }
            else if (Regex.IsMatch(s, @"^USER\s", Ro, Limit)) user = true;
            else if (Regex.IsMatch(s, @"^(COPY|ADD)\s+(?!--from)(--\S+\s+)*\.\/?\s", Ro, Limit)) all = everything = true;
            else if (all && Regex.IsMatch(s, @"^RUN\b.*\b(npm (ci|install|i)\b|yarn( install)?\s*$|pnpm (i|install)\b|pip3? install\b.*-r|dotnet restore|bundle install|composer install|go mod download)", Ro, Limit))
            {
                slow = true;
                // Only the plain pair is turned around: copy everything, and install from one known file right after it.
                // "npm ci && npm run build" is split, because only the first half can stand before the code.
                string raw = text[steps[i].Start..steps[i].End]; int cut = raw.IndexOf("&&", StringComparison.Ordinal); string rest = ""; if (cut > 0 && !raw.Contains('\n')) { rest = $"{nl}RUN {raw[(cut + 2)..].Trim()}"; raw = raw[..cut].TrimEnd(); s = raw; }
                string need = Regex.IsMatch(s, @"^RUN npm (ci|install)( --?[\w=-]+)*$", RegexOptions.None, Limit) ? "package*.json" : Regex.IsMatch(s, @"^RUN pip3? install( --?[\w=-]+)* -r requirements\.txt$", RegexOptions.None, Limit) ? "requirements.txt" : "";
                if (need != "" && order is null && Regex.IsMatch(steps[i - 1].Text, @"^COPY \. \.\/?$", RegexOptions.None, Limit))
                    order = at(steps[i - 1].Start, steps[i].End, $"COPY {need} ./{nl}{raw}{nl}{text[steps[i - 1].Start..steps[i - 1].End]}{rest}");
            }
        }
        if (moving.Count > 0) put("image-tag", "Name the version of the base image", $"{string.Join(", ", moving.Distinct())} can be a different image tomorrow, so the same code can build into something else.", Risk.Check, [], "Write a version after the name, such as node:24-alpine");
        if (slow) put("image-layers", "Install packages before copying the code", "Every change in the code makes Docker install all packages again." + (order is null ? "" : " Check it if installing runs a script of your own, or if there is more than one package folder."), Risk.Check, order is null ? [] : [order], order is null ? "Copy only the package files first, install, then copy the rest" : null);

        var end = steps.Skip(from).ToList(); int start = end.FindIndex(s => Regex.IsMatch(s.Text, @"^(CMD|ENTRYPOINT)\b", Ro, Limit));
        if (last != "" && !user && !Regex.IsMatch(last, "nonroot|distroless|chainguard|scratch|chiseled", Ro, Limit) && !stages.Contains(last))
        {
            // These images already have a user without rights. Low ports are left to a person, because not every machine lets such a user open them.
            string name = Regex.IsMatch(last, @"^(docker\.io/)?(library/)?node:", RegexOptions.None, Limit) ? "node" : Regex.IsMatch(last, @"^mcr\.microsoft\.com/dotnet/(aspnet|runtime|runtime-deps):(8|9|1\d)\.", RegexOptions.None, Limit) ? "$APP_UID" : "";
            bool low = end.Any(s => Regex.Match(s.Text, @"^EXPOSE\s+(\d+)", Ro, Limit) is { Success: true } p && int.Parse(p.Groups[1].Value) < 1024), write = name != "" && start >= 0 && !low && !scripts;
            put("image-user", "Do not run as root", "A break-in to the application would own the whole container." + (write ? " The image already has a user without rights. If the program writes files, give it a folder that belongs to that user." : ""), Risk.Check, write ? [at(end[start].Start, end[start].Start, $"USER {name}{nl}")] : [], write ? null : "Add a USER line before the start command");
        }
        // Many projects have a Dockerfile for development next to the real one.
        if (!Regex.IsMatch(path, @"dev|local|test", Ro, Limit) && end.LastOrDefault(s => Regex.IsMatch(s.Text, @"^(CMD|ENTRYPOINT)\b", Ro, Limit)) is { } run)
        {
            string words = Regex.Replace(run.Text, @"^\w+\s+|[\[\]"",']+", " ", Ro, Limit);
            if (Regex.Match(Regex.Replace(words, @"\s+", " ").Trim(), @"\b(nodemon|ng serve|next dev|nuxt dev|webpack serve|(npm|yarn|pnpm)( run)? dev|flask run|manage\.py runserver|artisan serve|dotnet (watch|run)|uvicorn .*--reload)(?![\w:.-])", Ro, Limit) is { Success: true } dev)
                put("dev-server", "Start the program the way it is meant for visitors", $"\"{(dev.Value.Contains("--reload") ? "uvicorn --reload" : dev.Value)}\" is made for working on the code. It is slower, uses more memory and can show the inside of the program when something fails.", Risk.Check, [], "Build the program in the image and start the built version, or use a production server such as gunicorn");
        }
        // Written without brackets, the command runs inside a shell.
        if (!scripts && end.LastOrDefault(s => Regex.IsMatch(s.Text, @"^CMD\b", Ro, Limit)) is { } cmd && Regex.Match(cmd.Text, @"^CMD\s+([\w./:@-]+(?: [\w./:=@-]+)*)$", Ro, Limit) is { Success: true } plain && !steps.Any(s => Regex.IsMatch(s.Text, @"^SHELL\b", Ro, Limit)) && !end.Any(s => Regex.IsMatch(s.Text, @"^ENTRYPOINT\b", Ro, Limit)) && !Regex.IsMatch(last, "windows|nanoserver", Ro, Limit))
            put("image-stop", "Let the program hear the stop signal", "The command runs inside a shell, and many shells do not pass the signal on. Docker then waits ten seconds and kills the program in the middle of its work.", Risk.Check, [at(cmd.Start, cmd.End, $"CMD [{string.Join(", ", plain.Groups[1].Value.Split(' ').Select(w => $"\"{w}\""))}]")], null);
        // The list of files to leave out can stand next to the Dockerfile or in a folder above it.
        if (everything && !files.Keys.Any(k => k == path + ".dockerignore" || k.EndsWith(".dockerignore") && (k == ".dockerignore" || k.EndsWith("/.dockerignore") && path.StartsWith(k[..^".dockerignore".Length]))))
            put("image-context", "Keep private files out of the image", "The whole folder is copied and nothing says what to leave out. An .env file with passwords and the history in .git would end up in the image, for everyone who can download it. Take a line out of the list if your build needs that file.", Risk.Check, [Ignore(path, text, files)], null);
    }

    // What a database answers when it is ready. Names are those of the official images.
    static readonly (Regex Image, string Test)[] Ready =
    [
        (Known("postgres|postgis|timescaledb(-ha)?|pgvector"), "[\"CMD-SHELL\", \"pg_isready -U $${POSTGRES_USER:-postgres}\"]"), (Known("mysql"), "[\"CMD\", \"mysqladmin\", \"ping\", \"-h\", \"127.0.0.1\"]"), (Known("mariadb"), "[\"CMD\", \"mariadb-admin\", \"ping\", \"-h\", \"127.0.0.1\"]"),
        (Known("redis"), "[\"CMD\", \"redis-cli\", \"ping\"]"), (Known("valkey"), "[\"CMD\", \"valkey-cli\", \"ping\"]"), (Known("rabbitmq"), "[\"CMD\", \"rabbitmq-diagnostics\", \"-q\", \"ping\"]"),
    ];
    static Regex Known(string names) => new($@"(^|/)({names})(:|@|$)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
