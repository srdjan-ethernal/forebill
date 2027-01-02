using System.Globalization;
using System.Text;
using Forebill.Cli;
using Forebill.Estimation;
using Forebill.Hcl;
using Forebill.Loading;
using Forebill.Pricing;

// Exit codes: 0 fine, 1 the input could not be read, 2 a rule in forebill.hcl blocks the change.
const string Help = """
    forebill: AI-first improvement of infrastructure code, before you apply it

    Reads Terraform, OpenTofu, Terragrunt, CloudFormation, CDK and SAM output, ARM
    templates, Pulumi previews, Kubernetes manifests, plan files and state files.

    Improve
      review <path> [--area <name>]   what to improve: cost, speed, network, interface,
                                      reliability, logs, security and delivery
      review <folder> --apply         write the improvements into the code
      review <folder> --since <commit>
                                      only what a change adds or solves. --strict
                                      ends with code 2 when it adds a problem
      promise <path> [<percent>]      how much uptime you can promise, what would raise it,
                                      and how much data a bad day can take
      twins <path> <path>             what differs between two environments, such as
                                      staging and production. Or one folder with
                                      two --var-file
      brief <path>                    the three things to do first, in plain words
      ready <path>                    can it go live? Eight questions, answered from the
                                      code. --strict ends with code 2 on a no
      impact <path> [part]            what stops when one part stops, and which parts
                                      the most others need
      suspect <folder> <part>         what changed before it stopped: commits to the part
                                      and to all that it needs. --since <commit> that
                                      still worked
      who <folder> [part]             whom to ask about each part, from git
      runbook <path>                  a page for the night when something stops: where to
                                      look, in which order, and how it comes back
      tour <path>                     a page for a new colleague: what is here, how to
                                      start it, how a change gets out, whom to ask
      steps <path>                    all improvements in steps, one pull request each
      tell <folder> --since <commit>  what a change does, in plain words, ready for a
                                      pull request
      release <folder> --since <commit>
                                      how to release a change: what to do before, in
                                      which order, what to watch, and the way back
      age <folder>                    since when each problem is there, and which
                                      commit brought it
      progress <folder>               open problems in each of the last commits
      explain <path> <check>          one problem in plain words, from a language model
      accept <folder> <address>/<check> --reason "..." [--until <date>]
                                      keep a problem on purpose. The reason is
                                      written into forebill.hcl
      log <folder>                    every change that Forebill wrote, and when

    Cost
      estimate <path> [<path>...]     what it costs each month
      diff <old> <new>                what a change does to the cost
      diff plan.json                  the same, from one plan
      diff <folder> --since <commit>  compare with an older version in git
      top <path>                      the most expensive resources
      history <folder>                the cost of every commit that changed the folder
      dashboard <root>                one web page for all projects: cost, open
                                      problems by area and accepted risks

    Pay less
      fix <folder> [--apply]          cheaper settings, written into the code
      fit <path> --budget <amount>    the least risky changes that reach a budget
      commit <path>                   one-year commitments that cannot lose money
      regions <path>                  the same project in other regions

    Look ahead
      try <path> --set <address>.<setting>=<value>[,<value>...]
                                      what other values cost, without changing the code
      forecast <path> [--growth <%>]  the bill of each coming month
      grow <path> [--users <n>]       the bill at 2, 5, 10 and 100 times the traffic
      limits <path>                   the highest bill that the code allows
      calendar <path>                 price rises that are already known

    Ask
      ask <path> "<question>"         language models on this computer choose the command

    Set up
      init <folder>                   write a forebill.hcl to start from
      learn <path> --bill <file.csv>  usage and discounts from a real AWS or FOCUS bill
      modules fetch <folder>          download the modules that the code names
      checks                          all built-in checks
      supported [<text>]              resource types that have prices
      doctor                          check prices and tools on this machine
      prices update <region>          fetch fresh list prices
      prices update rates             fetch fresh exchange rates
      prices find <text>              look up a price and its SKU

    Connect
      comment <path> [<new>]          write the result into a pull request
      notify <path> [<new>]           send the result to Slack or Teams
      mcp                             server for AI assistants
      lsp                             server for code editors

    Options
      --format <name>     text, md, json, html, csv, junit, sarif, slack or targets
      --out <file>        write the result to a file
      --details           every price line with its SKU
      --by <name>         group by module, service, region, file or tag:<name>
      --config <file>     default: forebill.hcl in the folder
      --var-file <file>   variable values, can be repeated
      --region <region>   used when the code does not name one
      --currency <code>   such as EUR
      --risk safe|check   how far --apply may go (default safe)
      --untrusted         ignore forebill.hcl in the folder, for code from strangers

    Prices ship with the program. Only "prices update", "modules fetch", "comment"
    and "notify" use the network. "ask", "brief", "explain", "promise", "ready",
    "release", "runbook", "steps", "suspect", "tell", "tour", "twins" and "comment" use servers on this computer, if they run:
    FOREBILL_MODEL for money (default http://127.0.0.1:8080) and
    FOREBILL_GENERAL_MODEL for the other areas (default http://127.0.0.1:8081).
    """;

Console.OutputEncoding = new UTF8Encoding(false);
try { return await Execute(args); }
catch (Exception e) when (e is HclException or UserError or NoModelException or IOException or UnauthorizedAccessException or ArgumentException or FormatException) { return Fail(e.Message); }
catch (HttpRequestException e) { return Fail($"the download failed: {e.Message}"); }
catch (TaskCanceledException) { return Fail("the download took too long"); }

