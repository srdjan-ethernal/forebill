using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Forebill.Estimation;

/// <summary>Checks of Docker Compose files.</summary>
public static partial class Fixes
{
    static readonly Regex ComposeName = new(@"^(docker-)?compose([.-][^/]*)?\.ya?ml$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    public static bool IsCompose(string path) => ComposeName.IsMatch(path.Split('/')[^1]);
    /// <summary>Files that are checked as text. They have no price of their own.</summary>
    public static bool IsText(string path) => IsPage(path) || IsDockerfile(path) || IsPipeline(path) || IsCompose(path) || IsNginx(path) || IsMigration(path);

    static readonly Dictionary<int, string> DataPorts = new() { [5432] = "PostgreSQL", [3306] = "MySQL", [1433] = "SQL Server", [27017] = "MongoDB", [6379] = "Redis", [9200] = "Elasticsearch", [11211] = "Memcached", [5672] = "RabbitMQ", [15672] = "the RabbitMQ console", [2375] = "Docker" };

    static void Compose(string path, string text, Found put)
    {
        var y = new YamlStream(); try { y.Load(new StringReader(text)); } catch (Exception e) when (e is YamlException or ArgumentException) { return; }
        if (y.Documents.Count != 1 || y.Documents[0].RootNode is not YamlMappingNode root) return;
        var services = Entries(Node(root, "services")).Where(s => s.Value is YamlMappingNode).Select(s => (s.Key, Body: (YamlMappingNode)s.Value)).ToList(); if (services.Count == 0) return;
        static string List(IEnumerable<string> names) { var l = names.Distinct().ToList(); return string.Join(", ", l.Take(4)) + (l.Count > 4 ? $" and {l.Count - 4} more" : ""); }

        var moving = Moving(services.Where(s => Node(s.Body, "build") is null).Select(s => Str(s.Body, "image")));
        if (moving.Count > 0) put("image-tag", "Name the version of the images", $"{List(moving)} can be a different program after the next pull, and there is nothing to go back to.", Risk.Check, [], "Write a version after the name, such as redis:8.2");

        var secrets = Hidden(services.SelectMany(s => Node(s.Body, "environment") is YamlSequenceNode q ? q.Children.OfType<YamlScalarNode>().Select(v => (v.Value ?? "").Split('=', 2)).Where(p => p.Length == 2).Select(p => (p[0], p[1])) : Entries(Node(s.Body, "environment")).Select(e => (e.Key, (e.Value as YamlScalarNode)?.Value ?? ""))));
        if (secrets.Count > 0 || RealKey.IsMatch(text)) put("secret-in-code", "Take the secret out of the code", (secrets.Count > 0 ? $"{List(secrets)} stands in the file as readable text" : "The file contains a text with the shape of a real key") + ", also in the history of the project.", Risk.Check, [], "Keep it in an .env file that is not in git, or under secrets, and replace the old value");

        var free = services.Where(s => Str(s.Body, "privileged") == "true").Select(s => s.Key).ToList(); var socket = services.Where(s => Items(s.Body, "volumes").Any(v => (v is YamlScalarNode x ? x.Value ?? "" : Str(v, "source")).Split(':')[0].EndsWith("/docker.sock"))).Select(s => s.Key).ToList();
        if (free.Count + socket.Count > 0) put("pod-privileged", "Take the rights of the whole machine away", $"{List(free.Concat(socket))} {(free.Concat(socket).Distinct().Count() == 1 ? "controls" : "control")} the machine{(free.Count == 0 ? " through the Docker socket" : "")}. A break-in to the container is a break-in to everything next to it.", Risk.Decide, [], free.Count > 0 ? "Remove privileged, and give only the rights that are needed with cap_add" : "Remove the socket, or put a proxy in front of it that only allows reading");

        var open = new List<string>(); var close = new List<Edit>(); bool all = true;
        foreach (var port in services.SelectMany(s => Items(s.Body, "ports")))
        {
            if (port is YamlScalarNode p && Regex.Match(p.Value ?? "", @"^(0\.0\.0\.0:)?\d+:(\d+)(/tcp)?$", RegexOptions.None, Limit) is { Success: true } m && DataPorts.TryGetValue(int.Parse(m.Groups[2].Value), out var what))
            {
                int at = (int)p.Start.Index + (p.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted ? 1 : 0); int end = at + m.Groups[1].Length; open.Add(what);
                close.Add(new(path, (int)p.Start.Line, at, end, text[at..end], "127.0.0.1:"));
            }
            else if (port is YamlMappingNode && Str(port, "published") != "" && Str(port, "host_ip") == "" && int.TryParse(Str(port, "target"), out int target) && DataPorts.TryGetValue(target, out what)) { open.Add(what); all = false; }
        }
        if (open.Count > 0) put("open-port", "Close the database port to other machines", $"The port of {List(open)} is open on every address of the machine, and Docker goes around the usual firewall rules. Containers in this file reach each other without it. Programs on the same machine still can.", Risk.Check, all ? close : [], all ? null : "Add host_ip: 127.0.0.1 to the port, or remove it");

        // A second file, such as compose.prod.yml, only adds to the first one. What is missing there says nothing.
        if (!Regex.IsMatch(path.Split('/')[^1], @"^(docker-)?compose\.ya?ml$", RegexOptions.IgnoreCase, Limit)) return;
        var plain = services.Where(s => s.Body.Style != MappingStyle.Flow && s.Body.Children.Count > 0 && Node(s.Body, "extends") is null && Node(s.Body, "<<") is null).ToList();
        var once = services.SelectMany(s => Entries(Node(s.Body, "depends_on"))).Where(d => Str(d.Value, "condition") == "service_completed_successfully").Select(d => d.Key).ToHashSet();
        var stop = plain.Where(s => Node(s.Body, "restart") is null && Node(s.Body, "deploy") is null && Node(s.Body, "profiles") is null && !once.Contains(s.Key) && !Regex.IsMatch(s.Key + " " + string.Join(' ', Lines(Node(s.Body, "command"))), "migrat|seed|init|setup|test|build|job|backup|cli|tool", Ro, Limit)).ToList();
        if (stop.Count > 0)
        {
            var edits = stop.Select(s => Insert(path, text, s.Body.Children.Keys.First(), "restart: unless-stopped")).OfType<Edit>().ToList();
            put("restart-policy", $"Start {Some(stop.Count, "service", "services")} again after a crash", $"{List(stop.Select(s => s.Key))} {(stop.Count == 1 ? "stays" : "stay")} down after a crash or a restart of the machine, until someone notices.", Risk.Check, edits.Count == stop.Count ? edits : [], edits.Count == stop.Count ? null : "Add restart: unless-stopped to the services that run all the time");
        }
        if (!services.Any(s => Node(s.Body, "logging") is not null) && !Regex.IsMatch(text, @"[&*]logs\b", RegexOptions.None, Limit))
        {
            var top = Insert(path, text, root.Children.Keys.First(), "x-logging: &logs\n  driver: json-file\n  options:\n    max-size: 10m\n    max-file: \"3\"\n"); var edits = plain.Select(s => Insert(path, text, s.Body.Children.Keys.First(), "logging: *logs")).OfType<Edit>().ToList();
            bool ready = top is not null && plain.Count == services.Count && edits.Count == services.Count;
            put("container-logs", "Keep logs from filling the disk", "Docker keeps every line that a container prints, without an end. When the disk is full, everything on the machine stops. This keeps the last 30 MB of each service. Skip it if the machine already limits logs or sends them elsewhere.", Risk.Check, ready ? [top!, .. edits] : [], ready ? null : "Add logging with max-size and max-file to each service");
        }
        var ask = plain.Select(s => (s.Key, s.Body, Ready.FirstOrDefault(r => r.Image.IsMatch(Str(s.Body, "image"))).Test)).Where(s => s.Test is not null && Node(s.Body, "healthcheck") is null).ToList();
        if (ask.Count > 0)
        {
            var edits = ask.Select(s => Insert(path, text, s.Body.Children.Keys.First(), $"healthcheck:\n  test: {s.Test}\n  interval: 10s\n  timeout: 5s\n  retries: 5\n  start_period: 30s")).OfType<Edit>().ToList(); bool ready = edits.Count == ask.Count;
            put("health-check", "Say when the database is ready", $"Docker counts {List(ask.Select(s => s.Key))} as ready as soon as it starts, and does not notice when it stops answering. Services that need it can then wait with depends_on and condition: service_healthy.", Risk.Check, ready ? edits : [], ready ? null : "Add a healthcheck to it");
        }
        var bare = services.Where(s => Regex.IsMatch(Str(s.Body, "image").Split('/')[^1], @"^(postgres|postgis|timescaledb|mysql|mariadb|mongo)(:|$)", Ro, Limit) && Node(s.Body, "volumes") is null && Node(s.Body, "tmpfs") is null && Node(s.Body, "extends") is null && Node(s.Body, "<<") is null).Select(s => s.Key).ToList();
        if (bare.Count > 0) put("database-files", "Keep the data of the database", $"{List(bare)} {(bare.Count == 1 ? "has" : "have")} no named volume. After docker compose down the next start begins with an empty database.", Risk.Decide, [], "Add a named volume for the data folder. Copy the data out first if the database is in use");
        if (services.All(s => Node(s.Body, "mem_limit") is null && Node(s.Body, "deploy.resources.limits.memory") is null && Node(s.Body, "extends") is null && Node(s.Body, "<<") is null)) put("memory-limit", "Limit the memory of each container", "One service with a leak can take all memory of the machine, and then others are stopped too.", Risk.Decide, [], "Add mem_limit to each service. Look at docker stats first to see what they use");
    }
}
