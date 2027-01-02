using System.Globalization;
using System.Text;
using Forebill.Hcl;
using Forebill.Loading;

namespace Forebill.Estimation;

/// <summary>What a proposal improves. Cost is one of eight.</summary>
public enum Area { Cost, Speed, Network, Interface, Reliability, Logs, Security, Delivery }

public static partial class Fixes
{
    /// <summary>The checks that look at everything except the price. Weight 1 comes first.</summary>
    public static readonly IReadOnlyDictionary<string, (Area Area, int Weight, string Text)> Improvements = new Dictionary<string, (Area, int, string)>
    {
        ["scaling-policy"] = (Area.Speed, 1, "Groups of machines that never grow with the traffic"), ["service-scaling"] = (Area.Speed, 2, "Container services with a fixed number of copies"), ["pod-scaling"] = (Area.Speed, 2, "Kubernetes deployments without an autoscaler"), ["database-disk"] = (Area.Speed, 1, "Databases on slow gp2 disks"),
        ["private-path"] = (Area.Network, 1, "Traffic to S3 that takes the detour through a NAT gateway"), ["fast-tls"] = (Area.Network, 2, "Load balancers without TLS 1.3"),
        ["compression"] = (Area.Interface, 1, "Pages and scripts that are sent uncompressed"), ["http3"] = (Area.Interface, 2, "Sites without HTTP/3"), ["http2"] = (Area.Interface, 2, "Web apps without HTTP/2"), ["near-visitors"] = (Area.Interface, 2, "Sites that every visitor loads from one region"),
        ["page-viewport"] = (Area.Interface, 1, "Pages that do not fit a phone screen"), ["page-scripts"] = (Area.Interface, 1, "Scripts that hold back the first paint"), ["page-images"] = (Area.Interface, 2, "Images without a size or a description"), ["page-lazy"] = (Area.Interface, 3, "Images far down the page that load at once"), ["page-language"] = (Area.Interface, 3, "Pages that do not name their language"),
        ["database-backup"] = (Area.Reliability, 1, "Databases without automatic backups"), ["database-standby"] = (Area.Reliability, 2, "Production databases without a standby"), ["database-growth"] = (Area.Reliability, 1, "Database disks that can run full"), ["database-lock"] = (Area.Reliability, 2, "Production databases that one command can delete"),
        ["cache-failover"] = (Area.Reliability, 1, "Caches with a copy that does not take over"), ["restore-point"] = (Area.Reliability, 2, "DynamoDB tables that cannot go back in time"), ["vault-lock"] = (Area.Reliability, 2, "Key vaults that can be erased for good"), ["file-versions"] = (Area.Reliability, 3, "Buckets where an overwritten file is gone"), ["rollback"] = (Area.Reliability, 1, "Container services that keep a broken release"), ["single-copy"] = (Area.Reliability, 2, "Kubernetes deployments with one copy"), ["health-check"] = (Area.Reliability, 1, "Containers that get traffic before they are ready"),
        ["function-logs"] = (Area.Logs, 2, "Functions without a log group in the code"), ["database-logs"] = (Area.Logs, 2, "Databases whose logs stay inside the database"), ["network-logs"] = (Area.Logs, 3, "Networks without flow logs"), ["access-logs"] = (Area.Logs, 3, "Load balancers without access logs"), ["cluster-logs"] = (Area.Logs, 2, "Kubernetes control planes without logs"),
        ["alarm"] = (Area.Logs, 1, "Databases, balancers and functions that fail without an alarm"), ["dashboard"] = (Area.Logs, 1, "Projects without a dashboard"),
        ["open-port"] = (Area.Security, 1, "Admin and database ports that are open to the internet"), ["public-files"] = (Area.Security, 1, "Storage accounts where a container can be made public"), ["old-tls"] = (Area.Security, 1, "Services that still accept TLS 1.0"), ["password-login"] = (Area.Security, 2, "Machines that accept a password"), ["public-database"] = (Area.Security, 1, "Databases with a public address"), ["machine-keys"] = (Area.Security, 2, "Machines that allow the old metadata service"), ["encryption"] = (Area.Security, 2, "Disks and databases that are not encrypted"), ["plain-http"] = (Area.Security, 1, "Load balancers that serve plain HTTP"),
        ["pod-root"] = (Area.Security, 2, "Pods that may run as root"), ["pod-rights"] = (Area.Security, 2, "Pods whose programs may gain rights"), ["pod-privileged"] = (Area.Security, 1, "Containers with all rights of the machine"), ["secret-in-code"] = (Area.Security, 1, "Passwords and keys inside Terraform, manifests, pipelines, Compose files and settings"), ["cluster-rights"] = (Area.Security, 1, "Programs that may do everything in a cluster"),
        ["pod-disruption"] = (Area.Reliability, 2, "Deployments that maintenance can stop completely"), ["memory-limit"] = (Area.Reliability, 2, "Containers that can take all memory of a machine"), ["job-overlap"] = (Area.Reliability, 2, "Scheduled jobs that can run twice at the same time"), ["pod-image"] = (Area.Delivery, 1, "Pods with an image without a version"),
        ["pipeline-rights"] = (Area.Security, 2, "Pipelines whose key may do more than needed"), ["pipeline-input"] = (Area.Security, 1, "Pipelines that run text or code from strangers"), ["action-version"] = (Area.Security, 2, "Actions of others that can change at any time"),
        ["restart-policy"] = (Area.Reliability, 2, "Compose services that stay down after a crash"), ["database-files"] = (Area.Reliability, 1, "Databases in containers without a place for their data"), ["container-logs"] = (Area.Logs, 2, "Containers whose logs can fill the disk"),
        ["server-version"] = (Area.Security, 3, "Web servers that tell their exact version"), ["folder-listing"] = (Area.Security, 2, "Web servers that show the list of files"), ["path-escape"] = (Area.Security, 1, "Web servers that give out files next to a folder"), ["open-proxy"] = (Area.Security, 1, "Web servers that send requests wherever a visitor wants"),
        ["redirect-text"] = (Area.Security, 2, "Redirects that a stranger can add headers to"), ["lost-headers"] = (Area.Security, 2, "Pages that lose the safety headers of the site"), ["plain-http"] = (Area.Security, 1, "Sites that also answer without encryption"), ["browser-cache"] = (Area.Interface, 2, "Sites whose files the browser asks for again"),
        ["upstream-connections"] = (Area.Network, 2, "Web servers that open a new connection for every request"), ["site-logs"] = (Area.Logs, 2, "Sites that throw their logs away"),
        ["data-loss"] = (Area.Reliability, 1, "Database changes that delete data"), ["whole-table"] = (Area.Reliability, 1, "Database changes without WHERE"), ["table-lock"] = (Area.Reliability, 1, "Database changes that stop the site while they run"),
        ["required-column"] = (Area.Delivery, 1, "Database changes that fail when the table has rows"), ["rename-in-use"] = (Area.Delivery, 2, "Renamed columns that the running program still uses"),
        ["debug-logs"] = (Area.Logs, 2, "Programs that log every small step in production"), ["error-details"] = (Area.Security, 2, "Programs that show visitors their inside"), ["unchecked-certificate"] = (Area.Security, 2, "Database connections that accept any certificate"),
        ["open-management"] = (Area.Security, 1, "Management pages of a program that answer to everyone"), ["auto-schema"] = (Area.Reliability, 1, "Programs that change or delete tables when they start"), ["package-updates"] = (Area.Security, 2, "Projects where nobody hears about holes in packages"),
        ["private-files"] = (Area.Security, 1, "Private keys and Terraform state that stand in git"), ["env-file"] = (Area.Security, 2, "Files with passwords that stand in git"),
        ["unwritten-setting"] = (Area.Delivery, 3, "Settings that a program needs and no list names"),
        ["any-host"] = (Area.Security, 3, "Programs that answer to any name"), ["any-origin"] = (Area.Security, 2, "Programs that any web page may call"),
        ["lock-file"] = (Area.Delivery, 2, "Programs without a list of exact package versions"), ["loose-version"] = (Area.Delivery, 2, "Packages that can become any newer version"), ["dev-server"] = (Area.Speed, 2, "Images that start a server made for development"),
        ["image-stop"] = (Area.Reliability, 3, "Containers that are killed in the middle of their work"), ["image-context"] = (Area.Security, 2, "Images that can contain private files"),
        ["old-runs"] = (Area.Delivery, 2, "Pipelines that go on after a newer commit"), ["pipeline-image"] = (Area.Delivery, 2, "Pipelines with a build image without a version"),
        ["job-timeout"] = (Area.Delivery, 2, "Pipeline jobs that can hang for six hours"), ["job-cache"] = (Area.Delivery, 2, "Pipelines that download every package again"), ["image-tag"] = (Area.Delivery, 1, "Images built on a moving version"), ["image-layers"] = (Area.Delivery, 2, "Images that install every package again"), ["image-user"] = (Area.Delivery, 2, "Containers that run as root"),
    };

    /// <summary>One of the problems that the checks put first.</summary>
    public static bool Serious(Fix f) => Improvements.TryGetValue(f.Check, out var c) && c.Weight == 1;

    static readonly HashSet<string> Metered = ["database-logs", "network-logs", "access-logs", "cluster-logs", "file-versions", "restore-point", "near-visitors", "scaling-policy", "service-scaling", "pod-scaling"];