static int Fail(string m) { Console.Error.WriteLine("error: " + m); return 1; }

static async Task<int> Execute(string[] args)
{
    var o = Options.Read(args);
    if (o.Help || o.Rest.Count == 0) { Console.WriteLine(Help); return 0; }
    string command = o.Rest[0]; var paths = o.Rest.Skip(1).ToList();
    switch (command)
    {
        case "prices": return await Prices(paths, o.Region == "" ? "us-east-1" : o.Region);
        case "mcp": return await Mcp.Run();
        case "lsp": return Lsp.Run();
        case "doctor": return Doctor();
        case "checks": foreach (var (id, text) in Fixes.Catalog) Console.WriteLine($"{id,-18} {"cost",-12} {text}"); foreach (var (id, c) in Fixes.Improvements) Console.WriteLine($"{id,-18} {c.Area.ToString().ToLowerInvariant(),-12} {c.Text}"); Console.WriteLine("\nTurn one into a rule in forebill.hcl:  check \"gp3\" { level = \"block\" }"); return 0;
        case "supported":
            foreach (var (cloud, types) in Estimator.Supported) { var hit = types.Where(t => paths.Count == 0 || t.Contains(paths[0])).ToList(); if (hit.Count == 0) continue; Console.WriteLine($"{cloud} ({hit.Count})"); foreach (var t in hit) Console.WriteLine("  " + t); }
            return 0;
        case "modules" when paths is ["fetch", var folder]: return await Modules.Fetch(folder, Session.Settings(folder, o).DefaultRegion ?? (o.Region == "" ? "us-east-1" : o.Region), o.VarFiles);
        case "init": return Init(paths, o);
        case "log": return Output(Journal.Read(paths.Count == 0 ? "." : paths[0]), o);
        case "dashboard": return Output(Dashboard.Build(paths.Count == 0 ? "." : paths[0], o), o with { Out = o.Out ?? "forebill-dashboard.html" });
    }
    if (command == "ask")
    {
        if (paths.Count < 2) throw new UserError("ask needs a folder and a question");
        var project = Session.Open(paths[0], o); string context = Ask.Describe(project.Estimate, project.Region); if (o.Details) Console.WriteLine(context + "\n");
        var (chosen, say) = await Ask.Choose(paths[0], context, string.Join(' ', paths.Skip(1)));
        if (chosen is null) { Console.WriteLine(say); return 0; }
        if (chosen[0] != "prices") chosen = [.. chosen, .. o.Untrusted ? ["--untrusted"] : Array.Empty<string>(), .. o.Config is { } file ? ["--config", file] : Array.Empty<string>(), .. o.Region != "" ? ["--region", o.Region] : Array.Empty<string>(), .. o.Currency is { } money ? ["--currency", money] : Array.Empty<string>(), .. o.VarFiles.SelectMany(v => new[] { "--var-file", v })];
        Console.WriteLine($"> forebill {string.Join(' ', chosen.Select(x => x.Contains(' ') ? $"\"{x}\"" : x))}\n"); return await Execute(chosen);
    }
    if (command == "twins")
    {
        bool values = paths.Count == 1 && o.VarFiles.Count == 2; if (!values && paths.Count != 2) throw new UserError("twins needs two folders, or one folder and two --var-file");
        Session One(int i) { var x = Session.Open(values ? paths[0] : paths[i], values ? o.With(o.VarFiles[i]) : o); return x.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } wrong ? throw new UserError($"{x.Path}: {wrong.Message}") : x; }
        string Called(int i) => values ? Path.GetFileNameWithoutExtension(o.VarFiles[i]) : Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths[i]))) is var n && Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths[1 - i]))) == n ? paths[i] : n;
        var a = One(0); var b = One(1); var twins = Twins.Of(Called(0), a.Project, a.Files, Called(1), b.Project, b.Files);
        if (o.Format == "json") return Output(System.Text.Json.JsonSerializer.Serialize(twins.Gaps.Select(g => new { kind = g.Kind.ToString().ToLowerInvariant(), part = g.Part, setting = g.Setting, left = g.Left, right = g.Right }), new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n", o);
        return Output((await twins.InWords()).Text(), o);
    }
    if (paths.Count == 0) throw new UserError($"{command} needs a folder or a file. Try --help");

    var s = Session.Open(command is "explain" or "accept" or "impact" or "suspect" or "who" or "promise" ? paths[0] : paths[^1], o);
    Report.Use(s.Config);
    switch (command)
    {
        case "estimate" when paths.Count > 1: return Several(paths, o);
        case "estimate" or "diff" or "comment" or "notify":
        {
            Comparison? diff = null; Drift? drift = null; Tell? tell = null;
            if (command == "diff" || paths.Count > 1 || o.Since is not null)
            {
                var from = o.Since is { } since ? History.Load(paths[^1], since, s.Region) : paths.Count >= 2 ? Files.Load(paths[0], s.Region, o.VarFiles) : null;
                var before = from?.Project ?? s.Project.Before ?? throw new UserError("diff needs two folders, one plan file, or --since <commit>");
                if (before.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } broken) throw new UserError($"the old version could not be read: {broken.Message}");
                var old = Estimator.Run(before, s.Config); diff = Comparison.Of(old, s.Estimate);
                if (command == "comment" && from?.Files is not null && s.Files is not null) { s.Config.WholeHistory = true; drift = Drift.Of(Fixes.Improve(old, s.Config, from.Files), Fixes.Improve(s.Estimate, s.Config, s.Files)); tell = await Tell.Compare(diff, drift, from.Files, s.Files).InWords(); }
            }
            var fixes = Fixes.Find(s.Estimate, s.Config, s.Files); var rules = Policy.Check(s.Estimate, s.Config, diff, fixes, s.Files);
            if (command == "comment") { await Post.Comment(o.Platform, o.Repo, o.Pr, o.Tag, Report.Markdown(s.Estimate, fixes, rules, diff, drift, tell)); Console.WriteLine("The comment is written."); }
            else if (command == "notify") { await Post.Notify(Report.As("slack", s.Estimate, fixes, rules, diff)); Console.WriteLine("The message is sent."); }
            else
            {
                string text = Report.As(o.Format, s.Estimate, fixes, rules, diff, o.Details);
                if (o.By is { } by && o.Format == "text") text = Table([by, "low", "expected", "high"], Analysis.Group(s.Estimate, by).Select(g => new[] { g.Name, Report.Usd(g.Total.Low), Report.Usd(g.Total.Expected), Report.Usd(g.Total.High) })) + "\n" + Report.PriceNote(s.Estimate) + "\n";
                else if (o.Format == "text" && o.Details) { var tips = Fixes.Advice(s.Project, s.Config); if (tips.Count > 0) text += "\nWorth a look:\n" + string.Concat(tips.Select(t => $"  {t.Address}: {t.Text}\n")); }
                Output(text, o);
            }
            // A file that could not be read means the total is wrong, so this must not pass a pipeline.
            if (s.Project.Diagnostics.Any(d => d.Severity == Severity.Error)) return 1;
            return rules.Any(v => v.Blocks) ? 2 : 0;
        }
        case "top":
            return Output(o.Format == "targets" ? Report.As("targets", s.Estimate, [], [], null) : Table(["resource", "expected", "share"], s.Estimate.Resources.Where(r => r.Lines.Count > 0).OrderByDescending(r => r.Total.Expected).Take(o.Count ?? 10).Select(r => new[] { r.Resource.Address, Report.Usd(r.Total.Expected), s.Estimate.Total.Expected == 0 ? "" : $"{r.Total.Expected / s.Estimate.Total.Expected * 100:0}%" })), o);
        case "fix": return Fix(s, o);
        case "review": return Review(s, o);
        case "brief":
        {
            if (s.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } wrong) throw new UserError(wrong.Message);
            var found = Fixes.Improve(s.Estimate, s.Config, s.Files).Concat(Fixes.Find(s.Estimate, s.Config, s.Files)).ToList(); var habits = Habits.Of(Journal.Checks(s.Path), s.Config); return Output(Brief.Text(await Brief.Make(found, null, habits), found.Count, habits) + habits.Tips(), o);
        }
        case "ready":
        {
            if (s.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } wrong) throw new UserError(wrong.Message);
            var ready = await Ready.Of(Fixes.Improve(s.Estimate, s.Config, s.Files), s.Estimate, s.Config, s.Files).InWords(); Output(ready.Text(), o); return o.Strict && ready.Blocked ? 2 : 0;
        }
        case "steps":
        {
            if (s.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } wrong) throw new UserError(wrong.Message);
            return Output(Piece.Text(await Piece.InWords(Piece.Of([.. Fixes.Improve(s.Estimate, s.Config, s.Files), .. Fixes.Find(s.Estimate, s.Config, s.Files)], s.Path, Habits.Of(Journal.Checks(s.Path), s.Config)))), o);
        }
        case "tell":
        {
            return Output((await History.Since(s, o.Since ?? throw new UserError("tell needs a folder in git and --since <commit>")).InWords()).Text(), o);
        }
        case "impact":
        {
            if (s.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } wrong) throw new UserError(wrong.Message);
            var map = Map.Of(s.Project, s.Files); var open = Fixes.Improve(s.Estimate, s.Config, s.Files);
            if (o.Format == "mermaid") return Output(map.Mermaid(open) is { Length: > 0 } drawing ? drawing : throw new UserError("the code names no connection between parts, so there is nothing to draw"), o);
            if (paths.Count > 1) { var part = map.Find(paths[^1]) ?? throw new UserError($"{paths[^1]} is not one part of this project. Without a name, impact lists them all"); return Output(map.Text(part.Name, open), o); }
            if (map.Parts.Count == 0) return Output("The code names no parts of a system.\n", o);
            return Output(Table(["part", "needed by", "weak places"], map.Ranked(open).Select(x => new[] { Map.Plain(x.Part.Name), x.Users == 0 ? "" : $"{x.Users}", string.Join(", ", x.Weak.Select(f => f.Check).Distinct()) })) + Map.Note, o);
        }
        case "runbook":
        {
            if (s.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } wrong) throw new UserError(wrong.Message);
            return Output(await Runbook.Make(Map.Of(s.Project, s.Files), Fixes.Improve(s.Estimate, s.Config, s.Files), true, null, Trail.Names(s)), o);
        }
        case "promise":
        {
            if (s.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } wrong) throw new UserError(wrong.Message);
            decimal? want = paths.Count < 2 ? null : decimal.TryParse(paths[1].TrimEnd('%'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= 50 and <= 100 ? n : throw new UserError($"{paths[1]} is not a promise. Write a percentage such as 99.9");
            return Output((await Promise.Of(s.Project, s.Files).InWords()).Text(want), o);
        }
        case "tour":
        {
            if (s.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } wrong) throw new UserError(wrong.Message);
            return Output(await Tour.Make(Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(s.Path))), Map.Of(s.Project, s.Files), Fixes.Improve(s.Estimate, s.Config, s.Files), s.Files, true, null, Trail.Names(s)), o);
        }
        case "suspect":
        {
            if (paths.Count < 2) throw new UserError("suspect needs a folder and the part that stopped, such as: forebill suspect . db");
            return Output(await Trail.Suspect(s, paths[^1], o.Since, o.Count ?? 10, true), o);
        }
        case "who":
        {
            var list = Trail.Who(s, paths.Count > 1 ? paths[^1] : null); if (list.Count == 0) return Output("Git knows no changes to the parts of this project.\n", o);
            return Output(Table(["part", "people", "ask first", "last change"], list.Select(x => new[] { Map.Plain(x.Name), $"{x.List.Count}", string.Join(", ", x.List.Take(3).Select(p => p.Name)), x.Last })) + (list.Count(x => x.List.Count == 1) is > 0 and var alone ? $"\n{(alone == 1 ? "1 part was" : $"{alone} parts were")} only ever changed by one person. Show {(alone == 1 ? "it" : "them")} to somebody else before that person is on holiday.\n" : "") + "\nThis counts changes in git. It does not say who works well or much.\n", o);
        }
        case "release":
            return Output((await History.Release(s, o.Since ?? throw new UserError("release needs a folder in git and --since <commit>, the version that runs now")).InWords()).Text(), o);
        case "age":
        {
            var (list, read) = History.Ages(s.Path, o.Count ?? 50, s.Region, s.Config); if (list.Count == 0) return Output("No problem is open in the last commit.\n", o);
            string text = Table(["since", "commit", "days", "serious", "problem", "where", "came with"], list.Select(a => new[] { a.Came?.Date ?? "older", a.Came?.Commit ?? "", a.Came is { } c ? $"{Math.Max(0, s.Config.Today.DayNumber - DateOnly.ParseExact(c.Date, "yyyy-MM-dd").DayNumber)}" : "", Fixes.Serious(a.Fix) ? "yes" : "", Cut(a.Fix.Title, 48), Cut(a.Fix.Address, 44), a.Came is { } q ? Cut(q.Subject, 40) : "" }));
            static string Cut(string t, int most) => t.Length > most ? t[..(most - 3)] + "..." : t;
            return Output(text + $"\n{(read == 1 ? "1 commit was" : $"{read} commits were")} read. --count reads more. Changes that are not committed are not in this list.\n", o);
        }
        case "progress":
        {
            var list = History.Problems(s.Path, o.Count ?? 15, s.Region, s.Config); if (list.Count == 0) throw new UserError("no version in git could be read"); static int Serious(IEnumerable<Fix> l) => l.Count(Fixes.Serious);
            string text = Table(["commit", "date", "open", "serious", "added", "solved", "subject"], list.AsEnumerable().Reverse().Select(h => new[] { h.Commit, h.Date, $"{h.Open.Count}", $"{Serious(h.Open)}", h.Change is null ? "" : $"{h.Change.Added.Count}", h.Change is null ? "" : $"{h.Change.Solved.Count}", h.Subject.Length > 60 ? h.Subject[..57] + "..." : h.Subject }));
            int a = list[0].Open.Count, b = list[^1].Open.Count; text += list.Count == 1 ? "\nThere is only one version so far.\n" : $"\n{(b < a ? $"{a - b} fewer" : b > a ? $"{b - a} more" : "The same number of")} open {(Math.Abs(a - b) == 1 ? "problem" : "problems")} than {list.Count - 1} {(list.Count == 2 ? "commit" : "commits")} ago.\n".Replace("The same number of open problems than", "The same number of open problems as");
            return Output(text + "All versions are read with the checks of today, so every difference comes from the code. Database migrations are not counted.\n", o);
        }
        case "explain":
        {
            if (paths.Count < 2) throw new UserError("explain needs a folder and a check, such as: forebill explain . open-port");
            var hit = Named(s, paths[^1]); var e = await Explain.Make(hit[0], Explain.Code(hit[0], s.Estimate, s.Files));
            return Output(Explain.Text(hit[0], e) + (hit.Count > 1 ? $"\n{hit.Count - 1} more like this. Name one with <address>/<check>, such as {hit[1].Address}/{hit[1].Check}\n" : ""), o);
        }
        case "accept":
        {
            if (paths.Count < 2 || s.Files is null) throw new UserError("accept needs a folder and the problem, such as: forebill accept . docker-compose.yml/open-port --reason \"Only on my laptop\"");
            var hit = Named(s, paths[^1]); if (hit.Count > 1) throw new UserError($"{hit.Count} problems fit. Name one of them: {string.Join(", ", hit.Take(6).Select(f => $"{f.Address}/{f.Check}"))}");
            if (o.Until < s.Config.Today) throw new UserError("--until must be a day that is still to come");
            string file = o.Config ?? Path.Combine(s.Path, Config.FileName), next = Policy.Accept(File.Exists(file) ? File.ReadAllText(file) : "", hit[0], o.Reason ?? throw new UserError("accept needs --reason \"...\""), o.Until); Config.Parse(next, file);
            File.WriteAllText(file, next); Console.WriteLine($"Accepted: {hit[0].Address}, {hit[0].Title}{(o.Until is { } end ? $", until {end:yyyy-MM-dd}" : ", without an end date. --until <date> brings it back later")}. Written into {file}"); return 0;
        }
        case "fit":
        {
            var r = Analysis.Fit(s.Estimate, s.Config, (o.Budget ?? throw new UserError("fit needs --budget <amount>")) / Report.Rate, s.Files);
            var b = new StringBuilder(r.Steps.Count == 0 ? "Nothing has to change.\n" : "");
            foreach (var f in r.Steps) b.Append($"{Report.Usd(f.Saving.Expected),10} a month  {f.Address}: {f.Title}  [{f.Risk.ToString().ToLowerInvariant()}]\n            {f.Why}\n{(f.Manual is null ? "" : $"            {f.Manual}\n")}");
            b.Append($"\n{Report.Usd(r.Before)} -> {Report.Usd(r.After)} a month. {(r.Reached ? "This meets the budget." : "This is the lowest that the known changes reach. The budget is not met.")}\n");
            Output(b.ToString(), o); return r.Reached ? 0 : 2;
        }
        case "grow":
        {
            var steps = Analysis.Grow(s.Estimate, [1, 2, 5, 10, 100], o.Users);
            string text = Table(o.Users is null ? ["traffic", "a month"] : ["traffic", "users", "a month", "per user"], steps.Select(g => o.Users is null ? new[] { $"x{g.Factor}", Report.Usd(g.Total) } : [$"x{g.Factor}", Report.Short(o.Users.Value * g.Factor), Report.Usd(g.Total), (g.PerUser!.Value * Report.Rate).ToString("0.0000", CultureInfo.InvariantCulture) + " " + Report.Currency]));
            foreach (var g in steps) if (g.AtLimit.Count > 0) { text += $"\nAt x{g.Factor} these reach the scaling limit in the code: {string.Join(", ", g.AtLimit)}\n"; break; }
            return Output(text + "\nMachines without a scaling limit stay as they are, even if they could not carry that traffic.\n", o);
        }
        case "forecast":
        {
            int n = Math.Min(o.Count ?? 12, 60); decimal? budget = o.Budget ?? s.Config.Budgets.Where(b => b.Monthly is not null && b.Match is null && b.Module is null && b.Tag is null).Min(b => b.Monthly);
            var list = Analysis.Forecast(s.Project, s.Config, n, o.Growth);
            string text = Table(["month", "a month", "what happens"], list.Select(m => new[] { m.First.ToString("yyyy-MM"), Report.Usd(m.Total), m.Events.Count == 0 ? "" : m.Events[0] + (m.Events.Count > 1 ? $" (and {m.Events.Count - 1} more)" : "") }));
            text += $"\n{Report.Usd(list.Sum(m => m.Total))} for these {n} months{(o.Growth > 0 ? $", with traffic that grows {o.Growth:0.##}% a month" : ", with the traffic of today. Use --growth <percent> for more")}.\n";
            if (budget is { } most) text += list.FirstOrDefault(m => m.Total > most) is { } over ? $"The budget of {Report.Usd(most)} is passed in {over.First:yyyy-MM}.\n" : $"The budget of {Report.Usd(most)} is enough for all of them.\n";
            return Output(text, o);
        }
        case "try":
        {
            if (o.Sets.Count == 0) throw new UserError("try needs --set <address>.<setting>=<value>[,<value>...]");
            var trials = Analysis.Try(s.Project, s.Config, o.Sets); decimal now = s.Estimate.Total.Expected; int missing = s.Estimate.NotPriced.Count();
            string text = Table(["value", "low", "expected", "high", "change"], trials.Select(t => new[] { t.Label, Report.Usd(t.Estimate.Total.Low), Report.Usd(t.Estimate.Total.Expected), Report.Usd(t.Estimate.Total.High), t.Estimate.NotPriced.Count() > missing ? "no price" : Report.Signed(t.Estimate.Total.Expected - now) }).Prepend(["now", Report.Usd(s.Estimate.Total.Low), Report.Usd(now), Report.Usd(s.Estimate.Total.High), ""]));
            var before = s.Estimate.NotPriced.Select(r => r.Resource.Address).ToHashSet();
            foreach (var t in trials) if (t.Estimate.NotPriced.FirstOrDefault(r => !before.Contains(r.Resource.Address)) is { } bad) text += $"\n{t.Label}: {bad.Resource.Address} has no price. {bad.Reason}\n";
            if (trials.All(t => t.Estimate.Total == s.Estimate.Total)) text += "\nNothing changed. The code may already say this, or the price is the same. If not, check the name of the setting.\n";
            return Output(text + "\nThe code was not changed.\n", o);
        }
        case "regions":
        {
            var list = Analysis.Regions(s.Project, s.Config, Region.All()); if (list.Count == 0) throw new UserError("this needs a project that uses one cloud");
            string now = s.Project.Resources.Where(r => r.Region != "").GroupBy(r => r.Region).OrderByDescending(g => g.Count()).First().Key; decimal here = list.FirstOrDefault(r => r.Region == now)?.Total.Expected ?? 0;
            return Output(Table(["region", "expected", "change", "without a price"], list.Select(r => new[] { r.Region + (r.Region == now ? " (now)" : ""), Report.Usd(r.Total.Expected), r.Region == now ? "" : Report.Signed(r.Total.Expected - here), r.Missing == 0 ? "" : r.Missing.ToString() })) + "\nTraffic between regions and the distance to your users are not part of this. Fetch more regions with: forebill prices update <region>\n", o);
        }
        case "commit":
        {
            var list = Analysis.Commitments(s.Estimate, s.Config); if (list.Count == 0) { Console.WriteLine("Nothing runs all the time and has a commitment price."); return 0; }
            return Output(Table(["resource", "machines", "now", "committed", "saves", "pays back after"], list.Select(c => new[] { c.Address, $"{c.Units:0}", Report.Usd(c.OnDemand), Report.Usd(c.Committed), Report.Usd(c.Saving), $"{c.MonthsToPayBack:0.0} months" })) + $"\nTogether {Report.Usd(list.Sum(c => c.Saving))} a month for one year, nothing paid in advance. Only machines that run at the lowest point are counted. If you may remove them before they pay back, do not commit.\n", o);
        }
        case "limits":
        {
            var (most, items) = Analysis.Exposure(s.Estimate);
            var b = new StringBuilder($"The limits in the code, and the usual account limit for Lambda, allow at most {Report.Usd(most)} a month. Expected: {Report.Usd(s.Estimate.Total.Expected)}.\n\n");
            foreach (var i in items.Where(i => i.Most is not null)) b.Append($"  {Report.Usd(i.Most!.Value),10}  {i.Address}, {i.Name.ToLowerInvariant()}. {i.Why}\n");
            var free = items.Where(i => i.Most is null).ToList(); if (free.Count > 0) { b.Append("\nWithout any limit in the code:\n"); foreach (var i in free) b.Append($"  {i.Address}, {i.Name.ToLowerInvariant()}\n"); }
            return Output(b.ToString(), o);
        }
        case "calendar":
        {
            var list = Analysis.Calendar(s.Project, s.Config, o.Count ?? 24);
            if (list.Count == 0) { Console.WriteLine($"No known price rise in the next {o.Count ?? 24} months."); return 0; }
            return Output(Table(["from", "resource", "why", "more a month"], list.Select(r => new[] { r.From.ToString("yyyy-MM-dd"), r.Address, r.What, Report.Signed(r.PerMonth) })), o);
        }
        case "history":
        {
            var list = History.Read(paths[0], o.Count ?? 20, s.Region, s.Config);
            return Output(Table(["commit", "date", "a month", "change", "subject", "most changed"], list.AsEnumerable().Reverse().Select(h => new[] { h.Commit, h.Date, Report.Usd(h.Estimate.Total.Expected), h.Change is null ? "" : Report.Signed(h.Change.Delta.Expected), h.Subject.Length > 50 ? h.Subject[..47] + "..." : h.Subject, h.Change?.Changes.FirstOrDefault()?.Address ?? "" })) + "\nAll versions use today's prices, so every difference comes from the code.\n", o);
        }
        case "learn":
        {
            using var f = File.OpenText(o.Bill ?? throw new UserError("learn needs --bill <file.csv>"));
            var (items, months) = RealBill.Read(f); var r = RealBill.Compare(s.Estimate, items, months);
            Console.Error.WriteLine($"The bill covers {r.Months:0.0} months, {Report.Usd(r.Paid)} a month. {Report.Usd(r.Matched)} of it belongs to prices in this code. You pay {r.Discount:0.#}% less than the list price.");
            if (r.NotInCode.Count > 0) { Console.Error.WriteLine("\nPaid for, but not in this code:"); foreach (var x in r.NotInCode.Take(15)) Console.Error.WriteLine($"  {Report.Usd(x.Paid),10}  {x.Service}"); }
            Console.Error.WriteLine("\nPut this into forebill.hcl. Usage that is already written there is not checked against the bill.\n"); return Output(RealBill.ToConfig(r), o);
        }
        default: throw new UserError($"unknown command {command}. Try --help");
    }
}

