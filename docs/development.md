# Development

How to build, run and test Umbrella from a fresh clone. How the code fits together: [architecture.md](architecture.md).

## Prerequisites

- **.NET 11 SDK** (the add-on and the demo site target `net11.0`).
- **Node.js 22.23.4 or later** (24.22.1+ on Node 24, 26.12.1+ on Node 26; `engines` in `npm/package.json`). An older Node only gets an `EBADENGINE` warning from npm.
- **bash** for the scripts in `scripts/`. On Windows, use Git Bash.

## First run

1. **Build the server.**

   ```bash
   cd npm
   npm install
   npm ls @umbraco-cms/mcp-server-sdk   # must show one 1.3.0, deduped
   npm run build
   ```

2. **Start the demo site** (Umbraco 19 with Forms, Automate and Engage, referencing the add-on project):

   ```bash
   dotnet run --project demo-site --launch-profile Umbraco.Web.UI
   ```

   It runs on https://localhost:44399 (and http://localhost:9399). The first start installs Umbraco unattended, with the admin `admin@test.com` / `SecurePass1234` (`demo-site/appsettings.Development.json`).

   **SQL Server is required.** Umbraco Engage does not run on SQLite: with the SQLite default in `demo-site/appsettings.Development.json` the site fails to boot with "Umbraco Engage does not support SQLite!" (seen with Engage 18.3.0). Run SQL Server locally, for example in Docker (pick your own `sa` password):

   ```bash
   docker run -d --name umbrella-sql -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD='<your sa password>' -p 14330:1433 mcr.microsoft.com/mssql/server:2022-latest
   ```

   Then put the connection string in the gitignored `demo-site/appsettings.Local.v19.json`:

   ```json
   {
     "ConnectionStrings": {
       "umbracoDbDSN": "Server=localhost,14330;Database=UmbracoUmbrellaV19Db;User Id=sa;Password=<your sa password>;TrustServerCertificate=True",
       "umbracoDbDSN_ProviderName": "Microsoft.Data.SqlClient"
     },
     "Umbraco": { "CMS": { "Global": { "InstallMissingDatabase": true } } }
   }
   ```

   `InstallMissingDatabase` lets the unattended install create the empty database (the login needs `CREATE DATABASE`; `sa` has it). Without it, create `UmbracoUmbrellaV19Db` yourself before the first start ([Unattended installs](https://docs.umbraco.com/umbraco-cms/get-started/installation/unattended-install)).

   **One database per major.** Each line (v17, v18 and v19) needs its own database: Umbraco migrates a database to the version that opens it, and an upgraded database won't open on the older major. The v17 line reads its connection string from the gitignored `appsettings.Local.json`; this line also loads `demo-site/appsettings.Local.v19.json`, after `appsettings.Local.json`, so its database wins. An environment variable does not work for this: `appsettings.Local.json` is added after environment variables and wins. The v19 site refuses to start while its connection string is still the one from `appsettings.Local.json`.

3. **Create the API user.** With the site running:

   ```bash
   NODE_TLS_REJECT_UNAUTHORIZED=0 node scripts/create-api-user.mjs
   ```

   It signs in as the demo admin, creates an API user in the Administrators group with the client id `umbraco-back-office-mcp`, and prints a generated client secret once. Arguments, all optional: `[baseUrl] [adminEmail] [adminPassword] [clientSecret]`; the secret can also come from `UMBRACO_CLIENT_SECRET`. When you run it again, pass the existing secret: it then sees the user can sign in and stops. Without it, it generates a new secret and fails because the user already exists.

4. **Configure the server.** Copy `npm/.env.example` to `npm/.env`, set `UMBRACO_CLIENT_SECRET` to the printed secret, and uncomment `NODE_TLS_REJECT_UNAUTHORIZED=0` (the demo site uses the ASP.NET Core development certificate). `npm/.env` is gitignored.

5. **Check it.**

   ```bash
   cd npm && npm run list-tools
   ```

   This prints every registered tool (`cms--`, `forms--`, `automate--` and `engage--`, `umbrella-health-check`, `get-recipe`, and the three Umbrella AI tools unless the site has it off).

6. **Use it from an AI tool.** Create `demo-site/.mcp.json` (gitignored) to run the local build instead of `npx`:

   ```json
   {
     "mcpServers": {
       "umbraco": {
         "command": "node",
         "args": ["../npm/dist/index.js"],
         "env": {
           "UMBRACO_BASE_URL": "https://localhost:44399",
           "UMBRACO_CLIENT_ID": "umbraco-back-office-mcp",
           "UMBRACO_CLIENT_SECRET": "${UMBRELLA_CLIENT_SECRET}",
           "NODE_TLS_REJECT_UNAUTHORIZED": "0"
         }
       }
     }
   }
   ```

   Set `UMBRELLA_CLIENT_SECRET` to the same secret, restart your AI tool, and open `demo-site/` in it. Run `npm run build` again after changing the server, then reconnect.

## The plugins (Claude Code, Codex, Antigravity)

The marketplaces (`.claude-plugin/marketplace.json`, `.agents/plugins/marketplace.json`) and the multi-provider plugin (`plugins/umbrella/`) are plain files; nothing builds them. Check them locally:

### Claude Code

```bash
claude plugin validate .
```

```bash
claude plugin validate ./plugins/umbrella
```

Both print `Validation passed`. The plugin validator also warns that the plugin has no icon; that only matters for Anthropic's plugin directory.

To try the plugin without installing it, start Claude Code with it for one session:

```bash
claude --plugin-dir ./plugins/umbrella
```

It runs the released `umbrella-mcp` with `npx`, not the local build. `/reload-plugins` picks up edits to the plugin files.

To try the full install, add this checkout as a marketplace. This writes to your own Claude Code settings; `CLAUDE_CONFIG_DIR` set to an empty folder keeps it out of them:

```bash
claude plugin marketplace add ./
```

```bash
claude plugin install umbrella@umbrella --config base_url=https://localhost:44399 --config client_id=umbraco-back-office-mcp --config tls_reject_unauthorized=0
```

Then run `/plugin configure umbrella@umbrella` in Claude Code to add the secret. `claude plugin marketplace remove umbrella` removes it again.

### Codex

To test the Codex marketplace from this checkout:

```bash
codex plugin marketplace add .
codex plugin add umbrella@umbrella
```

Export `UMBRACO_BASE_URL`, `UMBRACO_CLIENT_ID`, `UMBRACO_CLIENT_SECRET` (and `NODE_TLS_REJECT_UNAUTHORIZED=0` for the demo site) before starting Codex.

### Antigravity

Validate and install from this checkout (run `agy plugin validate` without `--strict` in this multi-tool directory, because `.mcp.json` and `.claude-plugin`/`.codex-plugin` files emit expected multi-tool warnings under `--strict`):

```bash
agy plugin validate ./plugins/umbrella
agy plugin install ./plugins/umbrella
```

Then enable `umbrella` in **Customizations → Installed** (or `/plugin`) and fill in the four variables.

## Tests

```bash
dotnet test Umbraco.Mcp.slnx                                   # all .NET tests; also builds the demo site
dotnet test tests/Umbraco.Mcp.Tests/Umbraco.Mcp.Tests.csproj   # .NET tests only (use this while the demo site runs)
cd npm && npm run compile && npm test                          # strict tsc, then Jest
```

One fixture or test:

```bash
dotnet test tests/Umbraco.Mcp.Tests/Umbraco.Mcp.Tests.csproj --filter McpProductsHealthCheckTests
cd npm && npm test -- routing -t "prefixes the product"
```

Expected noise: Jest runs with `--experimental-vm-modules`, so every run prints an `ExperimentalWarning`. When a test imports a module that doesn't exist yet, the failure reads `Could not locate module ../x.js mapped as: $1`.

## End-to-end checks

Both scripts need the demo site running, `npm/.env`, and the API user.

- **`scripts/e2e.sh`** runs the local build (`npm run build` first) against the site: capabilities report Forms, Automate and Engage; every prefix has tools; descriptions are product-prefixed; switching off a tool group and setting Forms to read-only or to no destructive tools (checking `forms--delete-form` is gone) change the tool list; with no saved list every tool group is on, including ones such as `forms--get-server-info`; the Overview reports the add-on version, and `client-setup` returns the nine client configs for the API user's client id without the secret; and `umbrella-health-check`, `forms--list-forms` and `automate--list-automations` answer. It changes the site's default tool settings while it runs, and clears the API user's own settings for the run, and restores both afterwards, even when it fails.
- **`scripts/pack-check.sh`** packs `umbrella-mcp` and installs it with `npx` in an empty folder, the way users get it. There npm ignores the package's `overrides`, so this is the check that every product still shares one toolkit copy: it fails when `cms--`, `forms--`, `automate--` or `engage--` tools are missing. It also checks that no vendor tarball is packed.

## Try the weekly usage signal

The demo site has it switched off. To try it, listen on a port of your own and point the site there, in the gitignored `demo-site/appsettings.Local.json`:

```json
{ "Umbraco": { "Mcp": { "UsageSignal": { "Enabled": true, "Address": "http://127.0.0.1:5005" } } } }
```

`Umbraco:Mcp:UsageSignal:Address` takes HTTPS, or HTTP on this computer. The job sends last week only, so put two dates of last week (`yyyy-MM-dd`, comma-separated) in the `umbracoKeyValue` row `Umbraco.Mcp.UsageDays`, and make `lastRun` of `UmbrellaUsageSignal` in `umbracoDistributedJob` two days older.

## Before you commit

- **Stage files by name**, not with `git add -A`.
- **`demo-site/appsettings.json`:** Umbraco writes a generated `Imaging:HMACSecretKey` into it on boot when no key is configured. Set your own key in the gitignored `demo-site/appsettings.Local.json` (`{ "Umbraco": { "CMS": { "Imaging": { "HMACSecretKey": "<random>" } } } }`, loaded in Debug builds) and Umbraco leaves the tracked file alone. The committed value is `""`.
- **Never commit** `npm/.env`, `npm/vendor/*.tgz`, `appsettings.local.json`, `demo-site/.mcp.json` or anything under `demo-site/umbraco/`. They are gitignored.
- **New files in `demo-site/`** are ignored too, so local experiments stay local: only the files already in the repo are tracked. Add one on purpose with `git add -f`.
- **`bash scripts/check-guards.sh`** catches most of these, plus README versions that differ from the npm version.
- **Don't upgrade dependencies** as a side effect of other work.
- **Docs:** dates are DD-MM-YYYY. When behaviour or configuration changes, update `README.md`, `npm/README.md`, `src/Umbraco.Mcp/README.md`, `docs/architecture.md` (and `docs/images/architecture-map.html`) and `CLAUDE.md`.

Then open a PR: [merging.md](merging.md) covers the CI checks and the PR checklist.

## Gotchas

| Problem | Cause |
|---|---|
| `dotnet test Umbraco.Mcp.slnx` fails to copy files | The running demo site locks its build output. Stop it, or test the `.csproj` directly |
| Automate doesn't start in the demo site | It needs `Umbraco:Automate:UseNamedConnectionString=umbracoDbDSN`, which `appsettings.Development.json` sets |
| The server can't sign in to the demo site | `UMBRACO_BASE_URL` is `http://` (the token endpoint rejects HTTP), or `NODE_TLS_REJECT_UNAUTHORIZED=0` is missing for the development certificate |
| A product's tools vanish after `npm install` | A second copy of `@umbraco-cms/mcp-server-sdk` was installed, and the server skips that product. `npm ls @umbraco-cms/mcp-server-sdk` shows it |
| A `grep` in a script fails although the text is there | Under `pipefail`, `echo "$BIG" \| grep -q` can die with SIGPIPE on large output. The scripts use here-strings (`grep … <<< "$X"`) instead |
