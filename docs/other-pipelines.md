# Other pipelines

Each example expects the `forebill` program on the PATH, for example from the container image you build with the `Dockerfile`. These examples have not been run on the services themselves.

## GitLab

```yaml
cost:
  rules: [{ if: $CI_MERGE_REQUEST_IID }]
  script:
    - git fetch origin "$CI_MERGE_REQUEST_DIFF_BASE_SHA"
    - forebill comment infra --since "$CI_MERGE_REQUEST_DIFF_BASE_SHA"   # needs GITLAB_TOKEN with the api scope
```

## Bitbucket

```yaml
pipelines:
  pull-requests:
    "**":
      - step:
          script:
            - git fetch origin "$BITBUCKET_PR_DESTINATION_BRANCH"
            - forebill comment infra --since FETCH_HEAD   # needs BITBUCKET_TOKEN
```

## Azure DevOps

```yaml
- script: |
    git fetch origin "$(System.PullRequest.TargetBranchName)"
    forebill comment infra --since FETCH_HEAD
  env: { SYSTEM_ACCESSTOKEN: $(System.AccessToken) }
```

## Slack and Teams

Put the webhook address in `FOREBILL_WEBHOOK` and run `forebill notify infra --since <commit>`.