static List<Fix> Named(Session s, string name)
{
    if (s.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } wrong) throw new UserError(wrong.Message);
    var found = Brief.Rank(Fixes.Improve(s.Estimate, s.Config, s.Files).Concat(Fixes.Find(s.Estimate, s.Config, s.Files))).Where(f => name == f.Check || name == $"{f.Address}/{f.Check}" || name == f.Id).ToList();
    return found.Count > 0 ? found : throw new UserError($"{name} was not found in this project. See the problems with: forebill review {s.Path} --format json");
}

static int Several(List<string> paths, Options o)
{
    var rows = new List<string[]>(); decimal total = 0; int code = 0;
    foreach (var p in paths)
    {
        var s = Session.Open(p, o); Report.Use(s.Config); var rules = Policy.Check(s.Estimate, s.Config, null, Fixes.Find(s.Estimate, s.Config, s.Files), s.Files);
        int blocks = rules.Count(r => r.Blocks); total += s.Estimate.Total.Expected;
        bool broken = s.Project.Diagnostics.Any(d => d.Severity == Severity.Error); if (broken) code = 1; else if (blocks > 0 && code == 0) code = 2;
        rows.Add([p, Report.Usd(s.Estimate.Total.Low), Report.Usd(s.Estimate.Total.Expected), Report.Usd(s.Estimate.Total.High), broken ? "could not be read" : blocks > 0 ? $"{blocks} blocked" : ""]);
    }
    rows.Add(["Total", "", Report.Usd(total), "", ""]);
    Output(Table(["project", "low", "expected", "high", ""], rows), o); return code;
}

