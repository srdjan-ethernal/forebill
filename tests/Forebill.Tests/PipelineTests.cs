using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class PipelineTests
{
    static List<Fix> Find(string path, string text) { var f = new Dictionary<string, string> { [path] = text, ["renovate.json"] = "" }; return Fixes.Improve(Estimator.Run(Source.Load(f)), null, f); }
    static string[] Of(string path, string text) => [.. Find(path, text).Select(f => f.Check).Order(StringComparer.Ordinal)];
    const string Hub = ".github/workflows/ci.yml", Simple = "name: CI\non: [push, pull_request]\n\n# Work\njobs:\n  test:\n    runs-on: ubuntu-latest\n    timeout-minutes: 9\n    steps:\n      - uses: actions/checkout@v4\n      - run: make\n";

    [Theory, InlineData("\n"), InlineData("\r\n")]
    public void A_simple_workflow_gets_fewer_rights_and_stops_old_runs(string nl)
    {
        string text = Simple.ReplaceLineEndings(nl); var all = Find(Hub, text); Assert.Equal(["old-runs", "pipeline-rights"], all.Select(f => f.Check).Order()); Assert.All(all, f => Assert.NotEmpty(f.Edits));
        string next = Fixes.Rewrite(new Dictionary<string, string> { [Hub] = text }, all)[Hub]; Assert.Empty(Of(Hub, next)); Assert.Contains($"permissions:{nl}  contents: read{nl}", next); Assert.Contains($"  cancel-in-progress: true{nl}", next); Assert.Contains("# Work", next);
        Assert.Equal("read", Tree.At(Tree.Yaml(next)[0], "permissions.contents")); Assert.NotNull(Tree.At(Tree.Yaml(next)[0], "jobs.test")); Assert.Equal(nl == "\n" ? 0 : next.Count(c => c == '\n'), next.Count(c => c == '\r'));
    }

    [Fact]
    public void Rights_are_only_written_when_the_workflow_just_reads()
    {
        foreach (var more in new[] { "      - run: git push\n", "      - uses: someone/release@0123456789012345678901234567890123456789\n", "      - run: gh release create\n", "      - uses: ./local\n" })
            Assert.Empty(Find(Hub, Simple + more).Single(f => f.Check == "pipeline-rights").Edits);
        Assert.DoesNotContain("pipeline-rights", Of(Hub, "permissions: {}\n" + Simple)); Assert.Empty(Find(Hub, "permissions: write-all\n" + Simple).Single(f => f.Check == "pipeline-rights").Edits);
        Assert.DoesNotContain("old-runs", Of(Hub, Simple.Replace("[push, pull_request]", "push")));
    }

    [Fact]
    public void Finds_text_and_actions_of_strangers()
    {
        Assert.Contains("pipeline-input", Of(Hub, Simple + "      - run: echo \"${{ github.event.pull_request.title }}\"\n")); Assert.DoesNotContain("pipeline-input", Of(Hub, Simple + "      - run: echo \"$T\"\n        env:\n          T: ${{ github.event.pull_request.title }}\n"));
        Assert.Contains("pipeline-input", Of(Hub, Simple.Replace("[push, pull_request]", "pull_request_target").Replace("checkout@v4\n", "checkout@v4\n        with:\n          ref: ${{ github.event.pull_request.head.sha }}\n")));
        Assert.Contains("someone/deploy@v2", Find(Hub, Simple + "      - uses: someone/deploy@v2\n").Single(f => f.Check == "action-version").Why); Assert.DoesNotContain("action-version", Of(Hub, Simple));
        var told = Find(Hub, Simple + "        env:\n          API_TOKEN: abc-very-secret\n          DB_PASSWORD: ${{ secrets.DB }}\n          TEST_PASSWORD: postgres-test\n").Single(f => f.Check == "secret-in-code"); Assert.Contains("API_TOKEN", told.Why); Assert.DoesNotContain("PASSWORD", told.Why); Assert.DoesNotContain("abc-very", told.Why + told.Manual);
    }

    [Fact]
    public void Reads_GitLab_and_Azure()
    {
        const string lab = "image: node\nvariables:\n  DEPLOY_TOKEN: abc-very-secret\ntest:\n  script:\n    - npm ci\n    - npm test\n"; Assert.Equal(["job-cache", "old-runs", "pipeline-image", "secret-in-code"], Of(".gitlab-ci.yml", lab));
        Assert.Empty(Of(".gitlab-ci.yml", "default:\n  image: node:24\n  interruptible: true\n  cache:\n    paths: [.npm]\ntest:\n  script: npm ci\n"));
        const string azure = "variables:\n  - name: apiKey\n    value: abc-very-secret\nsteps:\n  - checkout: self\n    persistCredentials: true\n  - script: npm ci\n"; Assert.Equal(["job-cache", "pipeline-rights", "secret-in-code"], Of("azure-pipelines.yml", azure)); Assert.Equal(3, Of(".azure-pipelines/build.yml", azure).Length);
        Assert.Empty(Of("azure-pipelines.yml", "variables:\n  apiKey: $(vaultKey)\nsteps:\n  - task: Cache@2\n  - script: npm ci\n")); Assert.Empty(Of("other.yml", lab)); Assert.Empty(Of(Hub, "jobs: [\n"));
    }
}

