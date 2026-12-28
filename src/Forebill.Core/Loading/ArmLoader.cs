using System.Text.RegularExpressions;
using Forebill.Hcl;

namespace Forebill.Loading;

/// <summary>Reads Azure Resource Manager templates. "bicep build" turns a Bicep file into one.</summary>
public sealed partial class ArmLoader
{
    readonly Dictionary<string, object?> _root; readonly string _region; readonly HashSet<string> _busy = [];
    ArmLoader(Dictionary<string, object?> root, string region) { _root = root; _region = region; }

    public static bool Looks(object? tree) => tree is Dictionary<string, object?> d && d.GetValueOrDefault("$schema") is string s && s.Contains("deploymentTemplate", StringComparison.OrdinalIgnoreCase);

    static readonly Dictionary<string, (string Type, string[] Names)> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.Compute/virtualMachines"] = ("azurerm_linux_virtual_machine", ["properties.hardwareProfile.vmSize=size", "properties.priority=priority", "properties.storageProfile.osDisk.managedDisk.storageAccountType=os_disk.0.storage_account_type", "properties.storageProfile.osDisk.diskSizeGB=os_disk.0.disk_size_gb"]),
        ["Microsoft.Compute/virtualMachineScaleSets"] = ("azurerm_linux_virtual_machine_scale_set", ["sku.name=sku", "sku.capacity=instances", "properties.virtualMachineProfile.storageProfile.osDisk.managedDisk.storageAccountType=os_disk.0.storage_account_type"]),
        ["Microsoft.Compute/disks"] = ("azurerm_managed_disk", ["sku.name=storage_account_type", "properties.diskSizeGB=disk_size_gb"]),
        ["Microsoft.Network/publicIPAddresses"] = ("azurerm_public_ip", ["sku.name=sku"]), ["Microsoft.Network/natGateways"] = ("azurerm_nat_gateway", []), ["Microsoft.Network/bastionHosts"] = ("azurerm_bastion_host", ["sku.name=sku"]),
        ["Microsoft.Network/azureFirewalls"] = ("azurerm_firewall", ["properties.sku.tier=sku_tier"]), ["Microsoft.Network/virtualNetworkGateways"] = ("azurerm_virtual_network_gateway", ["properties.sku.name=sku"]),
        ["Microsoft.Network/applicationGateways"] = ("azurerm_application_gateway", ["properties.sku.name=sku.0.name", "properties.sku.capacity=sku.0.capacity", "properties.autoscaleConfiguration.minCapacity=autoscale_configuration.0.min_capacity", "properties.autoscaleConfiguration.maxCapacity=autoscale_configuration.0.max_capacity"]),
        ["Microsoft.ContainerService/managedClusters"] = ("azurerm_kubernetes_cluster", ["sku.tier=sku_tier", "properties.agentPoolProfiles.0.vmSize=default_node_pool.0.vm_size", "properties.agentPoolProfiles.0.count=default_node_pool.0.node_count", "properties.agentPoolProfiles.0.minCount=default_node_pool.0.min_count", "properties.agentPoolProfiles.0.maxCount=default_node_pool.0.max_count", "properties.agentPoolProfiles.0.osDiskSizeGB=default_node_pool.0.os_disk_size_gb"]),
        ["Microsoft.DBforPostgreSQL/flexibleServers"] = ("azurerm_postgresql_flexible_server", ["properties.storage.storageSizeGB=_gb"]), ["Microsoft.DBforMySQL/flexibleServers"] = ("azurerm_mysql_flexible_server", ["properties.storage.storageSizeGB=storage.0.size_gb"]),
        ["Microsoft.Sql/servers/databases"] = ("azurerm_mssql_database", ["sku.name=sku_name", "properties.minCapacity=min_capacity"]), ["Microsoft.Web/serverfarms"] = ("azurerm_service_plan", ["sku.name=sku_name", "sku.capacity=worker_count"]), ["Microsoft.Storage/storageAccounts"] = ("azurerm_storage_account", ["properties.accessTier=access_tier"]),
        ["Microsoft.Cache/redis"] = ("azurerm_redis_cache", ["properties.sku.name=sku_name", "properties.sku.family=family", "properties.sku.capacity=capacity"]), ["Microsoft.ContainerRegistry/registries"] = ("azurerm_container_registry", ["sku.name=sku"]), ["Microsoft.KeyVault/vaults"] = ("azurerm_key_vault", []),
        ["Microsoft.OperationalInsights/workspaces"] = ("azurerm_log_analytics_workspace", ["properties.retentionInDays=retention_in_days"]), ["Microsoft.ServiceBus/namespaces"] = ("azurerm_servicebus_namespace", ["sku.name=sku", "sku.capacity=capacity"]), ["Microsoft.EventHub/namespaces"] = ("azurerm_eventhub_namespace", ["sku.name=sku", "sku.capacity=capacity"]),
    };
    static readonly string[] Free = ["Microsoft.Network/virtualNetworks", "Microsoft.Network/networkSecurityGroups", "Microsoft.Network/networkInterfaces", "Microsoft.Network/routeTables", "Microsoft.Authorization/", "Microsoft.ManagedIdentity/", "Microsoft.Sql/servers", "Microsoft.Web/sites", "Microsoft.Insights/diagnosticSettings", "Microsoft.Storage/storageAccounts/", "Microsoft.KeyVault/vaults/", "Microsoft.DBforPostgreSQL/flexibleServers/", "Microsoft.DBforMySQL/flexibleServers/", "Microsoft.Resources/", "Microsoft.ServiceBus/namespaces/", "Microsoft.EventHub/namespaces/", "Microsoft.App/managedEnvironments"];

    public static void Load(object tree, string file, Project into, string region)
    {
        var l = new ArmLoader((Dictionary<string, object?>)tree, region);
        l.Read(l._root.GetValueOrDefault("resources"), file, into, "");
    }

    void Read(object? resources, string file, Project into, string parent)
    {
        // Newer templates keep resources in a map with symbolic names.
        var items = resources is List<object?> l ? l : resources is Dictionary<string, object?> m ? [.. m.Values] : [];
        foreach (var item in items.OfType<Dictionary<string, object?>>())
        {
            string type = Evaluator.Text(item.GetValueOrDefault("type")); if (parent != "" && !type.StartsWith("Microsoft.")) type = parent + "/" + type;
            if (item.GetValueOrDefault("condition") is { } c && Eval(c) is false) continue;
            var name = Eval(item.GetValueOrDefault("name")); string id = name is Unknown ? "(name not known)" : Evaluator.Text(name);
            if (type.Equals("Microsoft.Resources/deployments", StringComparison.OrdinalIgnoreCase) && Tree.At(item, "properties.template") is Dictionary<string, object?> inner)
            {
                var child = new ArmLoader(inner, _region); foreach (var (k, v) in Tree.At(item, "properties.parameters") as Dictionary<string, object?> ?? []) child._given[k] = Eval(Tree.At(v, "value"));
                child.Read(inner.GetValueOrDefault("resources"), file, into, ""); continue;
            }
            var all = (Dictionary<string, object?>)Eval(item)!; var values = new Dictionary<string, object?>();
            bool known = Map.TryGetValue(type, out var map); string tf = known ? map.Type : Free.Any(f => type.StartsWith(f, StringComparison.OrdinalIgnoreCase)) ? "azurerm_resource_group" : "arm:" + type;
            foreach (var n in known ? map.Names : []) { int eq = n.IndexOf('='); if (At(all, n[..eq]) is { } x) Tree.Put(values, n[(eq + 1)..], x); }
            if (all.GetValueOrDefault("tags") is Dictionary<string, object?> tags) values["tags"] = tags;
            Special(type, all, values, ref tf);
            string where = all.GetValueOrDefault("location") is string loc ? TerraformLoader.AzureName(loc) : _region;
            for (int i = 0, n = (int)Math.Clamp(Evaluator.Num(Eval(Tree.At(item, "copy.count"))) ?? 1, 0, 1000); i < n; i++)
                into.Resources.Add(new Resource { Address = $"{type.Split('/', 2)[^1]}/{id}{(item.ContainsKey("copy") ? $"[{i}]" : "")}", Type = tf, Region = where, Values = values, Origin = (file, 0), Native = type });
            if (type.Equals("Microsoft.ContainerService/managedClusters", StringComparison.OrdinalIgnoreCase) && At(all, "properties.agentPoolProfiles") is List<object?> pools)
                foreach (var p in pools.Skip(1).OfType<Dictionary<string, object?>>())
                    into.Resources.Add(new Resource { Address = $"managedClusters/{id}/{Evaluator.Text(p.GetValueOrDefault("name"))}", Type = "azurerm_kubernetes_cluster_node_pool", Region = where, Values = new() { ["vm_size"] = p.GetValueOrDefault("vmSize"), ["node_count"] = p.GetValueOrDefault("count"), ["min_count"] = p.GetValueOrDefault("minCount"), ["max_count"] = p.GetValueOrDefault("maxCount") }, Origin = (file, 0), Native = type });
            Read(item.GetValueOrDefault("resources"), file, into, type);
        }
    }

    static void Special(string type, Dictionary<string, object?> all, Dictionary<string, object?> v, ref string tf)
    {
        if (type.EndsWith("/virtualMachines", StringComparison.OrdinalIgnoreCase) && (At(all, "properties.osProfile.windowsConfiguration") is not null || At(all, "properties.storageProfile.imageReference.publisher") is "MicrosoftWindowsServer")) tf = "azurerm_windows_virtual_machine";
        if (type.EndsWith("/storageAccounts", StringComparison.OrdinalIgnoreCase) && At(all, "sku.name") is string sku && sku.Split('_') is [var tier, var rep]) { v["account_tier"] = tier; v["account_replication_type"] = rep; }
        if (type.EndsWith("/serverfarms", StringComparison.OrdinalIgnoreCase)) v["os_type"] = At(all, "properties.reserved") is true || all.GetValueOrDefault("kind") is "linux" ? "Linux" : "Windows";
        if (type.EndsWith("/flexibleServers", StringComparison.OrdinalIgnoreCase) && At(all, "sku.name") is string size)
        {
            v["sku_name"] = At(all, "sku.tier") switch { "Burstable" => "B_", "MemoryOptimized" => "MO_", "BusinessCritical" => "MO_", _ => "GP_" } + size;
            if (At(all, "properties.highAvailability.mode") is string ha && ha != "Disabled") v["high_availability"] = new List<object?> { new Dictionary<string, object?>() };
            if (v.Remove("_gb", out var gb) && Evaluator.Num(gb) is { } n) v["storage_mb"] = n * 1024;
        }
    }

    // Azure property names ignore case.
    static object? At(object? v, string path)
    {
        foreach (var p in path.Split('.')) v = v is Dictionary<string, object?> d ? d.FirstOrDefault(x => x.Key.Equals(p, StringComparison.OrdinalIgnoreCase)).Value : v is List<object?> l && int.TryParse(p, out int i) && i < l.Count ? l[i] : null;
        return v;
    }

    readonly Dictionary<string, object?> _given = new(StringComparer.OrdinalIgnoreCase);
    object? Eval(object? v) => v switch
    {
        string s when s.StartsWith("[[") => s[1..],
        string s when s.StartsWith('[') && s.EndsWith(']') => Expression(s[1..^1]),
        Dictionary<string, object?> d => d.Where(p => p.Key is not ("resources" or "template")).ToDictionary(p => p.Key, p => Eval(p.Value)),
        List<object?> l => l.Select(Eval).ToList(), _ => v,
    };

    object? Expression(string text)
    {
        var tokens = Token().Matches(text).Select(m => m.Value).ToList(); int at = 0;
        if (tokens.Count > 5000) return new Unknown("the expression is too long");
        return Term(0);
        object? Term(int depth)
        {
            if (at >= tokens.Count || depth > 100) return new Unknown("the expression could not be read");
            string t = tokens[at++]; object? v;
            if (t[0] == '\'') v = t[1..^1].Replace("''", "'");
            else if (Evaluator.Num(t) is { } n) v = n;
            else if (at < tokens.Count && tokens[at] == "(")
            {
                at++; var args = new List<object?>();
                while (at < tokens.Count && tokens[at] != ")") { args.Add(Term(depth + 1)); if (at < tokens.Count && tokens[at] == ",") at++; }
                at++; v = Call(t.ToLowerInvariant(), args);
            }
            else v = t switch { "true" => true, "false" => false, _ => new Unknown($"{t} is not known") };
            while (at < tokens.Count && tokens[at] is "." or "[")
            {
                if (tokens[at++] == ".") v = v is Unknown ? (at++ >= 0 ? v : v) : At(v, tokens[at++]);
                else { var i = Term(depth + 1); at++; v = v is Unknown ? v : v is List<object?> l && Evaluator.Num(i) is { } n2 && n2 < l.Count ? l[(int)n2] : v is Dictionary<string, object?> ? At(v, Evaluator.Text(i)) : null; }
            }
            return v;
        }
    }

    object? Call(string f, List<object?> a)
    {
        string S(int i) => i < a.Count ? Evaluator.Text(a[i]) : "";
        switch (f)
        {
            case "parameters":
                if (_given.TryGetValue(S(0), out var g)) return g;
                return Tree.At(_root.GetValueOrDefault("parameters"), S(0)) is Dictionary<string, object?> p && p.TryGetValue("defaultValue", out var def) ? Once("p:" + S(0), def) : new Unknown($"parameter {S(0)} has no default value");
            case "variables": return Once("v:" + S(0), Tree.At(_root.GetValueOrDefault("variables"), S(0)));
            case "resourcegroup": return new Dictionary<string, object?> { ["location"] = _region, ["id"] = "group", ["name"] = "group" };
            case "subscription" or "deployment" or "environment": return new Unknown($"{f} is known only when it is deployed");
        }
        if (a.OfType<Unknown>().FirstOrDefault() is { } u && f != "if") return u;
        return f switch
        {
            "concat" => a.Count > 0 && a[0] is List<object?> ? a.OfType<List<object?>>().SelectMany(x => x).ToList() : string.Concat(a.Select(Evaluator.Text)),
            "format" => Regex.Replace(S(0), @"\{(\d+)\}", m => S(int.Parse(m.Groups[1].Value) + 1)), "tolower" => S(0).ToLowerInvariant(), "toupper" => S(0).ToUpperInvariant(), "uniquestring" => "unique", "string" => S(0), "int" => Evaluator.Num(a[0]),
            "if" => a.Count == 3 ? a[0] is Unknown ? a[0] : Evaluator.Truth(a[0]) ? a[1] : a[2] : null, "equals" => S(0).Equals(S(1), StringComparison.OrdinalIgnoreCase), "not" => !Evaluator.Truth(a[0]), "and" => a.All(Evaluator.Truth), "or" => a.Any(Evaluator.Truth), "createarray" => a, "copyindex" => 0m,
            "add" => Evaluator.Num(a[0]) + Evaluator.Num(a[1]), "mul" => Evaluator.Num(a[0]) * Evaluator.Num(a[1]), "length" => a[0] is List<object?> l ? (decimal)l.Count : S(0).Length, "substring" => S(0), "take" => S(0), "true" => true, "false" => false, "null" => null, "coalesce" => a.FirstOrDefault(x => x is not null),
            _ => new Unknown($"{f} is worked out by Azure"),
        };
    }
    object? Once(string key, object? value) { if (!_busy.Add(key)) return new Unknown($"{key[2..]} refers to itself"); try { return Eval(value); } finally { _busy.Remove(key); } }

    [GeneratedRegex(@"'(?:[^']|'')*'|[A-Za-z_][\w-]*|-?\d+(?:\.\d+)?|[()\[\],.]")] private static partial Regex Token();
}