static int Fix(Session s, Options o)
{
    if (s.Files is null) throw new UserError("fix needs a folder with code");
    if (s.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } broken) throw new UserError(broken.Message);
    var all = Fixes.Find(s.Estimate, s.Config, s.Files);
    foreach (var f in all)
    {
        Console.WriteLine($"{Report.Usd(f.Saving.Expected),9} a month  {f.Address}: {f.Title}  [{f.Risk.ToString().ToLowerInvariant()}]\n           {f.Why}");
        foreach (var e in f.Edits) Console.WriteLine($"           {e.File}:{e.Line}  {(e.Old == "" ? "add" : e.Old + " ->")} {e.New.Trim()}");
        if (f.Manual is not null) Console.WriteLine($"           {f.Manual}");
    }
    if (all.Count == 0) { Console.WriteLine("Nothing cheaper was found."); return 0; }
    var picked = Fixes.Pick(all.Where(f => f.Edits.Count > 0), o.Risk == "check" ? Risk.Check : Risk.Safe);
    if (!o.Apply) { Console.WriteLine($"\nNothing was changed. --apply writes {picked.Count} of {all.Count} ({o.Risk})."); return 0; }
    return Write(s, picked, o);
}

static int Write(Session s, List<Fix> picked, Options o)
{
    var updated = Fixes.Rewrite(s.Files!, picked); var project = Source.Load(updated, s.Region, o.VarFiles);
    // Nothing is written that Forebill itself can no longer read.
    if (project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } broken) throw new UserError($"nothing was written, because the new code could not be read: {broken.Message}");
    var after = Estimator.Run(project, s.Config);
    foreach (var (name, text) in updated.Where(u => s.Files!.GetValueOrDefault(u.Key) != u.Value))
    {
        // Downloaded copies of other people's modules are not ours to change.
        if (name.StartsWith(".terraform/") || name.StartsWith(".forebill/")) continue;
        string full = Path.Combine(s.Path, name); bool added = !s.Files!.ContainsKey(name);
        // A new file never takes the place of one that is there but was not read.
        if (added && File.Exists(full)) { Console.WriteLine($"\nleft {name} as it is, because it is already there"); continue; }
        if (added) Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(full))!);
        File.WriteAllText(full, text); Console.WriteLine($"\n{(added ? "added" : "wrote")} {name}");
    }
    Journal.Write(s.Path, picked);
    Console.WriteLine($"{(picked.Count == 1 ? "1 change" : $"{picked.Count} changes")}. Expected cost: {Report.Usd(s.Estimate.Total.Expected)} -> {Report.Usd(after.Total.Expected)} a month. See them with: forebill log {s.Path}");
    return 0;
}