    /// <summary>Everything that would make the project faster, safer or easier to run. The cost of each change is worked out like a saving, so a negative saving is what it costs.</summary>
    public static List<Fix> Improve(Estimate estimate, Config? config = null, IReadOnlyDictionary<string, string>? files = null)
    {
        config ??= new();
        var project = estimate.Project; var res = project.Resources; var result = new List<Fix>();
        var costs = res.ToDictionary(r => r.Address, r => estimate.Resources.First(x => x.Resource == r).Total);
        bool Has(Resource r, string type) => res.Any(o => o.Type == type && Refers(o.Values, r));
        bool Any(string type) => res.Any(o => o.Type == type);
        static Resource Place(string address) => new() { Address = address, Type = "file", Region = "", Values = [] };
        bool Allowed(string check, Resource? r) => !config.Checks.Any(c => c.Id == check && c.Block is null) && !Policy.Exempt(config, check, r);

        // Templates in other formats are read for their price only. A setting that is missing there says nothing.
        foreach (var group in res.Where(r => (r.Native is null || r.Type == "k8s_workload") && r.Declared?.File is not { } or not ['.', 't', 'e', 'r', 'r', ..] and not ['.', 'f', 'o', 'r', 'e', ..]).GroupBy(r => r.Declaration))
        {
            var r = group.First(); var all = group.ToList(); int count = all.Count;
            string name = r.Declaration.Split('.')[^1], local = $"{r.Type}.{name}", prefix = r.Declaration.EndsWith(local) ? r.Declaration[..^local.Length] : "";
            bool single = count == 1 && r.Address == r.Declaration, production = config.IsProduction(r);
            string T(string p) => r.Get(p) as string ?? "";
            bool Off(string p) => r.Get(p) is null or false;
            bool Missing(string p) => r.Get(p) is null or List<object?> { Count: 0 } || r.Get(p) is string { Length: 0 };

            void Put(string check, string title, string why, Risk risk, Money saving, List<Edit> edits, string? manual, List<(string, string, object?)>? changes = null)
            {
                if (Allowed(check, r)) result.Add(new($"{r.Declaration}/{check}", r.Declaration, title, why, risk, saving, edits, manual, changes ?? []) { Area = Improvements[check].Area, Metered = Metered.Contains(check) });
            }
            // Change settings that are already part of the resource.
            void Set(string check, string title, string why, Risk risk, params (string Path, object? Value)[] to)
            {
                var idea = new Idea(check, title, why, risk, [.. to]); var changes = all.SelectMany(x => to.Select(c => (x.Address, c.Path, c.Value))).ToList();
                var (edits, manual) = Edits([.. all.Select(x => (x, idea))], count, files);
                Put(check, title, why, risk, Saving(project, changes, costs, config), edits, manual, changes);
            }
            // Add a block inside the resource.
            void Inside(string check, string title, string why, Risk risk, string text, string path, object? value, string at = "")
            {
                var changes = all.Select(x => (x.Address, path, value)).ToList(); var saving = Saving(project, changes, costs, config);
                if (files is not null && r.Openings.TryGetValue(at, out var open) && files[open.Span.File] is var src && src.IndexOf('\n', open.Inside) is var eol and > 0 && src[open.Inside..eol].Trim() == "")
                {
                    string nl = src[eol - 1] == '\r' ? "\r\n" : "\n";
                    Put(check, title, why, risk, saving, [new(open.Span.File, open.Span.Line, open.Inside, open.Inside, "", nl + string.Join(nl, text.Split('\n').Select(l => l == "" ? l : (at == "" ? "  " : "    ") + l)))], null, changes);
                }
                else Put(check, title, why, risk, saving, [], "Add " + string.Join(" ", text.Split('\n').Select(l => l.Trim())), changes);
            }
            // Write new resources after this one.
            void Add(string check, string title, string why, Risk risk, string text, string inWords, params (string Type, Dictionary<string, object?> Values)[] made)
            {
                Money cost = default; int n = 0;
                foreach (var m in made) cost += Estimator.Price(project, new Resource { Address = $"{m.Type}.new{n++}", Type = m.Type, Region = r.Region, Values = m.Values }, config).Total;
                if (!single || files is null || r.Openings.GetValueOrDefault("") is not { Span.File: { } file } open || !file.EndsWith(".tf") && !file.EndsWith(".tofu")) { Put(check, title, why, risk, default(Money) - cost, [], inWords); return; }
                string src = files[file]; string nl = src.Contains("\r\n") ? "\r\n" : "\n"; int end = open.Span.End;
                Put(check, title, why, risk, default(Money) - cost, [new(file, src[..end].Count(c => c == '\n') + 1, end, end, "", nl + nl + text.Trim().ReplaceLineEndings(nl))], null);
            }
            bool Free(string type, string n) => !res.Any(o => o.Declaration == $"{prefix}{type}.{n}");
            string topic = res.Where(o => o.Type == "aws_sns_topic" && o.Declaration.StartsWith(prefix) && !o.Declaration[prefix.Length..].StartsWith("module.")).ToList() is [var t1] && t1.Address == t1.Declaration ? t1.Declaration[prefix.Length..] : "";
            void Alarm(string id, string title, string why, string space, string metric, string dimension, string value, string stat, string than, decimal limit, int periods, string about)
            {
                bool covered = res.Any(o => o.Type == "aws_cloudwatch_metric_alarm" && (o.Get("metric_name") as string == metric && o.Get("namespace") as string == space && (Refers(o.Values, r) || o.Get("dimensions") is not Dictionary<string, object?> d || d.Values.Any(v => v is Unknown { Ref: null } || v is string s && s == value))));
                if (covered || !Free("aws_cloudwatch_metric_alarm", $"{name}_{id}")) return;
                string send = topic == "" ? "" : $"\n  alarm_actions       = [{topic}.arn]\n  ok_actions          = [{topic}.arn]";
                Add("alarm", title, why + (topic == "" ? " It shows in CloudWatch. For a message, add alarm_actions with an SNS topic." : $" It sends a message to {topic}."), Risk.Safe, $$"""
                    resource "aws_cloudwatch_metric_alarm" "{{name}}_{{id}}" {
                      alarm_name          = "{{name.Replace('_', '-')}}-{{id.Replace('_', '-')}}"
                      alarm_description   = "{{about}}"
                      namespace           = "{{space}}"
                      metric_name         = "{{metric}}"
                      statistic           = "{{stat}}"
                      comparison_operator = "{{than}}"
                      threshold           = {{limit.ToString("0", CultureInfo.InvariantCulture)}}
                      period              = 300
                      evaluation_periods  = {{periods}}
                      treat_missing_data  = "notBreaching"
                      dimensions          = { {{dimension}} = {{value}} }{{send}}
                    }
                    """, $"Add a CloudWatch alarm on {metric} in {space}", ("aws_cloudwatch_metric_alarm", []));
            }

            // Azure names the group and the place in every resource, so new ones take them from this one.
            string place = $"resource_group_name = {local}.resource_group_name";
            void AzureAlert(string id, string title, string why, string space, string metric, string how, int limit, string about)
            {
                if (Missing("resource_group_name") || res.Any(o => o.Type == "azurerm_monitor_metric_alert" && o.Get("criteria.0.metric_name") as string == metric && Refers(o.Get("scopes"), r)) || !Free("azurerm_monitor_metric_alert", $"{name}_{id}")) return;
                string group = res.Where(o => o.Type == "azurerm_monitor_action_group" && o.Address == o.Declaration && o.Declaration.StartsWith(prefix) && !o.Declaration[prefix.Length..].StartsWith("module.")).ToList() is [var g1] ? g1.Declaration[prefix.Length..] : "";
                Add("alarm", title, why + (group == "" ? " It shows in Azure Monitor. For a message, add an action block with an action group." : $" It sends a message to {group}.") + " Azure charges a small amount for each alert rule.", Risk.Safe, $$"""
                    resource "azurerm_monitor_metric_alert" "{{name}}_{{id}}" {
                      name                = "{{name.Replace('_', '-')}}-{{id}}"
                      {{place}}
                      scopes              = [{{local}}.id]
                      description         = "{{about}}"
                      frequency           = "PT5M"
                      window_size         = "PT15M"

                      criteria {
                        metric_namespace = "{{space}}"
                        metric_name      = "{{metric}}"
                        aggregation      = "{{how}}"
                        operator         = "GreaterThan"
                        threshold        = {{limit}}
                      }{{(group == "" ? "" : $"\n\n  action {{\n    action_group_id = {group}.id\n  }}")}}
                    }
                    """, $"Add an azurerm_monitor_metric_alert on {metric}");
            }
            void AzureLogs(string what)
            {
                if (Has(r, "azurerm_monitor_diagnostic_setting")) return;
                string words = "Add an azurerm_monitor_diagnostic_setting that sends allLogs to a Log Analytics workspace", why = $"Errors stay readable after a failure, and alarms can use them. Logs are paid for by the GB.";
                if (res.Where(o => o.Type == "azurerm_log_analytics_workspace" && o.Address == o.Declaration && o.Declaration.StartsWith(prefix) && !o.Declaration[prefix.Length..].StartsWith("module.")).ToList() is [var w] && Free("azurerm_monitor_diagnostic_setting", name))
                    Add("database-logs", $"Keep the logs of the {what}", why, Risk.Check, $$"""
                        resource "azurerm_monitor_diagnostic_setting" "{{name}}" {
                          name                       = "{{name.Replace('_', '-')}}-logs"
                          target_resource_id         = {{local}}.id
                          log_analytics_workspace_id = {{w.Declaration[prefix.Length..]}}.id

                          enabled_log {
                            category_group = "allLogs"
                          }
                        }
                        """, words);
                else Put("database-logs", $"Keep the logs of the {what}", why, Risk.Check, default, [], words);
            }

            void GoogleAlert(string id, string title, string why, string metric, string more, string limit, string about)
            {
                if (res.Any(o => o.Type == "google_monitoring_alert_policy" && Evaluator.Text(o.Get("conditions.0.condition_threshold.0.filter")) is var f && (f == "" || f.Contains(metric))) || !Free("google_monitoring_alert_policy", $"{name}_{id}")) return;
                Add("alarm", title, why + " It shows in Cloud Monitoring. For a message, add notification_channels. Check the current price of alerting.", Risk.Safe, $$"""
                    resource "google_monitoring_alert_policy" "{{name}}_{{id}}" {
                      display_name = "{{name}}: {{about}}"
                      combiner     = "OR"

                      conditions {
                        display_name = "{{about}}"

                        condition_threshold {
                          filter          = "{{more}} AND metric.type = \"{{metric}}\""
                          comparison      = "COMPARISON_GT"
                          threshold_value = {{limit}}
                          duration        = "900s"

                          aggregations {
                            alignment_period   = "300s"
                            per_series_aligner = "ALIGN_MEAN"
                          }
                        }
                      }
                    }
                    """, $"Add a google_monitoring_alert_policy on {metric}");
            }

            switch (r.Type)
            {
                case "google_sql_database_instance":
                    if (!Missing("master_instance_name") || r.Get("settings.0") is null or Unknown) break;
                    bool backups = r.Get("settings.0.backup_configuration.0.enabled") is not (null or false);
                    if (!backups && Missing("settings.0.backup_configuration")) Inside("database-backup", "Keep daily backups", "Google makes no automatic backups when the code does not ask for them. Backups are paid for by the GB.", Risk.Check, "backup_configuration {\n  enabled = true\n}\n", "settings.0.backup_configuration", new List<object?> { new Dictionary<string, object?> { ["enabled"] = true } }, "settings.0");
                    if (production && r.Get("settings.0.availability_type") is null or "ZONAL") Put("database-standby", "A standby in a second zone", "If the zone fails, the standby takes over. Without it, the database is down until the zone is back. The standby about doubles the price of the database.", Risk.Decide, default, [], "Set availability_type = \"REGIONAL\" in settings, with backups and point-in-time recovery turned on");
                    if (r.Get("settings.0.disk_autoresize") is false) Set("database-growth", "Let the disk grow", "The database stops when its disk is full. A disk that has grown cannot shrink again.", Risk.Safe, ("settings.0.disk_autoresize", true));
                    if (production && r.Get("deletion_protection") is false) Set("database-lock", "Protect it from deletion", "Someone has to turn this off before Terraform can delete the database.", Risk.Safe, ("deletion_protection", true));
                    if ((r.Get("settings.0.ip_configuration.0.authorized_networks") as List<object?> ?? []).OfType<Dictionary<string, object?>>().Any(n => n.GetValueOrDefault("value") is "0.0.0.0/0")) Put("public-database", "The whole internet can reach the database", "The rule allows every address, so only the password protects the data.", Risk.Check, default, [], "Allow only the addresses that need it, or use a private address");
                    if (production) GoogleAlert("cpu", "Alarm when the database is overloaded", "Tells you before users notice.", "cloudsql.googleapis.com/database/cpu/utilization", $"resource.type = \\\"cloudsql_database\\\" AND resource.labels.database_id = \\\"${{{local}.project}}:${{{local}.name}}\\\"", "0.8", "processor above 80%");
                    if (production) GoogleAlert("disk", "Alarm when the disk is almost full", "A full disk stops the database.", "cloudsql.googleapis.com/database/disk/utilization", $"resource.type = \\\"cloudsql_database\\\" AND resource.labels.database_id = \\\"${{{local}.project}}:${{{local}.name}}\\\"", "0.9", "disk more than 90% full");
                    break;
                case "google_storage_bucket":
                    if (Missing("public_access_prevention") || T("public_access_prevention") == "inherited")
                    {
                        // The rule may name the bucket in words, so any public rule in the project counts.
                        bool shared = !Missing("website") || res.Any(o => o.Type.StartsWith("google_storage_") && o.Type != "google_storage_bucket" && (Evaluator.Text(o.Get("member")) is "allUsers" or "allAuthenticatedUsers" || o.Get("members") is Unknown || (o.Get("members") ?? o.Get("role_entity")) is List<object?> l && l.Any(x => Evaluator.Text(x).Contains("allUsers") || Evaluator.Text(x).Contains("allAuthenticatedUsers")))) || Any("google_compute_backend_bucket");
                        if (!shared) Set("public-files", "No public files", "Today someone can make this bucket public by mistake. Nothing in this code is public.", Risk.Check, ("public_access_prevention", "enforced"));
                    }
                    if (production && Missing("versioning")) Inside("file-versions", "Keep old versions of files", "An overwritten file can be brought back. Old versions are paid for like any file, so add a lifecycle rule for them.", Risk.Decide, "versioning {\n  enabled = true\n}\n", "versioning", new List<object?> { new Dictionary<string, object?> { ["enabled"] = true } });
                    break;
                case "google_compute_firewall":
                    if ((r.Get("direction") ?? "INGRESS") is not "INGRESS" || r.Get("disabled") is true || r.Get("source_ranges") is not List<object?> sources || !sources.Any(x => x is "0.0.0.0/0" or "::/0")) break;
                    var opened = (r.Get("allow") as List<object?> ?? []).OfType<Dictionary<string, object?>>().Where(d => Evaluator.Text(d.GetValueOrDefault("protocol")) is "tcp" or "all" or "6")
                        .SelectMany(d => d.GetValueOrDefault("ports") is List<object?> { Count: > 0 } l ? l.Where(x => x is not Unknown).Select(x => Evaluator.Text(x).Split('-')) : d.GetValueOrDefault("ports") is Unknown ? [] : [["0", "65535"]]).Where(x => x.All(y => int.TryParse(y, out _))).Select(x => (From: int.Parse(x[0]), To: int.Parse(x[^1]))).ToList();
                    if (Doors.Where(p => opened.Any(x => p.Port >= x.From && p.Port <= x.To)).ToList() is { Count: > 0 } found)
                        Put("open-port", found.Count > 2 ? "Many ports are open to the internet" : $"{string.Join(" and ", found.Select(p => p.Name))} open to the internet", "Machines on the internet look for such ports all day and try passwords.", Risk.Check, default, [], "Allow only your own addresses. For SSH and remote desktop, allow 35.235.240.0/20 and connect through Identity-Aware Proxy");
                    break;
                case "google_compute_subnetwork":
                    if (T("purpose") is not ("" or "PRIVATE")) break;
                    if (Off("private_ip_google_access")) Set("private-path", "A direct path to Google services", "Machines without a public address then reach Cloud Storage and other Google services without the detour through Cloud NAT.", Risk.Safe, ("private_ip_google_access", true));
                    if (production && Missing("log_config")) Inside("network-logs", "Record network connections", "Shows who talked to whom. You need it when a connection fails or something breaks in. This records half of the traffic and is paid for by the GB.", Risk.Check, "log_config {\n  aggregation_interval = \"INTERVAL_5_SEC\"\n  flow_sampling        = 0.5\n}\n", "log_config", new List<object?> { new Dictionary<string, object?> { ["flow_sampling"] = 0.5m } });
                    break;
                case "google_compute_backend_service":
                    if ((r.Get("load_balancing_scheme") ?? "EXTERNAL") is not ("EXTERNAL" or "EXTERNAL_MANAGED") || (r.Get("protocol") ?? "HTTP") is not ("HTTP" or "HTTPS" or "HTTP2")) break;
                    if (Off("enable_cdn")) Put("near-visitors", "Serve pages from a place near each visitor", "Every page, image and script comes from your own machines. Cloud CDN keeps copies close to the visitors.", Risk.Decide, default, [], "Set enable_cdn = true, after you check that pages with personal data are not cached");
                    else if (Missing("compression_mode")) Set("compression", "Compress pages and scripts", "Text files become much smaller, so pages open sooner and less data is paid for.", Risk.Safe, ("compression_mode", "AUTOMATIC"));
                    if (production && Missing("log_config")) Inside("access-logs", "Record every request", "Without access logs you cannot see which address was slow or who called it. They are paid for by the GB.", Risk.Check, "log_config {\n  enable      = true\n  sample_rate = 1\n}\n", "log_config", new List<object?> { new Dictionary<string, object?> { ["enable"] = true } });
                    break;
                case "google_compute_target_https_proxy":
                    if (Missing("ssl_policy")) Put("old-tls", "Refuse old encryption", "Without a policy, Google still accepts TLS 1.0. Programs older than about ten years can no longer connect.", Risk.Check, default, [], "Add a google_compute_ssl_policy with min_tls_version = \"TLS_1_2\" and name it in ssl_policy");
                    break;
                case "google_compute_instance_group_manager" or "google_compute_region_instance_group_manager":
                    bool wide = r.Type.Contains("region"); string scaler = wide ? "google_compute_region_autoscaler" : "google_compute_autoscaler", where = wide ? "region" : "zone";
                    if (Has(r, scaler) || Evaluator.Num(r.Get("target_size")) is not > 0 and var size || Missing(where) || !Free(scaler, name)) break;
                    size = Evaluator.Num(r.Get("target_size"));
                    Add("scaling-policy", "Grow with the traffic", $"The number of machines is fixed, so a busy hour makes every request slower. This keeps the processors near 60% with {size:0} to {size * 2:0} machines. Remove target_size as well, or each apply sets the number back.", Risk.Check, $$"""
                        resource "{{scaler}}" "{{name}}" {
                          name   = "{{name.Replace('_', '-')}}-autoscaler"
                          {{where}} = {{local}}.{{where}}
                          target = {{local}}.id

                          autoscaling_policy {
                            min_replicas    = {{size:0}}
                            max_replicas    = {{size * 2:0}}
                            cooldown_period = 60

                            cpu_utilization {
                              target = 0.6
                            }
                          }
                        }
                        """, $"Add a {scaler} that keeps the processors near 60%");
                    break;
                case "google_container_node_pool":
                    if (Missing("autoscaling") && Evaluator.Num(r.Get("node_count")) > 0) Put("scaling-policy", "Let the cluster add nodes", "The number of nodes is fixed, so new pods wait when the nodes are full.", Risk.Check, default, [], "Replace node_count with an autoscaling block that has min_node_count and max_node_count");
                    break;
                case "azurerm_postgresql_flexible_server" or "azurerm_mysql_flexible_server":
                    bool postgres = r.Type.Contains("postgresql"), burst = T("sku_name").StartsWith("B_"), copy = T("create_mode") == "Replica"; string space = postgres ? "Microsoft.DBforPostgreSQL/flexibleServers" : "Microsoft.DBforMySQL/flexibleServers";
                    if (postgres && Off("auto_grow_enabled")) Set("database-growth", "Let the disk grow", "The database only accepts reads when its disk is almost full. This lets Azure add space by itself. A disk that has grown cannot shrink again.", Risk.Safe, ("auto_grow_enabled", true));
                    if (!copy && production && Missing("high_availability") && T("sku_name") != "")
                    {
                        const string late = "If the zone or the machine fails, a standby takes over. Without it, the database is down until Azure repairs it.";
                        if (burst) Put("database-standby", "A standby in a second zone", late, Risk.Decide, default, [], "Burstable sizes cannot have a standby. Move to a GP_ size first, then add high_availability with mode ZoneRedundant");
                        else Inside("database-standby", "A standby in a second zone", late + " Not every region has zones.", Risk.Decide, "high_availability {\n  mode = \"ZoneRedundant\"\n}\n", "high_availability", new List<object?> { new Dictionary<string, object?> { ["mode"] = "ZoneRedundant" } });
                    }
                    if (production)
                    {
                        AzureAlert("cpu", "Alarm when the database is overloaded", "Tells you before users notice.", space, "cpu_percent", "Average", 80, "Database processor above 80% for 15 minutes");
                        AzureAlert("disk", "Alarm when the disk is almost full", "A full disk stops all writes.", space, "storage_percent", "Average", 90, "More than 90% of the disk is used");
                        AzureLogs("database");
                    }
                    break;
                case "azurerm_mssql_database":
                    if (production && !T("sku_name").StartsWith("DW")) AzureAlert("cpu", "Alarm when the database is overloaded", "Tells you before users notice.", "Microsoft.Sql/servers/databases", "cpu_percent", "Average", 80, "Database processor above 80% for 15 minutes");
                    break;
                case "azurerm_mssql_server" or "azurerm_redis_cache" or "azurerm_storage_account":
                    string tls = r.Type == "azurerm_storage_account" ? "min_tls_version" : "minimum_tls_version", better = r.Type == "azurerm_storage_account" ? "TLS1_2" : "1.2";
                    if (T(tls) is "1.0" or "1.1" or "TLS1_0" or "TLS1_1" || r.Type == "azurerm_redis_cache" && r.Get(tls) is null) Set("old-tls", "Refuse old encryption", "TLS 1.0 and 1.1 have known weaknesses. Programs older than about ten years can no longer connect.", Risk.Check, (tls, better));
                    if (r.Get("non_ssl_port_enabled") is true) Set("plain-http", "Close the port without encryption", "Passwords and data travel in the open. Clients have to use port 6380.", Risk.Check, ("non_ssl_port_enabled", false));
                    if (r.Type != "azurerm_storage_account") break;
                    if (r.Get("https_traffic_only_enabled") is false) Set("plain-http", "Accept only HTTPS", "Files and keys travel unencrypted.", Risk.Check, ("https_traffic_only_enabled", true));
                    if (r.Get("allow_nested_items_to_be_public") is null or true && !res.Any(o => o.Type == "azurerm_storage_container" && o.Get("container_access_type") is "blob" or "container" or Unknown))
                        Set("public-files", "No public containers", "Today anyone with access to the account can make a container public by mistake. No container in this code is public.", Risk.Check, ("allow_nested_items_to_be_public", false));
                    if (production && Missing("blob_properties")) Inside("file-versions", "Bring deleted files back for 7 days", "A deleted or overwritten file can be restored. Deleted files are paid for until the 7 days are over.", Risk.Check, "blob_properties {\n  delete_retention_policy {\n    days = 7\n  }\n}\n", "blob_properties", new List<object?> { new Dictionary<string, object?> { ["delete_retention_policy"] = new List<object?> { new Dictionary<string, object?> { ["days"] = 7m } } } });
                    break;
                case "azurerm_key_vault":
                    if (production && Off("purge_protection_enabled")) Set("vault-lock", "Protect keys from being erased", "Nobody can erase deleted keys before the waiting time is over, not even an administrator. This cannot be turned off again.", Risk.Decide, ("purge_protection_enabled", true));
                    break;
                case "azurerm_service_plan":
                    if (T("sku_name") is var plan && (plan.StartsWith('S') || plan.StartsWith('P')) && !Has(r, "azurerm_monitor_autoscale_setting") && !Missing("resource_group_name") && Free("azurerm_monitor_autoscale_setting", name))
                    {
                        decimal most = Math.Max(1, Evaluator.Num(r.Get("worker_count")) ?? 1);
                        string Rule(string than, int limit, string way) => $"\n    rule {{\n      metric_trigger {{\n        metric_name        = \"CpuPercentage\"\n        metric_resource_id = {local}.id\n        time_grain         = \"PT1M\"\n        statistic          = \"Average\"\n        time_window        = \"PT10M\"\n        time_aggregation   = \"Average\"\n        operator           = \"{than}\"\n        threshold          = {limit}\n      }}\n\n      scale_action {{\n        direction = \"{way}\"\n        type      = \"ChangeCount\"\n        value     = \"1\"\n        cooldown  = \"PT5M\"\n      }}\n    }}\n";
                        Add("scaling-policy", "Grow with the traffic", $"The number of machines is fixed, so a busy hour makes every page slower. This adds machines above 70% processor use, up to {most * 2:0}, and removes them below 30%.", Risk.Check, $"resource \"azurerm_monitor_autoscale_setting\" \"{name}\" {{\n  name                = \"{name.Replace('_', '-')}-autoscale\"\n  {place}\n  location            = {local}.location\n  target_resource_id  = {local}.id\n\n  profile {{\n    name = \"default\"\n\n    capacity {{\n      default = {most:0}\n      minimum = {most:0}\n      maximum = {most * 2:0}\n    }}\n" + Rule("GreaterThan", 70, "Increase") + Rule("LessThan", 30, "Decrease") + "  }\n}", "Add an azurerm_monitor_autoscale_setting for this plan");
                    }
                    break;
                case "azurerm_linux_virtual_machine_scale_set" or "azurerm_windows_virtual_machine_scale_set":
                    if (!Has(r, "azurerm_monitor_autoscale_setting")) Put("scaling-policy", "Grow with the traffic", "The number of machines is fixed, so a busy hour makes every request slower.", Risk.Check, default, [], "Add an azurerm_monitor_autoscale_setting on Percentage CPU");
                    break;
                case "azurerm_linux_virtual_machine":
                    if (r.Get("disable_password_authentication") is false) Put("password-login", "Log in with a key, not a password", "Machines on the internet try passwords all day.", Risk.Decide, default, [], "Add admin_ssh_key and remove disable_password_authentication = false. Terraform replaces the machine");
                    break;
                case "azurerm_kubernetes_cluster":
                    if (r.Get("default_node_pool.0.auto_scaling_enabled") is null or false && r.Get("default_node_pool.0.enable_auto_scaling") is null or false && Missing("default_node_pool.0.max_count")) Put("scaling-policy", "Let the cluster add nodes", "The number of nodes is fixed, so new pods wait when the nodes are full.", Risk.Check, default, [], "Set auto_scaling_enabled, min_count and max_count in default_node_pool");
                    if (production && Missing("oms_agent") && !Has(r, "azurerm_monitor_diagnostic_setting")) Put("cluster-logs", "Record what the control plane does", "Shows who changed what in the cluster, and why a pod was refused.", Risk.Check, default, [], "Add an azurerm_monitor_diagnostic_setting for the cluster with the category kube-audit-admin");
                    break;
                case "azurerm_network_security_group" or "azurerm_network_security_rule":
                    foreach (var d in r.Type == "azurerm_network_security_rule" ? [r.Values] : (r.Get("security_rule") as List<object?> ?? []).OfType<Dictionary<string, object?>>())
                    {
                        IEnumerable<string> Texts(string one, string many) => (d.GetValueOrDefault(many) as List<object?> ?? []).Append(d.GetValueOrDefault(one)).Where(v => v is not null and not Unknown).Select(v => Evaluator.Text(v));
                        if (Evaluator.Text(d.GetValueOrDefault("direction")) != "Inbound" || Evaluator.Text(d.GetValueOrDefault("access")) != "Allow" || Evaluator.Text(d.GetValueOrDefault("protocol")) is not ("Tcp" or "*") || !Texts("source_address_prefix", "source_address_prefixes").Any(x => x is "*" or "Internet" or "0.0.0.0/0" or "Any")) continue;
                        var ranges = Texts("destination_port_range", "destination_port_ranges").Select(x => x == "*" ? ["0", "65535"] : x.Split('-')).Where(x => x.All(y => int.TryParse(y, out _))).Select(x => (From: int.Parse(x[0]), To: int.Parse(x[^1]))).ToList();
                        var hit = Doors.Where(p => ranges.Any(x => p.Port >= x.From && p.Port <= x.To)).ToList(); if (hit.Count == 0) continue;
                        Put("open-port", hit.Count > 2 ? "Many ports are open to the internet" : $"{string.Join(" and ", hit.Select(p => p.Name))} open to the internet", "Machines on the internet look for such ports all day and try passwords.", Risk.Check, default, [], "Allow only your own addresses, or use Azure Bastion instead of a port"); break;
                    }
                    break;
                case "azurerm_mssql_firewall_rule" or "azurerm_postgresql_flexible_server_firewall_rule" or "azurerm_mysql_flexible_server_firewall_rule":
                    if (T("start_ip_address") == "0.0.0.0" && T("end_ip_address") == "255.255.255.255") Put("public-database", "The whole internet can reach the database", "The rule allows every address, so only the password protects the data.", Risk.Check, default, [], "Allow only the addresses that need it, or use a private endpoint");
                    break;
                case "aws_autoscaling_group":
                    if (Evaluator.Num(r.Get("max_size")) > Evaluator.Num(r.Get("min_size")) && !Has(r, "aws_autoscaling_policy") && !Has(r, "aws_autoscaling_schedule"))
                        Add("scaling-policy", "Grow with the traffic", $"The group may have {Evaluator.Text(r.Get("min_size"))} to {Evaluator.Text(r.Get("max_size"))} machines, but nothing in the code ever changes the number. This keeps the processors near 50%.{(r.Get("desired_capacity") is null ? "" : " Remove desired_capacity as well, or each apply sets the number back.")}", Risk.Check, $$"""
                            resource "aws_autoscaling_policy" "{{name}}_cpu" {
                              name                   = "{{name.Replace('_', '-')}}-cpu"
                              autoscaling_group_name = {{local}}.name
                              policy_type            = "TargetTrackingScaling"

                              target_tracking_configuration {
                                target_value = 50

                                predefined_metric_specification {
                                  predefined_metric_type = "ASGAverageCPUUtilization"
                                }
                              }
                            }
                            """, "Add an aws_autoscaling_policy that tracks ASGAverageCPUUtilization");
                    break;
                case "aws_ecs_service":
                    if (!Has(r, "aws_appautoscaling_target") && !Any("aws_appautoscaling_target") && T("scheduling_strategy") != "DAEMON")
                        Put("service-scaling", "Grow with the traffic", "The number of copies is fixed, so a busy hour makes every request slower.", Risk.Check, default, [], "Add an aws_appautoscaling_target and a policy that tracks ECSServiceAverageCPUUtilization");
                    if (Missing("deployment_circuit_breaker") && (r.Get("deployment_controller.0.type") ?? "ECS") is "ECS")
                        Inside("rollback", "Go back when a release fails", "Without this, ECS keeps trying to start a broken release. With it, the last good one comes back by itself.", Risk.Safe, "deployment_circuit_breaker {\n  enable   = true\n  rollback = true\n}\n", "deployment_circuit_breaker", new List<object?> { new Dictionary<string, object?> { ["enable"] = true, ["rollback"] = true } });
                    break;
                case "aws_db_instance":
                    bool replica = !Missing("replicate_source_db"); string engine = T("engine"); var gb = Evaluator.Num(r.Get("allocated_storage"));
                    if ((r.Get("storage_type") is null && r.Get("iops") is null || T("storage_type") == "gp2") && gb is > 0 and < 1000)
                        Set("database-disk", "gp2 disk to gp3", $"This gp2 disk gives {Math.Max(100, gb.Value * 3):0} reads and writes a second, with short bursts above that. gp3 gives 3,000 all the time.", Risk.Check, ("storage_type", "gp3"));
                    if (!replica && (r.Get("backup_retention_period") is null || Evaluator.Num(r.Get("backup_retention_period")) == 0))
                        Set("database-backup", "Keep 7 days of backups", "Terraform turns automatic backups off when the code does not mention them. The first backup can restart the database, so do it in a quiet hour.", Risk.Check, ("backup_retention_period", 7m));
                    if (!replica && production && Off("multi_az"))
                        Set("database-standby", "A standby in a second zone", "If the zone or the machine fails, the standby takes over in about a minute. Without it, the database is down until it is restored.", Risk.Decide, ("multi_az", true));
                    if (gb is > 0 && Missing("max_allocated_storage"))
                        Set("database-growth", "Let the disk grow", $"The database stops when its {gb:0} GB are full. This lets AWS add space by itself, up to twice the size. More space costs more only when it is used.", Risk.Safe, ("max_allocated_storage", gb * 2));
                    if (production && Off("deletion_protection"))
                        Set("database-lock", "Protect it from deletion", "Someone has to turn this off before anything can delete the database, also Terraform.", Risk.Safe, ("deletion_protection", true));
                    if (engine is "postgres" or "mysql" or "mariadb" && Missing("enabled_cloudwatch_logs_exports"))
                        Set("database-logs", "Send database logs to CloudWatch", $"Errors and slow queries stay readable after a failure, and alarms can use them.{(engine == "postgres" ? "" : " Slow queries also need slow_query_log = 1 in the parameter group.")}", Risk.Check, ("enabled_cloudwatch_logs_exports", engine == "postgres" ? new List<object?> { "postgresql" } : new List<object?> { "error", "slowquery" }));
                    if (r.Get("publicly_accessible") is true) Set("public-database", "No public address", "The database has an address on the internet. Programs in the same network do not need it.", Risk.Check, ("publicly_accessible", false));
                    if (!replica && Off("storage_encrypted")) Put("encryption", "The database is not encrypted", "This cannot be turned on in place. Changing the setting makes Terraform delete the database and create an empty one.", Risk.Decide, default, [], "Copy a snapshot with encryption, restore it, and move the application to the new database");
                    if (production) Alarm("cpu", "Alarm when the database is overloaded", "Tells you before users notice.", "AWS/RDS", "CPUUtilization", "DBInstanceIdentifier", local + ".identifier", "Average", "GreaterThanThreshold", 80, 3, "Database processor above 80% for 15 minutes");
                    if (production && gb is > 0) Alarm("disk", "Alarm when the disk is almost full", $"A full disk stops the database. This warns when a tenth of the {gb:0} GB is left.", "AWS/RDS", "FreeStorageSpace", "DBInstanceIdentifier", local + ".identifier", "Average", "LessThanThreshold", gb.Value * 107374182.4m, 1, "Less than a tenth of the disk is free");
                    break;
                case "aws_elasticache_replication_group":
                    if (Off("automatic_failover_enabled") && Evaluator.Num(r.Get("num_cache_clusters")) > 1)
                        Set("cache-failover", "Let the copy take over", "You pay for a second node, but it does not take over when the first one fails.", Risk.Safe, ("automatic_failover_enabled", true));
                    break;
                case "aws_dynamodb_table":
                    if (production && Missing("point_in_time_recovery")) Inside("restore-point", "Go back to any second of the last 35 days", "A wrong delete or a bad release can be undone. It is paid for by the size of the table.", Risk.Safe, "point_in_time_recovery {\n  enabled = true\n}\n", "point_in_time_recovery", new List<object?> { new Dictionary<string, object?> { ["enabled"] = true } });
                    break;
                case "aws_s3_bucket":
                    if (production && !Has(r, "aws_s3_bucket_versioning") && Missing("versioning") && Free("aws_s3_bucket_versioning", name))
                        Add("file-versions", "Keep old versions of files", "An overwritten or deleted file can be brought back. Old versions are paid for like any file, so add a lifecycle rule for them.", Risk.Decide, $$"""
                            resource "aws_s3_bucket_versioning" "{{name}}" {
                              bucket = {{local}}.id

                              versioning_configuration {
                                status = "Enabled"
                              }
                            }
                            """, "Add an aws_s3_bucket_versioning with status Enabled");
                    if (Has(r, "aws_s3_bucket_website_configuration") && !Any("aws_cloudfront_distribution")) Put("near-visitors", "Serve the site from a place near each visitor", "The bucket serves the site from one region and without HTTPS. A content network does both.", Risk.Decide, default, [], "Put an aws_cloudfront_distribution in front of the bucket");
                    break;
                case "aws_lb" or "aws_alb":
                    bool app = (r.Get("load_balancer_type") ?? "application") is "application", open = r.Get("internal") is null or false;
                    if (app && open && production && !Any("aws_cloudfront_distribution")) Put("near-visitors", "Serve the site from a place near each visitor", "Every page, image and script comes from this one region. A content network keeps copies close to the visitors and answers most requests itself.", Risk.Decide, default, [], "Put an aws_cloudfront_distribution in front of the load balancer, and keep images and scripts there");
                    if (Missing("access_logs")) Put("access-logs", "Record every request", "Without access logs you cannot see which address was slow or who called it.", Risk.Check, default, [], "Add access_logs { bucket = ..., enabled = true } with a bucket that the load balancer may write to");
                    if (app && production) Alarm("errors", "Alarm when the application returns errors", "Counts the answers with a 5xx code from your servers.", "AWS/ApplicationELB", "HTTPCode_Target_5XX_Count", "LoadBalancer", local + ".arn_suffix", "Sum", "GreaterThanThreshold", 10, 1, "More than 10 server errors in 5 minutes");
                    break;
                case "aws_lb_listener" or "aws_alb_listener":
                    if (T("protocol") == "HTTPS" && (Missing("ssl_policy") || T("ssl_policy") == "ELBSecurityPolicy-2016-08"))
                        Set("fast-tls", "TLS 1.3 for faster connections", "TLS 1.3 opens a connection with one trip less between the visitor and the server. The old default also still allows TLS 1.0. Very old clients can no longer connect.", Risk.Check, ("ssl_policy", "ELBSecurityPolicy-TLS13-1-2-2021-06"));
                    if (T("protocol") == "HTTP" && r.Get("default_action.0.type") is "forward") Put("plain-http", "Redirect HTTP to HTTPS", "Passwords and cookies travel unencrypted.", Risk.Check, default, [], "Change default_action to a redirect to port 443 with status HTTP_301");
                    break;
                case "aws_cloudfront_distribution":
                    if (r.Get("default_cache_behavior.0") is not null and not Unknown && Off("default_cache_behavior.0.compress")) Set("compression", "Compress pages and scripts", "Text files become much smaller, so pages open sooner and less data is paid for. The cache policy must allow gzip and Brotli.", Risk.Safe, ("default_cache_behavior.0.compress", true));
                    if ((r.Get("http_version") ?? "http2") is "http2" or "http1.1") Set("http3", "HTTP/3", "Pages load better on phones and weak networks. Browsers that do not know it keep using HTTP/2.", Risk.Safe, ("http_version", "http2and3"));
                    break;
                case "azurerm_linux_web_app" or "azurerm_windows_web_app":
                    if (r.Get("site_config.0") is not null and not Unknown && Off("site_config.0.http2_enabled")) Set("http2", "HTTP/2", "The browser loads many files over one connection instead of waiting for each.", Risk.Safe, ("site_config.0.http2_enabled", true));
                    if (Off("https_only")) Set("plain-http", "Send visitors to HTTPS", "The app also answers on plain HTTP, so passwords and cookies can travel unencrypted. This redirects every visitor.", Risk.Check, ("https_only", true));
                    if (production && r.Get("site_config.0") is not Unknown && Missing("site_config.0.health_check_path")) Put("health-check", "Take broken copies out of use", "Azure keeps sending visitors to a copy that answers with errors.", Risk.Check, default, [], "Set health_check_path and health_check_eviction_time_in_min in site_config, with an address that answers when the app is ready");
                    if (production) AzureAlert("errors", "Alarm when the application returns errors", "Counts the answers with a 5xx code.", "Microsoft.Web/sites", "Http5xx", "Total", 10, "More than 10 server errors in 15 minutes");
                    break;
                case "google_compute_backend_bucket":
                    if (Off("enable_cdn")) Set("near-visitors", "Serve files from a place near each visitor", "Google keeps copies close to the visitors.", Risk.Check, ("enable_cdn", true));
                    break;
                case "aws_vpc":
                    var tables = res.Where(o => o.Type == "aws_route_table" && Refers(o.Get("vpc_id"), r)).ToList();
                    if (Any("aws_nat_gateway") && !res.Any(o => o.Type == "aws_vpc_endpoint" && Evaluator.Text(o.Get("service_name")).EndsWith(".s3")) && Free("aws_vpc_endpoint", "s3") && !r.Region.StartsWith("cn-"))
                    {
                        bool plain = tables.Count > 0 && tables.All(o => o.Address == o.Declaration && o.Declaration.StartsWith(prefix)); string words = "Add an aws_vpc_endpoint for S3 and connect it to the route tables";
                        string why = "Traffic to S3 now goes out through the NAT gateway, which charges for each GB. The endpoint is a direct path inside AWS, and it is free.";
                        if (plain) Add("private-path", "A direct path to S3", why, Risk.Safe, $$"""
                            resource "aws_vpc_endpoint" "s3" {
                              vpc_id          = {{local}}.id
                              service_name    = "com.amazonaws.{{r.Region}}.s3"
                              route_table_ids = [{{string.Join(", ", tables.Select(o => o.Declaration[prefix.Length..] + ".id"))}}]
                            }
                            """, words);
                        else Put("private-path", "A direct path to S3", why, Risk.Safe, default, [], words);
                    }
                    if (!Has(r, "aws_flow_log") && Free("aws_flow_log", name) && Free("aws_iam_role", name + "_flow") && Free("aws_cloudwatch_log_group", name + "_flow"))
                        Add("network-logs", "Record network connections", "Shows who talked to whom, and what was refused. You need it when a connection fails or something breaks in. Kept for 30 days and paid for by the GB.", Risk.Check, $$"""
                            resource "aws_cloudwatch_log_group" "{{name}}_flow" {
                              name              = "/vpc/{{name}}/flow"
                              retention_in_days = 30
                            }

                            resource "aws_iam_role" "{{name}}_flow" {
                              name = "{{name.Replace('_', '-')}}-vpc-flow-logs"
                              assume_role_policy = jsonencode({
                                Version   = "2012-10-17"
                                Statement = [{ Effect = "Allow", Action = "sts:AssumeRole", Principal = { Service = "vpc-flow-logs.amazonaws.com" } }]
                              })
                            }

                            resource "aws_iam_role_policy" "{{name}}_flow" {
                              role = aws_iam_role.{{name}}_flow.id
                              policy = jsonencode({
                                Version = "2012-10-17"
                                Statement = [{
                                  Effect   = "Allow"
                                  Action   = ["logs:CreateLogStream", "logs:PutLogEvents", "logs:DescribeLogGroups", "logs:DescribeLogStreams"]
                                  Resource = "${aws_cloudwatch_log_group.{{name}}_flow.arn}:*"
                                }]
                              })
                            }

                            resource "aws_flow_log" "{{name}}" {
                              vpc_id          = {{local}}.id
                              traffic_type    = "ALL"
                              log_destination = aws_cloudwatch_log_group.{{name}}_flow.arn
                              iam_role_arn    = aws_iam_role.{{name}}_flow.arn
                            }
                            """, "Add an aws_flow_log for this network", ("aws_cloudwatch_log_group", new() { ["name"] = "flow", ["retention_in_days"] = 30m }));
                    break;
                case "aws_lambda_function":
                    string fn = T("function_name");
                    if (fn != "" && r.Get("logging_config.0.log_group") is null && Free("aws_cloudwatch_log_group", name) && !res.Any(o => o.Type == "aws_cloudwatch_log_group" && (o.Get("name") as string == "/aws/lambda/" + fn || Refers(o.Values, r))))
                        Add("function-logs", "A log group with an end date", "Lambda makes a log group by itself and keeps every line forever. If the function ran before, import that group first. The estimate then also shows the log traffic, which you pay for already.", Risk.Check, $$"""
                            resource "aws_cloudwatch_log_group" "{{name}}" {
                              name              = "/aws/lambda/{{fn}}"
                              retention_in_days = 30
                            }
                            """, $"Add an aws_cloudwatch_log_group named /aws/lambda/{fn} with retention_in_days = 30");
                    if (production) Alarm("errors", "Alarm when the function fails", "Background work fails without anyone seeing it.", "AWS/Lambda", "Errors", "FunctionName", local + ".function_name", "Sum", "GreaterThanThreshold", 0, 1, "The function failed in the last 5 minutes");
                    break;
                case "aws_eks_cluster":
                    if (Missing("enabled_cluster_log_types")) Set("cluster-logs", "Record what the control plane does", "Shows who changed what in the cluster, and why a pod was refused.", Risk.Check, ("enabled_cluster_log_types", new List<object?> { "api", "audit", "authenticator" }));
                    break;
                case "aws_instance" or "aws_launch_template":
                    if (r.Get("metadata_options") is null or List<object?> { Count: 0 }) Inside("machine-keys", "Require tokens for the metadata service", "A mistake in a web application can otherwise hand the keys of the machine to a stranger. Very old AWS tools do not know the new way.", Risk.Check, "metadata_options {\n  http_endpoint = \"enabled\"\n  http_tokens   = \"required\"\n}\n", "metadata_options", new List<object?> { new Dictionary<string, object?> { ["http_endpoint"] = "enabled", ["http_tokens"] = "required" } });
                    break;
                case "aws_ebs_volume":
                    if (Off("encrypted") && !res.Any(o => o.Type == "aws_ebs_encryption_by_default")) Put("encryption", "The disk is not encrypted", "This cannot be turned on in place. Changing the setting makes Terraform delete the disk and create an empty one.", Risk.Decide, default, [], "Copy a snapshot with encryption and make a new disk from it");
                    break;
                case "aws_security_group" or "aws_security_group_rule" or "aws_vpc_security_group_ingress_rule":
                    var doors = r.Type == "aws_security_group" ? (r.Get("ingress") as List<object?> ?? []).OfType<Dictionary<string, object?>>() : r.Type == "aws_security_group_rule" && T("type") != "ingress" ? [] : [r.Values];
                    foreach (var d in doors)
                    {
                        bool world = d.Values.Any(v => v is "0.0.0.0/0" or "::/0" || v is List<object?> l && l.Any(x => x is "0.0.0.0/0" or "::/0"));
                        string protocol = Evaluator.Text(d.GetValueOrDefault("protocol") ?? d.GetValueOrDefault("ip_protocol")); if (!world || protocol is not ("tcp" or "6" or "-1" or "all")) continue;
                        decimal? from = Evaluator.Num(d.GetValueOrDefault("from_port")), to = Evaluator.Num(d.GetValueOrDefault("to_port")); bool every = protocol is "-1" or "all";
                        var hit = Doors.Where(p => every || p.Port >= from && p.Port <= to).ToList(); if (hit.Count == 0) continue;
                        Put("open-port", hit.Count > 2 ? "Many ports are open to the internet" : $"{string.Join(" and ", hit.Select(p => p.Name))} open to the internet", "Machines on the internet look for such ports all day and try passwords.", Risk.Check, default, [], "Allow only your own addresses, or use Session Manager instead of a port"); break;
                    }
                    break;
                case "k8s_workload":
                    if (files is null && T("kind") == "Deployment" && r.Get("max_replicas") is null) Put("pod-scaling", "Grow with the traffic", "The number of copies is fixed, so a busy hour makes every request slower.", Risk.Check, default, [], "Add a HorizontalPodAutoscaler");
                    if (files is null && T("kind") == "Deployment" && production && Evaluator.Num(r.Get("min_replicas") ?? r.Get("replicas")) == 1) Put("single-copy", "Run two copies", "Each restart and each node update stops the service for a while.", Risk.Check, default, [], "Set replicas to 2 or more");
                    if (T("kind") is "Deployment" or "StatefulSet" && r.Get("missing_probe") is true) Put("health-check", "Say when a container is ready", "Kubernetes sends traffic as soon as the process starts, so users see errors during each release.", Risk.Check, default, [], "Add a readinessProbe to each container that answers requests");
                    break;
            }
        }
        if (files is not null) { Dashboard(); AzureDashboard(); GoogleDashboard(); foreach (var f in Texts(files, (check, path) => Allowed(check, Place(path)), config.WholeHistory)) result.Add(f); Clusters(); }
        return [.. result.OrderBy(f => Improvements[f.Check].Weight).ThenBy(f => f.Edits.Count == 0).ThenBy(f => f.Risk).ThenBy(f => f.Area)];

        void Clusters()
        {
            var manifests = Manifests(files!); Resource? Find(Manifest m) => res.FirstOrDefault(r => r.Address == m.Address);
            Review(manifests, Find, r => r is null || config.IsProduction(r), (m, check, title, why, risk, edits, manual, changes) =>
            {
                if (!Allowed(check, Find(m) ?? new Resource { Address = m.Address, Type = "k8s_other", Region = "", Values = [] })) return;
                bool write = edits.Count > 0 && edits.All(e => e is not null); var known = Find(m) is null ? null : changes;
                result.Add(new($"{m.Address}/{check}", m.Address, title, why, risk, known is null ? default : Saving(project, known, costs, config), write ? [.. edits.OfType<Edit>()] : [], write ? null : manual, known ?? []) { Area = Improvements[check].Area, Metered = Metered.Contains(check) });
            });
        }

        // One dashboard for the parts that show how the project is doing.
        void Dashboard()
        {
            if (Any("aws_cloudwatch_dashboard") || !Allowed("dashboard", Place("aws_cloudwatch_dashboard.overview"))) return;
            var seen = new List<(Resource R, string Title, string Stat, string Unit, string[] Lines)>();
            foreach (var r in res.Where(r => r.Address == r.Declaration && !r.Address.StartsWith("module.") && r.Declared?.File.EndsWith(".tf") == true && config.IsProduction(r)))
            {
                string a = r.Declaration, n = a.Split('.')[1]; string M(string space, string metric, string dimension, string attribute) => $"[\"{space}\", \"{metric}\", \"{dimension}\", {a}.{attribute}]";
                switch (r.Type)
                {
                    case "aws_lb" or "aws_alb" when (r.Get("load_balancer_type") ?? "application") is "application":
                        seen.Add((r, $"{n}: requests and errors", "Sum", "", [M("AWS/ApplicationELB", "RequestCount", "LoadBalancer", "arn_suffix"), M("AWS/ApplicationELB", "HTTPCode_Target_5XX_Count", "LoadBalancer", "arn_suffix")]));
                        seen.Add((r, $"{n}: answer time in seconds", "p95", "", [M("AWS/ApplicationELB", "TargetResponseTime", "LoadBalancer", "arn_suffix")])); break;
                    case "aws_autoscaling_group": seen.Add((r, $"{n}: processor %", "Average", "", [M("AWS/EC2", "CPUUtilization", "AutoScalingGroupName", "name")])); break;
                    case "aws_instance": seen.Add((r, $"{n}: processor %", "Average", "", [M("AWS/EC2", "CPUUtilization", "InstanceId", "id")])); break;
                    case "aws_db_instance":
                        seen.Add((r, $"{n}: processor % and connections", "Average", "", [M("AWS/RDS", "CPUUtilization", "DBInstanceIdentifier", "identifier"), M("AWS/RDS", "DatabaseConnections", "DBInstanceIdentifier", "identifier")]));
                        seen.Add((r, $"{n}: free disk space", "Average", "", [M("AWS/RDS", "FreeStorageSpace", "DBInstanceIdentifier", "identifier")])); break;
                    case "aws_lambda_function": seen.Add((r, $"{n}: calls and errors", "Sum", "", [M("AWS/Lambda", "Invocations", "FunctionName", "function_name"), M("AWS/Lambda", "Errors", "FunctionName", "function_name")])); break;
                    case "aws_sqs_queue": seen.Add((r, $"{n}: messages that wait", "Maximum", "", [M("AWS/SQS", "ApproximateNumberOfMessagesVisible", "QueueName", "name")])); break;
                }
            }
            if (seen.Count == 0) return;
            seen = [.. seen.Take(12)]; var main = seen[0].R;
            var b = new StringBuilder($"resource \"aws_cloudwatch_dashboard\" \"overview\" {{\n  dashboard_name = \"{main.Declaration.Split('.')[1].Replace('_', '-')}-overview\"\n\n  dashboard_body = jsonencode({{\n    widgets = [\n");
            for (int i = 0; i < seen.Count; i++)
                b.Append($"      {{\n        type = \"metric\", x = {i % 2 * 12}, y = {i / 2 * 6}, width = 12, height = 6\n        properties = {{\n          title  = \"{seen[i].Title}\"\n          region = \"{main.Region}\"\n          stat   = \"{seen[i].Stat}\"\n          period = 300\n          metrics = [\n{string.Concat(seen[i].Lines.Select(l => $"            {l},\n"))}          ]\n        }}\n      }},\n");
            b.Append("    ]\n  })\n}");
            var cost = Estimator.Price(project, new Resource { Address = "aws_cloudwatch_dashboard.new", Type = "aws_cloudwatch_dashboard", Region = main.Region, Values = [] }, config).Total;
            Board("project/dashboard", "aws_cloudwatch_dashboard.overview", main, [.. seen.Select(s => s.Title)], "AWS gives the first three dashboards of an account for free. The name must be new in your account.", default(Money) - cost, b.ToString());
        }

        // The production parts of a cloud that stand in the main project.
        IEnumerable<Resource> Parts(string cloud) => res.Where(r => r.Type.StartsWith(cloud) && r.Address == r.Declaration && !r.Address.StartsWith("module.") && r.Declared?.File is { } f && (f.EndsWith(".tf") || f.EndsWith(".tofu")) && config.IsProduction(r));
        // Written after the last resource of the file with the first chart.
        void Board(string id, string address, Resource main, List<string> titles, string note, Money saving, string text)
        {
            string file = main.Declared!.Value.File, src = files[file], nl = src.Contains("\r\n") ? "\r\n" : "\n"; int end = res.Where(r => r.Declared?.File == file && r.Openings.ContainsKey("")).Max(r => r.Openings[""].Span.End);
            result.Add(new(id, address, "One screen for the whole project", $"{(titles.Count == 1 ? "1 chart" : $"{titles.Count} charts")}: {string.Join(", ", titles.Take(4))}{(titles.Count > 4 ? " and more" : "")}. {note}", Risk.Safe, saving, [new(file, src[..end].Count(c => c == '\n') + 1, end, end, "", nl + nl + text.ReplaceLineEndings(nl))], null, []) { Area = Area.Logs });
        }

        void AzureDashboard()
        {
            if (Any("azurerm_portal_dashboard") || Any("azurerm_dashboard") || !Allowed("dashboard", Place("azurerm_portal_dashboard.overview"))) return;
            var seen = new List<(Resource R, string Title, string Space, (string Metric, int How, string Label)[] Lines)>(); const int sum = 1, most = 3, mean = 4;
            foreach (var r in Parts("azurerm_").Where(r => r.Get("resource_group_name") is not null && r.Get("location") is not null))
            {
                string n = r.Declaration.Split('.')[1];
                switch (r.Type)
                {
                    case "azurerm_linux_web_app" or "azurerm_windows_web_app":
                        seen.Add((r, $"{n}: requests and errors", "microsoft.web/sites", [("Requests", sum, "Requests"), ("Http5xx", sum, "Server errors")]));
                        seen.Add((r, $"{n}: answer time in seconds", "microsoft.web/sites", [("HttpResponseTime", mean, "Answer time")])); break;
                    case "azurerm_service_plan": seen.Add((r, $"{n}: processor and memory %", "microsoft.web/serverfarms", [("CpuPercentage", mean, "Processor"), ("MemoryPercentage", mean, "Memory")])); break;
                    case "azurerm_postgresql_flexible_server" or "azurerm_mysql_flexible_server":
                        string db = r.Type.Contains("mysql") ? "microsoft.dbformysql/flexibleservers" : "microsoft.dbforpostgresql/flexibleservers";
                        seen.Add((r, $"{n}: processor and disk %", db, [("cpu_percent", mean, "Processor"), ("storage_percent", mean, "Disk")])); seen.Add((r, $"{n}: connections", db, [("active_connections", mean, "Connections")])); break;
                    case "azurerm_redis_cache": seen.Add((r, $"{n}: memory and processor %", "microsoft.cache/redis", [("usedmemorypercentage", most, "Memory"), ("percentProcessorTime", most, "Processor")])); break;
                    case "azurerm_linux_virtual_machine" or "azurerm_windows_virtual_machine": seen.Add((r, $"{n}: processor %", "microsoft.compute/virtualmachines", [("Percentage CPU", mean, "Processor")])); break;
                    case "azurerm_linux_virtual_machine_scale_set" or "azurerm_windows_virtual_machine_scale_set": seen.Add((r, $"{n}: processor %", "microsoft.compute/virtualmachinescalesets", [("Percentage CPU", mean, "Processor")])); break;
                }
            }
            // A database has no resource group of its own, so it cannot come first.
            if (seen.Count == 0) return;
            foreach (var r in Parts("azurerm_mssql_database")) seen.Add((r, $"{r.Declaration.Split('.')[1]}: processor and disk %", "microsoft.sql/servers/databases", [("cpu_percent", mean, "Processor"), ("storage_percent", most, "Disk")]));
            seen = [.. seen.Take(12)]; var main = seen[0].R; string first = main.Declaration;
            var b = new StringBuilder($"resource \"azurerm_portal_dashboard\" \"overview\" {{\n  name                = \"{first.Split('.')[1].Replace('_', '-')}-overview\"\n  resource_group_name = {first}.resource_group_name\n  location            = {first}.location\n\n  dashboard_properties = jsonencode({{\n    lenses = {{\n      \"0\" = {{\n        order = 0\n        parts = {{\n");
            for (int i = 0; i < seen.Count; i++)
                b.Append($"          \"{i}\" = {{\n            position = {{ x = {i % 2 * 8}, y = {i / 2 * 4}, colSpan = 8, rowSpan = 4 }}\n            metadata = {{\n              type   = \"Extension/HubsExtension/PartType/MonitorChartPart\"\n              inputs = [{{ name = \"options\", isOptional = true }}, {{ name = \"sharedTimeRange\", isOptional = true }}]\n              settings = {{ content = {{ options = {{ chart = {{\n                title         = \"{seen[i].Title}\"\n                titleKind     = 2\n                visualization = {{ chartType = 2 }}\n                metrics = [\n{string.Concat(seen[i].Lines.Select(l => $"                  {{ resourceMetadata = {{ id = {seen[i].R.Declaration}.id }}, namespace = \"{seen[i].Space}\", name = \"{l.Metric}\", aggregationType = {l.How}, metricVisualization = {{ displayName = \"{l.Label}\" }} }},\n"))}                ]\n              }} }} }} }}\n            }}\n          }}\n");
            b.Append("        }\n      }\n    }\n    metadata = {\n      model = {\n        timeRange = {\n          type  = \"MsPortalFx.Composition.Configuration.ValueTypes.TimeRange\"\n          value = { relative = { duration = 24, timeUnit = 1 } }\n        }\n      }\n    }\n  })\n}");
            Board("project/azure/dashboard", "azurerm_portal_dashboard.overview", main, [.. seen.Select(s => s.Title)], "It opens under Dashboard in the Azure portal and shows the last 24 hours.", default, b.ToString());
        }

        void GoogleDashboard()
        {
            if (Any("google_monitoring_dashboard") || !Allowed("dashboard", Place("google_monitoring_dashboard.overview"))) return;
            var seen = new List<(Resource R, string Title, (string Filter, string Align, string Reduce, string By)[] Lines)>();
            foreach (var r in Parts("google_"))
            {
                string a = r.Declaration, n = a.Split('.')[1]; string F(string type, string label, string value, string metric) => $"resource.type = \\\"{type}\\\" AND {label} = \\\"{value}\\\" AND metric.type = \\\"{metric}\\\"";
                switch (r.Type)
                {
                    case "google_sql_database_instance":
                        string id = $"${{{a}.project}}:${{{a}.name}}"; const string sql = "cloudsql_database", label = "resource.labels.database_id";
                        seen.Add((r, $"{n}: processor and disk, 1 is full", [(F(sql, label, id, "cloudsql.googleapis.com/database/cpu/utilization"), "ALIGN_MEAN", "", ""), (F(sql, label, id, "cloudsql.googleapis.com/database/disk/utilization"), "ALIGN_MEAN", "", "")])); break;
                    case "google_compute_backend_service":
                        seen.Add((r, $"{n}: requests each second by answer", [(F("https_lb_rule", "resource.labels.backend_target_name", $"${{{a}.name}}", "loadbalancing.googleapis.com/https/request_count"), "ALIGN_RATE", "REDUCE_SUM", "metric.labels.response_code_class")]));
                        seen.Add((r, $"{n}: answer time in milliseconds, slowest 5%", [(F("https_lb_rule", "resource.labels.backend_target_name", $"${{{a}.name}}", "loadbalancing.googleapis.com/https/total_latencies"), "ALIGN_DELTA", "REDUCE_PERCENTILE_95", "")])); break;
                    case "google_cloud_run_v2_service" or "google_cloud_run_service":
                        seen.Add((r, $"{n}: requests each second by answer", [(F("cloud_run_revision", "resource.labels.service_name", $"${{{a}.name}}", "run.googleapis.com/request_count"), "ALIGN_RATE", "REDUCE_SUM", "metric.labels.response_code_class")])); break;
                    case "google_compute_instance": seen.Add((r, $"{n}: processor, 1 is full", [(F("gce_instance", "resource.labels.instance_id", $"${{{a}.instance_id}}", "compute.googleapis.com/instance/cpu/utilization"), "ALIGN_MEAN", "", "")])); break;
                    case "google_compute_instance_group_manager" or "google_compute_region_instance_group_manager":
                        seen.Add((r, $"{n}: processor, 1 is full", [(F("gce_instance", "metadata.system_labels.instance_group", $"${{{a}.name}}", "compute.googleapis.com/instance/cpu/utilization"), "ALIGN_MEAN", "REDUCE_MEAN", "")])); break;
                }
            }
            if (seen.Count == 0) return;
            seen = [.. seen.Take(12)]; var main = seen[0].R; string first = main.Declaration;
            var b = new StringBuilder($"resource \"google_monitoring_dashboard\" \"overview\" {{\n  dashboard_json = jsonencode({{\n    displayName = \"{first.Split('.')[1].Replace('_', '-')} overview\"\n    mosaicLayout = {{\n      columns = 12\n      tiles = [\n");
            for (int i = 0; i < seen.Count; i++)
                b.Append($"        {{\n          xPos = {i % 2 * 6}, yPos = {i / 2 * 4}, width = 6, height = 4\n          widget = {{\n            title = \"{seen[i].Title}\"\n            xyChart = {{\n              dataSets = [\n{string.Concat(seen[i].Lines.Select(l => $"                {{\n                  plotType = \"LINE\"\n                  timeSeriesQuery = {{ timeSeriesFilter = {{\n                    filter      = \"{l.Filter}\"\n                    aggregation = {{ alignmentPeriod = \"300s\", perSeriesAligner = \"{l.Align}\"{(l.Reduce == "" ? "" : $", crossSeriesReducer = \"{l.Reduce}\"")}{(l.By == "" ? "" : $", groupByFields = [\"{l.By}\"]")} }}\n                  }} }}\n                }},\n"))}              ]\n            }}\n          }}\n        }},\n");
            b.Append("      ]\n    }\n  })\n}");
            Board("project/google/dashboard", "google_monitoring_dashboard.overview", main, [.. seen.Select(s => s.Title)], "It opens under Dashboards in Cloud Monitoring.", default, b.ToString());
        }
    }

    static readonly (int Port, string Name)[] Doors = [(22, "SSH"), (3389, "Remote desktop"), (3306, "MySQL"), (5432, "PostgreSQL"), (6379, "Redis"), (27017, "MongoDB"), (9200, "Elasticsearch"), (1433, "SQL Server")];

    /// <summary>"all" or the name of an area.</summary>
    public static bool TryArea(string text, out Area? area)
    {
        area = null; if (text.Equals("all", StringComparison.OrdinalIgnoreCase)) return true;
        if (!Enum.GetNames<Area>().Any(n => n.Equals(text, StringComparison.OrdinalIgnoreCase))) return false;
        area = Enum.Parse<Area>(text, true); return true;
    }
}
