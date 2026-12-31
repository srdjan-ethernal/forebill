using Forebill.Estimation;
using Forebill.Loading;
using Xunit;

namespace Forebill.Tests;

public class ManifestTests
{
    const string Shop = """
        # The shop
        apiVersion: apps/v1
        kind: Deployment
        metadata:
          name: web
          namespace: shop
        spec:
          replicas: 3 # three
          selector:
            matchLabels:
              app: web
              build: "12"
          template:
            metadata:
              labels: { app: web, build: "12" }
            spec:
              containers:
                - name: web
                  image: shop/web # the site
                  env:
                    - name: DB_PASSWORD
                      value: very-secret-value
                    - name: DB_PASSWORD_FILE
                      value: /run/secret
                  resources:
                    requests:
                      cpu: 500m
                      memory: 512Mi
                - image: "log:1.2"
                  name: log
                  securityContext:
                    runAsUser: 1000
                  resources: { requests: { cpu: 10m, memory: 32Mi }, limits: { memory: 64Mi } }
        ---
        apiVersion: batch/v1
        kind: CronJob
        metadata:
          name: night
        spec:
          schedule: "0 3 * * *"
          jobTemplate:
            spec:
              template:
                spec:
                  securityContext: { runAsNonRoot: true }
                  containers:
                    - { name: night, image: "shop/night:2", resources: { requests: { cpu: 1, memory: 1Gi }, limits: { memory: 1Gi } }, securityContext: { privileged: true } }
        ---
        apiVersion: v1
        kind: Service
        metadata:
          name: db
        spec:
          type: LoadBalancer
          ports:
            - port: 5432
        ---
        apiVersion: networking.k8s.io/v1
        kind: Ingress
        metadata:
          name: site
        spec:
          rules: []
        ---
        apiVersion: rbac.authorization.k8s.io/v1
        kind: ClusterRoleBinding
        metadata:
          name: robot
        roleRef: { kind: ClusterRole, name: cluster-admin, apiGroup: rbac.authorization.k8s.io }
        subjects:
          - { kind: ServiceAccount, name: robot, namespace: shop }
        """;

    static List<Fix> Find(string text, string? config = null)
    {
        var files = new Dictionary<string, string> { ["shop.yaml"] = text }; var c = config is null ? new Config() : Config.Parse(config);
        return Fixes.Improve(Estimator.Run(Source.Load(files), c), c, files);
    }
    static string[] Of(List<Fix> all, string address) => [.. all.Where(f => f.Address == address).Select(f => f.Check).Order(StringComparer.Ordinal)];

    [Fact]
    public void Finds_what_is_wrong_in_each_manifest()
    {
        var all = Find(Shop);
        Assert.Equal(["memory-limit", "pod-disruption", "pod-image", "pod-rights", "pod-root", "pod-scaling", "secret-in-code"], Of(all, "Deployment/shop/web"));
        Assert.Equal(["job-overlap", "pod-privileged"], Of(all, "CronJob/default/night"));
        Assert.Equal(["open-port"], Of(all, "Service/default/db")); Assert.Equal(["plain-http"], Of(all, "Ingress/default/site")); Assert.Equal(["cluster-rights"], Of(all, "ClusterRoleBinding/default/robot"));
        Assert.DoesNotContain(all, f => (f.Why + f.Title + f.Manual).Contains("very-secret-value")); Assert.Contains("web", all.Single(f => f.Check == "pod-root").Why); Assert.DoesNotContain("log", all.Single(f => f.Check == "pod-root").Why);
        Assert.DoesNotContain(Find(Shop, "check \"pod-image\" {\n  level = \"off\"\n}"), f => f.Check == "pod-image");
        Assert.DoesNotContain(Find(Shop, "ignore \"Service/default/db\" {\n  rule = \"open-port\"\n  reason = \"test\"\n}"), f => f.Check == "open-port");
    }

    [Theory, InlineData("\n"), InlineData("\r\n")]
    public void Writes_changes_that_can_be_read_again(string nl)
    {
        string text = Shop.ReplaceLineEndings(nl); var all = Find(text).Where(f => f.Edits.Count > 0).ToList();
        Assert.Equal(["job-overlap", "pod-disruption", "pod-rights", "pod-scaling"], all.Select(f => f.Check).Order(StringComparer.Ordinal));
        string next = Fixes.Rewrite(new Dictionary<string, string> { ["shop.yaml"] = text }, all)["shop.yaml"];
        Assert.Contains($"          image: shop/web # the site{nl}          securityContext:{nl}            allowPrivilegeEscalation: false{nl}".Replace("          ", "          "), next);
        Assert.Contains($"runAsUser: 1000{nl}", next); Assert.Contains($"  schedule: \"0 3 * * *\"{nl}  concurrencyPolicy: Forbid{nl}", next); Assert.Contains($"      build: \"12\"{nl}", next); Assert.Contains("# The shop", next);
        Assert.Equal(nl == "\n" ? 0 : next.Count(c => c == '\n'), next.Count(c => c == '\r'));
        var again = Find(next); Assert.DoesNotContain(again, f => f.Edits.Count > 0); Assert.Equal(7, Tree.Yaml(next).Count);
    }

    [Fact]
    public void One_copy_becomes_two_and_the_price_follows()
    {
        string one = Shop.Replace("replicas: 3 # three", "replicas: 1 # one"); var fix = Find(one).Single(f => f.Check == "single-copy");
        Assert.True(fix.Saving.Expected < 0); Assert.Contains("replicas: 2 # one", Fixes.Rewrite(new Dictionary<string, string> { ["shop.yaml"] = one }, [fix])["shop.yaml"]);
        // With a disk, two copies may not be possible.
        string disk = one.Replace("      containers:\n        - name: web", "      volumes:\n        - name: d\n          persistentVolumeClaim: { claimName: d }\n      containers:\n        - name: web");
        Assert.Empty(Find(disk).Single(f => f.Check == "single-copy").Edits); Assert.DoesNotContain(Find(disk), f => f.Check == "pod-scaling");
    }

    [Fact]
    public void Leaves_good_manifests_alone()
    {
        string good = """
            apiVersion: apps/v1
            kind: DaemonSet
            metadata: { name: agent }
            spec:
              template:
                spec:
                  hostNetwork: true
                  securityContext: { runAsNonRoot: true }
                  containers:
                    - name: a
                      image: a@sha256:0000
                      securityContext: { allowPrivilegeEscalation: false }
                      resources: { requests: { cpu: 10m, memory: 32Mi }, limits: { memory: 64Mi } }
            ---
            apiVersion: v1
            kind: Service
            metadata: { name: db, annotations: { networking.gke.io/load-balancer-type: "Internal" } }
            spec: { type: LoadBalancer, ports: [{ port: 5432 }] }
            ---
            apiVersion: networking.k8s.io/v1
            kind: Ingress
            metadata: { name: i }
            spec: { tls: [{ secretName: t }] }
            ---
            apiVersion: apps/v1
            kind: Deployment
            metadata: { name: patch }
            spec: { template: { spec: { containers: [{ name: web, env: [] }] } } }
            """;
        Assert.Empty(Find(good));
    }
}