static int Review(Session s, Options o)
{
    if (!Fixes.TryArea(o.Area, out var area)) throw new UserError($"--area must be all, {string.Join(", ", Enum.GetNames<Area>().Select(n => n.ToLowerInvariant()))}");
    if (s.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } broken) throw new UserError(broken.Message);
    s.Config.WholeHistory = o.Since is not null;
    var all = Fixes.Improve(s.Estimate, s.Config, s.Files).Concat(Fixes.Find(s.Estimate, s.Config, s.Files)).Where(f => area is null || f.Area == area).ToList();
    if (o.Strict && o.Since is null) throw new UserError("--strict needs --since <commit>");
    if (o.Since is { } since)
    {
        if (o.Apply) throw new UserError("--apply writes into the whole folder. Use it without --since");
        if (s.Files is null) throw new UserError("--since needs a folder in git");
        var old = History.Load(s.Path, since, s.Region); if (old.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } bad) throw new UserError($"the old version could not be read: {bad.Message}");
        var was = Estimator.Run(old.Project, s.Config); var drift = Drift.Of([.. Fixes.Improve(was, s.Config, old.Files).Concat(Fixes.Find(was, s.Config, old.Files)).Where(f => area is null || f.Area == area)], all);
        Output(o.Format switch { "json" => Report.Json(s.Estimate, drift.Added, [], null), "text" => Report.Change(drift), _ => throw new UserError("review --since writes text or json") }, o); return o.Strict && drift.Added.Count > 0 ? 2 : 0;
    }
    if (!o.Apply) return Output(o.Format == "json" ? Report.Json(s.Estimate, all, [], null) : Report.Review(all) + Habits.Of(Journal.Checks(s.Path), s.Config).Tips(), o);
    if (s.Files is null) throw new UserError("review --apply needs a folder with code");
    var picked = Fixes.Pick(all.Where(f => f.Edits.Count > 0), o.Risk == "check" ? Risk.Check : Risk.Safe);
    if (picked.Count == 0) { Console.WriteLine($"Nothing can be written with --risk {o.Risk}."); return 0; }
    Console.Write(Report.Review(picked, false)); return Write(s, picked, o);
}