public class PipelineWritingTests
{
    static List<Fix> Find(string path, string text) { var f = new Dictionary<string, string> { [path] = text, ["renovate.json"] = "" }; return Fixes.Improve(Estimator.Run(Source.Load(f)), null, f); }
    static string Write(string path, string text)
    {
        var all = Find(path, text).Where(f => f.Edits.Count > 0).ToList(); string next = Fixes.Rewrite(new Dictionary<string, string> { [path] = text }, all)[path];
        Assert.DoesNotContain(Find(path, next), f => f.Edits.Count > 0); Assert.Single(Tree.Yaml(next)); return next;
    }
    static Fix One(string path, string text, string check) => Find(path, text).Single(f => f.Check == check);

    [Theory, InlineData("\n"), InlineData("\r\n")]
    public void GitLab_gets_a_cache_and_only_harmless_jobs_may_be_stopped(string nl)
    {
        string text = "image: node:24\n\n# Work\ntest:\n  script:\n    - npm ci\n    - npm test\n\nlint:\n  script: npm run lint\n\nship:\n  stage: deploy\n  script:\n    - npm ci\n    - ./ship.sh\n".ReplaceLineEndings(nl), next = Write(".gitlab-ci.yml", text); var t = Tree.Yaml(next)[0];
        Assert.Equal("$CI_PROJECT_DIR/.npm", Tree.At(t, "variables.npm_config_cache")); Assert.Equal("true", $"{Tree.At(t, "test.interruptible")}".ToLowerInvariant()); Assert.NotNull(Tree.At(t, "lint.interruptible")); Assert.Null(Tree.At(t, "ship.interruptible"));
        Assert.NotNull(Tree.At(t, "test.cache")); Assert.NotNull(Tree.At(t, "ship.cache")); Assert.Null(Tree.At(t, "lint.cache")); Assert.Contains("# Work", next); Assert.Equal(nl == "\n" ? 0 : next.Count(c => c == '\n'), next.Count(c => c == '\r'));
    }

    [Fact]
    public void GitLab_shared_commands_and_variables_are_used()
    {
        var t = Tree.Yaml(Write(".gitlab-ci.yml", "variables:\n  A: b\ndefault:\n  before_script:\n    - pip install -r requirements.txt\ntest:\n  script: pytest\n"))[0];
        Assert.Equal("$CI_PROJECT_DIR/.pip-cache", Tree.At(t, "variables.PIP_CACHE_DIR")); Assert.Equal("b", Tree.At(t, "variables.A")); Assert.NotNull(Tree.At(t, "default.cache")); Assert.Null(Tree.At(t, "test.cache")); Assert.NotNull(Tree.At(t, "test.interruptible"));
    }

    [Theory]
    [InlineData("t:\n  script: npm ci --cache x\n", "job-cache"), InlineData("t:\n  script: yarn install\n", "job-cache"), InlineData("t: { script: npm ci }\n", "job-cache"), InlineData("variables: {}\nt:\n  script: npm ci\n", "job-cache")]
    [InlineData("t:\n  script: npm test && ./x.sh\n", "old-runs"), InlineData("t:\n  environment: live\n  script: npm test\n", "old-runs"), InlineData("t:\n  script: npm run build:publish\n", "old-runs"), InlineData("t:\n  extends: .x\n  script: npm test\n", "old-runs"), InlineData("after_script:\n  - ./x\nt:\n  script: npm test\n", "old-runs"), InlineData("t:\n  script: echo a | ssh b\n", "old-runs"), InlineData("t:\n  script: yarn ship\n", "old-runs"), InlineData("t:\n  script: npm token revoke x\n", "old-runs"), InlineData("t:\n  script: echo $(./x)\n", "old-runs")]
    public void GitLab_leaves_the_unclear_to_a_person(string text, string check) { var f = One(".gitlab-ci.yml", text, check); Assert.Empty(f.Edits); Assert.NotNull(f.Manual); }

    [Theory, InlineData(""), InlineData("variables:\n  a: b\n"), InlineData("variables:\n  - name: a\n    value: b\n"), InlineData("variables:\n- group: g\n")]
    public void Azure_gets_a_cache_before_the_packages(string variables)
    {
        string next = Write("azure-pipelines.yml", "trigger: [main]\n" + variables + "stages:\n- stage: Build\n  jobs:\n  - job: A\n    steps:\n    - checkout: self\n    - script: |\n        npm ci\n        npm test\n      displayName: Test\n  - job: B\n    steps:\n      -   bash: npm ci\n");
        Assert.Equal(2, next.Split("task: Cache@2").Length - 1); Assert.Single(System.Text.RegularExpressions.Regex.Matches(next, @"\(Pipeline.Workspace\)/\.npm")); Assert.True(next.IndexOf("checkout: self") < next.IndexOf("Cache@2") && next.IndexOf("Cache@2") < next.IndexOf("npm ci")); Assert.Contains("displayName: Test", next);
    }

    [Theory, InlineData("steps:\n- script: yarn install\n"), InlineData("variables: {a: b}\nsteps:\n- script: npm ci\n"), InlineData("steps:\n-\n  script: npm ci\n"), InlineData("steps: [{ script: npm ci }]\n")]
    public void Azure_leaves_the_unclear_to_a_person(string text) { var f = One("azure-pipelines.yml", text, "job-cache"); Assert.Empty(f.Edits); Assert.NotNull(f.Manual); }
}
