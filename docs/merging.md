# Merging

> **Safe to merge** = every required CI check on the PR is green **and** every checklist item in the PR description that applies is ticked.

## What CI checks

`.github/workflows/ci.yml` runs on every PR to `v17/dev` or `v17/main` and on every push to `v17/main`. The same checks apply to both branches, so a PR from `v17/dev` to `v17/main` should hold no surprises.

A push to `v17/main` with a version that npm or NuGet doesn't have yet also runs `.github/workflows/release.yml`, which runs these checks again and then publishes both packages ([releasing.md](releasing.md)). Merging a version bump into `v17/main` is a release.

## Release lines

Each supported Umbraco major has its own branches, and all three lines get product updates and fixes:

| Umbraco | Branches | Umbrella | npm tag |
|---|---|---|---|
| 19 | `v19/dev`, `v19/main` | 19.x | `latest` |
| 18 | `v18/dev`, `v18/main` | 18.x | `sts-18` |
| 17 | `v17/dev`, `v17/main` | 17.x | `lts-17` |

Each branch carries its own copy of the workflows, so the checks and releases above apply per line. A change that several lines need lands on the oldest of them first and is then cherry-picked to each newer line, with one PR per line. Never merge a newer line into an older one.

| Check | Runs | Does not cover |
|---|---|---|
| `dotnet` | `dotnet test Umbraco.Mcp.slnx`, which also builds the demo site | Running the site |
| `npm` | `npm ci`, single toolkit copy (`@umbraco-cms/mcp-server-sdk` `1.3.0`, one copy), `npm run compile`, `npm test`, `npm run build`, `npm run check-browser` (bundles the dashboard and page chat JS with esbuild, to catch syntax errors and imports that don't exist) | Installing `umbrella-mcp` as a dependency, where npm ignores `overrides` (that is `e2e`); how the dashboard and chat look and behave |
| `e2e` | Boots the demo site on an empty SQL Server database, which runs the add-on's migrations, creates the API user, then runs `scripts/e2e.sh` and `scripts/pack-check.sh` | Upgrading an existing database, the dashboard and chat in a browser, undo, and a real AI tool |
| `guards` | `scripts/check-guards.test.sh`, `scripts/check-guards.sh`, gitleaks secret scan | — |
| `workflows` | `actionlint` on `.github/workflows` (syntax, expressions, job dependencies, shellcheck on `run:` scripts) | Whether publishing works: trusted publishing is only exercised by a real release |

When `e2e` fails, its last step prints the end of the site's log. You can run the same two scripts against your own demo site ([development.md](development.md#end-to-end-checks)).

### Guards

`scripts/check-guards.sh` prints `PASS`/`FAIL` per check:

| Check | Fails when | Fix |
|---|---|---|
| `hmac-key` | `demo-site/appsettings.json` has a generated `Imaging:HMACSecretKey` (the demo site writes one on boot) | Set `HMACSecretKey` back to `""` in `demo-site/appsettings.json` and commit that; move the key to `demo-site/appsettings.Local.json` so it doesn't come back (`docs/development.md`) |
| `no-local-deps` | an npm `dependencies` entry is a `file:`, `link:`, git or path reference | Use a registry version, or keep it in `devDependencies` + `external` (see [adding-a-product.md](adding-a-product.md), step 1) |
| `no-tracked-secrets` | a `.env`, `*.tgz`, `appsettings.local.json`, `demo-site/.mcp.json` or demo-site data/logs file is tracked | `git rm --cached <file>` |
| `readme-versions` | an `umbrella-mcp@<x>` in a README differs from the npm `version` | Update the README |
| `dashboard-imports` | a dashboard module (`src/Umbraco.Mcp/wwwroot/App_Plugins/Umbrella`) imports a name that the imported module doesn't export in the released branch of this major (`origin/v<major>/main`, or `GUARD_RELEASED_REF`), or that ref isn't available. A browser can keep an old cached copy of a released module, and the missing name leaves the Umbrella tab blank (`scripts/check-dashboard-imports.mjs`) | Put the new export in a new module and import it from there; never remove or rename a released export. Locally, `git fetch origin v<major>/main` first |

## Run it locally

```bash
dotnet test Umbraco.Mcp.slnx
cd npm && npm run compile && npm test && npm run build && npm run check-browser
bash scripts/check-guards.sh
docker run --rm -v "$PWD:/repo" --workdir /repo rhysd/actionlint:1.7.7   # the workflows check
```

## Branch protection

Set once, by hand, in GitHub → Settings → Branches (or Rules → Rulesets) for the `dev` and `main` branch of every line (`v17/*`, `v18/*` and `v19/*`):

- Require a pull request before merging.
- Require status checks to pass: `dotnet`, `npm`, `e2e`, `guards`, `workflows`. They only appear in the picker after the workflow has run once.
- Require branches to be up to date before merging.
- Block force pushes.

Branch protection is free on a public repository; on a private one it needs GitHub Pro.

## Merge method

Merge commits ("Merge pull request #N"), as before.