static int Init(List<string> paths, Options o)
{
    string dir = paths.Count == 0 ? "." : paths[0], file = Path.Combine(dir, Config.FileName);
    if (File.Exists(file)) throw new UserError($"{file} is already there");
    var s = Session.Open(dir, o); var b = new StringBuilder("# Settings for Forebill. Everything here is optional.\n\n");
    b.Append(CultureInfo.InvariantCulture, $"budget {{\n  monthly = {Math.Ceiling(s.Estimate.Total.Expected * 1.2m / 10) * 10:0}\n  level   = \"warn\"\n}}\n");
    var used = s.Estimate.Resources.SelectMany(r => r.Lines.Where(l => l.Basis == Basis.Assumed && l.UsageKey is not null).Select(l => (r.Resource, l.UsageKey))).DistinctBy(x => (x.Resource.Declaration, x.UsageKey)).GroupBy(x => x.Resource.Declaration).ToList();
    if (used.Count > 0) b.Append("\n# Replace the assumptions with what you know. A single number, [low, high] or [low, expected, high].\n");
    foreach (var g in used)
    {
        b.Append($"usage \"{g.Key}\" {{\n");
        foreach (var (r, key) in g) if (UsageDefaults.For(r.Type, key!) is { } d) b.Append(CultureInfo.InvariantCulture, $"  {key} = [{d.Value.Low:0.##}, {d.Value.Expected:0.##}, {d.Value.High:0.##}] # {d.Label}, {d.Unit}\n");
        b.Append("}\n");
    }
    File.WriteAllText(file, b.ToString()); Console.WriteLine($"wrote {file}"); return 0;
}

static int Doctor()
{
    Console.WriteLine($"forebill {typeof(Session).Assembly.GetName().Version?.ToString(3)}");
    var today = DateTime.UtcNow;
    foreach (var r in Region.All())
    {
        var b = PriceBook.ForRegion(r)!; int days = DateTime.TryParse(b.Published, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? (int)(today - d).TotalDays : 0;
        Console.WriteLine($"  {Clouds.Of(r).Name(),-13} {r,-16} {b.Count,6} prices from {b.Published}{(days > 60 ? $", {days} days old. Run: forebill prices update {r}" : "")}");
    }
    Console.WriteLine($"  exchange rates from {Rates.Date}\n  own prices: {PriceBook.UserFolder}");
    foreach (var tool in new[] { "git", "terraform", "tofu", "terragrunt", "helm" }) Console.WriteLine($"  {tool}: {(Found(tool) ? "found" : "not found, only needed for some inputs")}");
    return 0;
    static bool Found(string tool) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(p => p != "" && (File.Exists(Path.Combine(p, tool)) || File.Exists(Path.Combine(p, tool + ".exe"))));
}

static int Output(string text, Options o)
{
    if (o.Out is null) { Console.Write(text); return 0; }
    File.WriteAllText(o.Out, text); Console.WriteLine($"wrote {o.Out}"); return 0;
}

static string Table(string[] head, IEnumerable<string[]> rows)
{
    var all = rows.Prepend(head).ToList(); var w = head.Select((_, i) => all.Max(r => r[i].Length)).ToArray(); var b = new StringBuilder();
    bool Right(int i) => all.Skip(1).All(r => r[i] == "" || r[i][0] is '$' or '€' or '£' or '+' or '-' || char.IsAsciiDigit(r[i][0])) && i > 0;
    foreach (var r in all) b.Append(string.Join("  ", r.Select((c, i) => Right(i) ? c.PadLeft(w[i]) : c.PadRight(w[i]))).TrimEnd()).Append('\n');
    return b.ToString();
}

static async Task<int> Prices(List<string> rest, string region)
{
    if (rest is ["update", .. var which] && which.Count > 0)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        string folder = Environment.GetEnvironmentVariable("FOREBILL_BOOKS") ?? PriceBook.UserFolder; Directory.CreateDirectory(folder);
        foreach (var r in which)
        {
            if (r == "rates") { File.WriteAllText(Path.Combine(folder, "rates.json"), await Rates.DownloadAsync(http)); Console.WriteLine("Exchange rates of the European Central Bank are saved."); continue; }
            Console.WriteLine($"Reading public {Clouds.Of(r).Name()} prices for {r}.{(Clouds.Of(r) == Cloud.Aws ? " The EC2 file is large, so this takes a few minutes." : "")}");
            var book = await Clouds.BuildAsync(http, r, m => Console.WriteLine("  " + m));
            string path = Path.Combine(folder, r + ".json.gz"), temp = path + ".tmp";
            using (var f = File.Create(temp)) book.Write(f);
            File.Move(temp, path, true);
            Console.WriteLine($"{book.Count} prices, published {book.Published}, saved to {path}");
        }
        return 0;
    }
    if (rest is ["find", var text])
    {
        var book = PriceBook.ForRegion(region) ?? throw new UserError($"there are no prices for {region}. Run: forebill prices update {region}");
        foreach (var p in book.All.Where(p => p.Key.Contains(text, StringComparison.OrdinalIgnoreCase)).OrderBy(p => p.Key).Take(60)) Console.WriteLine($"{p.Key,-44} {Report.UnitPrice(p.First),-16} SKU {p.Sku}");
        return 0;
    }
    throw new UserError("use: prices update <region>, or prices find <text>");
}
