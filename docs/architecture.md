# Architecture

How Umbrella works inside. For setup and configuration, see the [README](../README.md). This page describes the code as it is now. For the same in diagrams, open [`images/architecture-map.html`](images/architecture-map.html) in a browser.

## Two halves, one version

| | Add-on | Server |
|---|---|---|
| Package | NuGet `Umbraco.Community.Umbrella` | npm `umbrella-mcp` |
| Source | `src/Umbraco.Mcp/` (C#, `net10.0`) | `npm/` (TypeScript, ESM, Node 22.23.4+ / 24.22.1+ / 26.12.1+) |
| Runs | inside the Umbraco site | on the developer's machine, started by the AI tool over stdio |
| Job | detect products, store tool settings, health checks, client config per API user, record and undo what API users change | load product tool collections into one MCP server |

The add-on tells AI tools to run `npx -y umbrella-mcp@<add-on version>`, so both packages always ship with the same version. The source folders and namespaces keep their working name `Umbraco.Mcp`; only the package ids are "Umbrella".

```
src/Umbraco.Mcp/
  Detection/        product detectors (one per product) and the seams they use
  Capabilities/     builds the capabilities payload
  Api/              Management API controllers (capabilities, catalogue, tool settings for the defaults and per user, overview, client setup, connections, sessions, Umbrella AI)
  Overview/         McpOverviewService: status and findings for the dashboard and the health checks
  ToolSettings/     dashboard settings (defaults and per-API-user overrides) and the reported catalogues, in umbracoKeyValue
  Connections/      which API users the MCP server connected as, and which ones New connection created
  ApiUser/          resolves those users for the health check, and lists every API user for the dashboard
  HealthChecks/     the three checks in the "MCP" group (short rows over the overview's findings)
  Client/           MCP client config and the per-client snippets
  Rewind/           what API users changed, and undoing it (the Sessions tab)
  UmbrellaAi/       the chat on the site's pages: who may use it, links and codes, the request queue, rules and shortcuts
  Dashboard/        McpDashboardCacheStartupFilter: Cache-Control: no-cache for /App_Plugins/Umbrella/*
  wwwroot/App_Plugins/Umbrella/   the "Umbrella" backoffice dashboard (plain JS, no build step)
npm/src/
  core/             server startup, selection, filters, registration, routing, health
  modules/          one file per product: cms.ts, forms.ts, automate.ts, engage.ts
  types/            declarations for the product packages' ./collections (product-modules.d.ts)
tests/Umbraco.Mcp.Tests/   NUnit tests for the add-on
demo-site/          Umbraco 18 with Forms, Automate and Engage, referencing the add-on project
scripts/            API user setup, end-to-end check, pack check
```

## The add-on

### Product detection

Each product has a detector in `Detection/Detectors/`. Apart from CMS (always installed, version from `IUmbracoVersion`), every detector derives from `ProductDetectorBase` and only declares values:

| Member | Example (Forms) | Used for |
|---|---|---|
| `Id` | `forms` | Must equal the npm module's `id` |
| `DisplayName` | `Umbraco Forms` | Health checks and the dashboard |
| `AssemblyName` | `Umbraco.Forms.Core` | **Installed** = an assembly with this name is loaded |
| `ApiName` | `forms-management` | **Enabled** = a live controller carries `[MapToApi("forms-management")]` |
| `SectionAlias` | `Umb.Section.Forms` | The section the API user needs ("MCP API user" check); optional |

Detection goes through two seams, `ILoadedAssemblyProvider` (the AppDomain) and `IRegisteredApiProvider` (MVC action descriptors, not Swagger options), so tests can fake both. The version comes from the assembly's informational version, without the `+commit` suffix. Pick an assembly that holds the product's Management API and carries its version: Engage 18 ships `Umbraco.Engage.Core` as a package without an assembly, so Engage is detected by `Umbraco.Engage.Web`.

The add-on takes **no package dependency** on any product: detection is by name only. `McpCapabilitiesService` catches detector exceptions and turns them into a product issue, so one broken detector never breaks the endpoint. Detectors are registered in `McpComposer`; their order there is the order products appear everywhere else.

### Endpoints

All under `/umbraco/management/api/v1/mcp/`, tagged "MCP" in the Management API document (`/umbraco/openapi/management.json`; Umbraco 18 builds it with Microsoft.AspNetCore.OpenApi, not Swashbuckle). Actions never declare 401 or 403 with `[ProducesResponseType]`: Umbraco 18 adds both to every backoffice operation and throws on a duplicate, which fails the whole document with a 500 (`OpenApiContractTests`).

| Endpoint | Who may call it | What it does |
|---|---|---|
| `GET capabilities` | any backoffice user | Returns `{ addonVersion, umbrellaAi, products: [{ id, displayName, installed, enabled, version, issues, disabledCollections, disabledTools, readOnly, noDestructive, off, noSectionAccess, settingsScope }] }`. `disabledCollections` is `null` for a product without a saved list. `disabledTools` (`string[]`, unprefixed names) lists tools switched off one by one; missing or null means none. `off` means the server must not load the product; the other settings are still sent as stored. `noSectionAccess` (API callers only) means none of the caller's user groups grant the product's `SectionAlias`, so the server skips it as well. For an API caller the settings are resolved per product: that user's override if it has one (`settingsScope: "user"`), else the defaults (`"site"`). Non-API callers get the defaults. When the caller is an API user, records the connection for the "MCP API user" check |
| `POST catalogue` | API users only (403 otherwise) | The server reports every tool group it loaded: `{ umbrellaVersion, modules: [{ id, collections: [{ name, toolCount, readOnlyToolCount, nonDestructiveToolCount, sizeBytes?, readOnlySizeBytes?, nonDestructiveSizeBytes?, disabledByDefault?, tools? }] }] }` (`tools`: `[{ name, description, readOnly, destructive, sizeBytes? }]`, null from older servers; the counts and sizes are derived from it). Stored per caller (replacing that user's previous report) and merged per module into the shared catalogue. Modules whose id is not a detected product are accepted but not stored, and each merge drops any already in the shared row, so no API user can grow it |
| `GET overview` | Settings section | What the Overview tab and the health checks show (`McpOverviewService`): findings, products and API users: the connected ones, then the ones New connection created that have not connected yet (`connected` false, `lastConnected` null, sorted by name; built from `IMcpCreatedUserStore` and `IMcpApiUserDirectory`, never in findings or health checks, which filter on `connected`). `canManageUsers` is set by the controller: true when the caller's sections include Users, so the dashboard offers New connection, New secret and Disable. Each API user row has its user group names (`groups`, sorted) and the sections they grant (`sections`), its server version, last start and access per product (`full`, `noDestructive`, `readOnly` or `off`, with `scope` `site` or `user`, `toolCount` and `sizeBytes`: the tools and `tools/list` UTF-8 bytes its last start got with those settings, `McpToolCounts.Effective` / `McpToolCounts.EffectiveSizeBytes`; 0 for a product it did not load, that is off or whose section it lacks, null without a report or size data; `sectionAccess` false when its groups don't grant the product's section), plus their sums. A missing section raises no finding, since an API user without some products is often on purpose, and neither does a product that is not installed. The access table shows such a cell as "No access" instead of the level. An installed, enabled product that a connected API user's last start should have loaded (on for that user, section granted) but is missing from its own report is a products warning naming those users; only users with a report of their own count, and a product with issues or without its API already has its warning. Products carry `id`, `displayName`, `installed`, `enabled`, `version`, `issues`, the default `access`, `sectionAlias` (the detector's, null for CMS), and default `toolCount` / `totalToolCount` (against `McpCatalogueFallback.Highest`). The dashboard (`umbrella-overview.js`) shows the status banner beside the view switcher ("Everything is working", "Ready to connect", or the warnings grouped by area, with any info findings collapsed behind an "N notes" toggle), Default permissions cards (one per installed product with its version, default level and tool count, plus "Edit default permissions"; the top strip fills in the product's colour by `toolCount / totalToolCount`, the share of its tools on with the default permissions, over a muted track, and stays grey and dashed when the product is off), and the Connections table (`umbrella-access-table.js`: a row per API user with a status line under the name (Active when it connected in the last 7 days, otherwise Idle, or Waiting for first connection; `umbrella-activity.js`, with the full date/time in the tooltip), a muted "Default" per product that follows the defaults, the level in bold where the user has custom settings (the text lines up with "Default" and the level icon hangs to its left; "· N off" for switched-off tools), a greyed-out bold "Disabled" with the off icon for a product switched off for the user, "No access" without the section, and a bar that slides open under a row when it (or its chevron) is clicked, one at a time, with the row actions on one line: Edit permissions (Enable API user for a disabled one), Sessions, Info (the modal, including a bar of the tools on per product (each product's segment sized by its total tools and filled in its colour by the tools this API user gets) and per-product tool counts) and More, a menu with New secret, Disable API user and Forget connection) plus the "Client setup" modal (`umbrella-connect-modal.js` / `umbrella-client-setup.js`) |
| `DELETE connections/{userKey}` | Settings section | Forgets an API user's stored connection and its stored catalogue, and that New connection created it (404 when there was neither); its tool overrides are kept. The connection returns the next time the server signs in |
| `POST created-users/{userKey}` | Users section | Records that the New connection flow created this API user, so the Overview lists it before it connects (`Umbraco.Mcp.CreatedApiUser.<user key>`; a repeat keeps the first time). 404 when the key is not an API user |
| `GET client-setup?clientId=` | Settings section | The Overview's "Connect an AI tool": `{ clientId, configuredClientId, apiUsers: [{ key, name, clientIds }], clients }`. `clients` are the snippets filled in with `clientId` (default: `Umbraco:Mcp:ClientId`, else `umbraco-back-office-mcp`) and the address the request came in on. `apiUsers` are the API users with at least one client id (`IMcpApiUserDirectory`); a failing read logs a warning and leaves the list empty. 404 for a client id that is neither the configured one nor an API user's |
| `GET tool-settings` | Settings section | What the dashboard shows: the add-on version, products, the catalogue for the defaults view (per group the highest counts any existing API user reported, and `disabledByDefault` only when every report with the group sets it, `McpCatalogueFallback.Highest`; the shared catalogue before any user has its own report, and for a module no user reported, such as one that is off for everyone), and the defaults for all API users (disabled groups, `disabledTools`, read-only, no-destructive and off products), plus `apiUsers: [{ key, name, clientIds, state, lastReportedAt, overriddenProducts }]` for every API user (`IMcpApiUserDirectory`) |
| `PUT tool-settings` | Settings section | Replaces the defaults: `disabledCollections` (module id → group names), `disabledTools` (module id → tool names, at most 500 per product; missing clears them), `readOnlyModules`, `noDestructiveModules` and `offModules`. Unknown product ids are refused, a product in more than one level list is a 400, and so is `cms` in `offModules` (`McpProducts.RequiredId`: the server signs in through CMS); nothing is stored then |
| `GET tool-settings/users/{userKey}` | Settings section | One API user's `overrides`, its `catalogue`, `catalogueSource` (`{ kind: "user" or "latest" or "none", reportedAt, userName }`) and `noSectionAccess` (the ids of products whose section none of its groups grant, from `McpApiUserInfo.AllowedSections`; Permissions then leaves those products out of the user view). Without a report of its own, the catalogue is the most recent other user's, else the shared one; the dashboard then shows the groups without counts. 404 for an unknown or non-API user |
| `PUT tool-settings/users/{userKey}` | Settings section | Replaces that user's overrides, `{ overrides: { <productId>: { disabledCollections, level, disabledTools } } }` with `level` `full`, `noDestructive`, `readOnly` or `off` (`off` for `cms` is a 400). An empty map makes the user follow the defaults. 404 for an unknown or non-API user (checked first); 400 (nothing stored) for an unknown product id, a missing or invalid level, or names failing the rules below |
| `POST umbrella-ai/code` | any backoffice user who isn't linked (403 otherwise) | The caller's one-time code for [Umbrella AI](#umbrella-ai): `{ code, validSeconds }` |
| `POST umbrella-ai/connect` | API users only (403 otherwise) | `{ code, confirm }`: whose code it is, and with `confirm` links that person to the calling API user. `{ connected, person, extraRights }`; 404 for a code that doesn't work, 409 when somebody else uses the API user, 429 after five wrong codes |
| `DELETE umbrella-ai/link` | a linked person (403 otherwise) | Ends the caller's own link and drops their requests |
| `GET umbrella-ai` | Settings section | `{ allowed, people, rules, liveSite }`: whether the site allows Umbrella AI, who is linked to which API user, and the rules |
| `PUT umbrella-ai/people/{userKey}`, `DELETE umbrella-ai/people/{userKey}` | Settings section | Switches a person off or on (`{ enabled }`), or removes the link. Neither can make one. 404 for a person without a link, 409 where Umbrella AI is off |
| `PUT umbrella-ai/rules` | Settings section | Replaces the site's rules: `houseRules` (sent to the AI with every request), `sectionNotes` (block type alias → note, sent when the place has such a block) and `shortcuts` (everybody's ready-made requests). The dashboard has no page for them yet |
| `GET umbrella-ai/requests` | any backoffice user | What the chat polls: the caller's `state`, whether their AI is listening, their requests, the shortcuts and the connection, or the code while they aren't linked |
| `POST umbrella-ai/requests`, `DELETE umbrella-ai/requests/{id}`, `POST umbrella-ai/requests/{id}/again`, `/keep` and `/none` | a linked person (403 otherwise) | Adds, removes or resends one of the caller's own requests, or chooses one of the versions the AI offered, or none |
| `PUT umbrella-ai/requests/shortcuts` | a linked person (403 otherwise) | Replaces the caller's own shortcuts |
| `GET umbrella-ai/requests/next`, `GET umbrella-ai/requests/{id}/pictures/{pictureId}`, `POST umbrella-ai/requests/{id}/answer` and `/options` | the linked API user (403 for a person, 409 when nobody is linked to it) | The AI's side: take the next request (204 when there is none), read a picture, answer, or offer versions. `umbrella-mcp` doesn't use `/options` yet |
| `GET sessions` | Settings section, people only | One page of recorded sessions, newest last change first (`skip`, `take` 1–100, default 20). Filters: `userKey`, `search` (part of an item name, at most 100 characters), `kind` (`created`, `edited`, `published`, which includes unpublished, `moved`), `from` and `to`; a session matches when one of its changes matches every change filter. Each row has up to three item names, counts per kind and how many are undone. 400 for an unknown `kind` or a longer search. See [Sessions and undo](#sessions-and-undo) |
| `GET sessions/summary` | Settings section, people only | Everything stored, summed up for the top of the tab: sessions, changes, the latest session, changes per kind, the API users to filter by (every one the site has, then those of sessions whose user is gone), and changes and sessions per UTC hour (the browser makes local days of them). No item names |
| `GET sessions/{id}` | Settings section, people only | A session's changes, oldest first, each with what blocks undoing it (`block`, `canForce`, `by`), what undo would do to the live site (`live`) and, where it can be forced and the caller may read the item, `stateHash`. No content. 404 when there is no such session |
| `GET sessions/{id}/changes/{changeId}` | Settings section, people only | The snapshot next to the item now, field by field (values cut at 20,000 characters). 403 without permission to read the item |
| `POST sessions/{id}/undo` | Settings section, people only | `{ changeIds?, force?, stateHash? }`: undoes those changes, or the whole session, as the caller and with the caller's permissions. Answers `undone`, `skipped` and `failed`. `force` needs exactly one change id (400 otherwise) |
| `GET usage-signal` | Settings section, people only | `{ share, blockedBy, canAsk, example }` for the [weekly usage signal](#weekly-usage-signal): the answer (null until there is one), why it stays off whatever the answer (`setting`, `noAddress`, `umbracoTelemetry` or null), whether the Overview asks, and what a signal looks like |
| `PUT usage-signal` | Settings section, people only | Saves the answer for the site, `{ share }`. 400 without it, 409 for a yes while something blocks it; a no always works |

The store has no delete (`IKeyValueService` has none), so removing a row blanks it, and every reader skips blank or invalid values. Rows of users that no longer exist or are no longer API users are ignored everywhere: not listed, never the fallback catalogue, not counted.

Input is trimmed, de-duplicated and capped (`McpToolSettingsValidation`: 50 modules, 200 groups per module, 100 characters per name), so a stray client cannot bloat the database.

### Storage

Settings, catalogues and connections are kept in Umbraco's `umbracoKeyValue` table, so they survive restarts and are shared by every server of a load-balanced site. Sessions have [tables of their own](#sessions-and-undo).

| Key | Content |
|---|---|
| `Umbraco.Mcp.ToolSettings` | Default disabled tool groups per module, for all API users |
| `Umbraco.Mcp.DisabledTools` | Default switched-off tools, `{ "<productId>": ["name", …] }` (unprefixed names) |
| `Umbraco.Mcp.ReadOnlyModules` | Default products limited to read-only tools |
| `Umbraco.Mcp.NoDestructiveModules` | Default products whose destructive tools are left out |
| `Umbraco.Mcp.OffModules` | Default products the server does not load. The three level rows are exclusive |
| `Umbraco.Mcp.UserToolSettings.<user key>` | One API user's overrides, `{ "<productId>": { disabledCollections, level, disabledTools } }`. A product present is overridden in full; absent means it follows the defaults |
| `Umbraco.Mcp.Catalogue` | The most recent report from any user, merged per module (detected products only), with when it was reported. The fallback for a user without a report |
| `Umbraco.Mcp.UserCatalogue.<user key>` | That API user's last report, replaced on each start |
| `Umbraco.Mcp.Connection.<user key>` | When that API user last fetched capabilities |
| `Umbraco.Mcp.CreatedApiUser.<user key>` | When New connection created that API user. Blanked by Forget connection |
| `Umbraco.Mcp.UmbrellaAi.<user key>` | The API user a person is linked to for Umbrella AI, and whether the link is switched on. Here the key is the person's, not the API user's |
| `Umbraco.Mcp.UmbrellaAiRules` | Umbrella AI's house rules, section notes and shared shortcuts. Until it is saved, the built-in shortcuts apply |
| `Umbraco.Mcp.UmbrellaAiShortcuts.<user key>` | A person's own Umbrella AI shortcuts |
| `Umbraco.Mcp.UsageSignal` | Whether the site may send the weekly usage signal, `{ share, at, by }` |
| `Umbraco.Mcp.UsageDays` | The days of the last two weeks on which an AI tool used the site. Blanked by every answer |
| `Umbraco.Mcp.UsageWeekSent` | The Monday of the last week that was sent. A row of its own, so the job can't write an old yes over a new no |

### Settings per API user

A team can give each developer an API user, and the settings can differ per user without any change in the server:

- **Defaults and overrides.** The default rows apply to every API user. An override is per product and all-or-nothing: it holds that product's groups and level, so a product the user does not override keeps following the defaults, including later changes to them.
- **Resolved per caller.** `McpCapabilitiesService.GetCapabilities(apiUserKey, allowedSections)` takes the key and the section names of the API user that called `GET capabilities` (a product whose section is not among them gets `noSectionAccess`), and fills `disabledCollections`, `readOnly`, `noDestructive` and `off` for each product from that user's override (the level maps to the three booleans), with `settingsScope` `"user"`, or from the defaults with `"site"`. An override for a product the site no longer detects is ignored. A failing read of the overrides is logged and the caller gets the defaults.
- **Catalogue per caller.** The report of every start is kept per user, so the dashboard's counts and the version note no longer depend on who started last. Permissions shows a user's counts only from its own report; the defaults show the highest counts any API user reported. The shared row stays for sites where no user has reported yet.
- **Overview.** The version-mismatch finding is an info note, one per older `umbrella-mcp` version, naming the connected users with their own report that started it; the shared-row note applies only when none has a report.
- **Views.** `umbrella-dashboard.js` has a view switcher at the top left: Overview on top, Permissions and Sessions under it. The status banners of Overview and Sessions sit beside it, or under it when there isn't room (`umbrella-banner.js`).
- **Dashboard.** Permissions (`umbrella-tool-groups.js`) has a list on the left: "Defaults" first, then each API user except disabled ones (the server still returns them; the dashboard leaves them out of the list, opens the defaults when asked for one, and hides "Edit permissions" for them on the Overview), with a small blue dot marking users that override one or more products. On the right, a top card names the target (plus client id pill for an API user) and stretches one selectable tab per product (showing a top-docked "Custom" notch above the tool count for overrides, or "Follows default" otherwise; on Defaults each tab also has a top strip, like the Overview cards, that fills in the product's colour by its tools on, kept ÷ total, and slides when that changes). Below it, `umbrella-product-card.js` renders `<Product> Permissions`: when an API user follows defaults for that product it stays a compact header bar with a "Customise" button (which copies the saved defaults into an override); otherwise it expands into the full editor with the access ladder (Off · Read-only · No deletes · Full, each with the level icon from `umbrella-access.js`), a "tools on" bar (one fill in the toggles' blue for every product, tools available ÷ total, that slides when the count changes; the share math is in `umbrella-tool-share.js`), "Use defaults" for custom overrides, and filterable tool groups (`groups-change`, collapsible via Expand/Collapse on custom overrides) whose selected group lists its tools on the right with switches (`tools-change`), Read-only/Destructive badges, and filter reasons; the stored `disabledTools` keep names a level or a switched-off group hides ("kept tools") and are never pruned on save, as a report lists only the tools its API user may use; switched-off group names the shown catalogue doesn't list are kept too (`umbrella-save-logic.js`). A product missing from the user's own report (for example because it was off) shows the defaults catalogue's groups without counts.
- **Package manifest.** `umbraco-package.json` carries the NuGet package id and the add-on's version, which Umbraco's telemetry and the Marketplace use to count installs per version. `allowCacheBusting` is `false`, because Umbraco would otherwise add the version to the addresses of the files it names, and a module that another one imports as well would load twice and fail to define its element again. `PackageManifestContractTests` checks all three.
- **Caching.** The dashboard's files are ES modules without a version in their address. `McpDashboardCacheStartupFilter` (an `IStartupFilter`, so it runs before Umbraco's static files) sends `Cache-Control: no-cache` for `/App_Plugins/Umbrella/*`, so browsers revalidate them (304 when unchanged) instead of mixing modules from two add-on versions after an upgrade, which leaves the dashboard blank. A copy cached before the header existed still counts as fresh to the browser, so a released module's exports never change: a new export a newer module needs goes in a new file (`managementRequest` is in `umbrella-management-api.js`, not `umbrella-api.js`), and an old cached copy still has every name newer modules import.
- **New connection and the row menu.** The flow (`umbrella-new-connection-modal.js`, a sidebar modal from `umbrella-modals.js`) has three steps, Details, Access and Review, then a result screen. Creating runs in the browser as the signed-in user, through Umbraco's own Management API (`umbrella-users-api.js`, over `managementRequest` in `umbrella-management-api.js`): `POST user` (kind `Api`, the key made in the browser so a retry finds the same user, email and username `<client id>@umbrella.invalid`), then `POST created-users/{key}`, then `POST user/{id}/client-credentials` with a secret made in the browser (32 random bytes, base64url) and never sent to the add-on, then `PUT tool-settings/users/{key}` for the products not left on Defaults. Umbraco decides what the caller may do; a failed step can be retried, and a refused user or client id can be changed in place. The rules (client id suffix, group preselection, overrides) are in `umbrella-connection-logic.js`, which has no backoffice imports. The result screen shows the secret once, the AI tool picker (`umbrella-client-setup.js`) and polls `GET overview` every 5 seconds until the user has connected. A row's Info (`umbrella-api-user-info-modal.js`) shows its details; New secret (under More, `umbrella-new-secret-modal.js`) deletes the credential and adds it again with a new secret; Disable and Enable call `POST user/disable` and `POST user/enable`. Umbraco's modals (17 and 18) can't refuse a close by Escape or the backdrop, so only the flow's own Cancel and Done ask first.
- **Unsaved changes.** The page keeps the PUT body of the saved state and compares the current edits with it, so an undo is clean again. A footer pinned to the bottom, like a workspace footer, shows "Unsaved changes" with Discard and Save; `umbrella-dashboard.js` fills the window so it sits at the bottom of a short page. `confirmLeave()` asks with Umbraco's confirm modal before switching user, leaving the tab (`umbrella-dashboard.js`) or navigating elsewhere in the backoffice: `umbrella-unsaved-guard.js` cancels the router's `willchangestate` event, asks, and replays the navigation, like Umbraco's own workspaces. A browser close or reload gets `beforeunload`.

### Client config

`McpClientConfig` builds the `{ "mcpServers": { "umbraco": … } }` JSON. `McpClientSnippets` builds the nine snippets for one client id (Claude Code `.mcp.json` with `${UMBRELLA_CLIENT_SECRET}`, the `claude mcp add` command, the two commands that install the Claude Code plugin, Claude Desktop, VS Code with `inputs`, Cursor with `${env:...}`, Codex plugin commands + exports, Antigravity plugin install command, other clients), and `GET client-setup` returns them for the API user picked on the Overview. None contains a secret. A loopback site adds `NODE_TLS_REJECT_UNAUTHORIZED=0` (for the Claude Code plugin, `--config tls_reject_unauthorized=0`).

### Plugins (Claude Code, Codex, Antigravity)

The repository packages one multi-provider plugin bundle in `plugins/umbrella/` and two marketplace manifests at the repository root:

- **Claude Code:** `.claude-plugin/marketplace.json` (marketplace `umbrella`) lists `plugins/umbrella`. Its `.claude-plugin/plugin.json` declares four `userConfig` values (`base_url`, `client_id`, `client_secret` with `sensitive: true`, and `tls_reject_unauthorized`, default `1`), and its `.mcp.json` starts `npx -y umbrella-mcp@<version>` as the server `umbraco` with each value in an `UMBRACO_*` variable (or `NODE_TLS_REJECT_UNAUTHORIZED`) through `${user_config.<key>}`. Claude Code registers it as `plugin:umbrella:umbraco` and doesn't start it until every required value is set.
- **Codex:** `.agents/plugins/marketplace.json` (marketplace `umbrella`) lists `plugins/umbrella` with `policy.installation = "AVAILABLE"` and `policy.authentication = "ON_INSTALL"`. `plugins/umbrella/.codex-plugin/plugin.json` starts `npx -y umbrella-mcp@<version>` as `umbraco` and lists `UMBRACO_BASE_URL`, `UMBRACO_CLIENT_ID`, `UMBRACO_CLIENT_SECRET` and `NODE_TLS_REJECT_UNAUTHORIZED` in `env_vars` so Codex forwards them from the user's environment.
- **Antigravity:** `plugins/umbrella/.antigravity-plugin/plugin.json` declares the plugin metadata (`$schema: https://antigravity.google/schemas/v1/plugin.json`, `logo: assets/logo.png`, `suggestedPrompts`), and `plugins/umbrella/mcp_config.json` starts `npx -y umbrella-mcp@<version>` as `umbraco` with `env` interpolating `${UMBRACO_BASE_URL}`, `${UMBRACO_CLIENT_ID}`, `${UMBRACO_CLIENT_SECRET}` and `${NODE_TLS_REJECT_UNAUTHORIZED}` from `variables`.
- **Shared assets & skills:** `plugins/umbrella/skills/health/SKILL.md` (`name: health`) provides `/umbrella:health` (Claude Code), `$health` (Codex) and `/health` (Antigravity). `plugins/umbrella/skills/chat/SKILL.md` (`name: chat`) does the same as `/umbrella:chat`, `$chat` and `/chat`, and starts listening for Umbrella AI requests. `plugins/umbrella/assets/logo.png` is shared by Codex and Antigravity.

- **Branch:** the dashboard's commands reference `MarcusK00/Umbrella#v18/main` (`McpClientSnippets.PluginMarketplaceSource`) and `https://github.com/MarcusK00/Umbrella/tree/v18/main/plugins/umbrella` (`McpClientSnippets.AntigravityPluginSource`), the released branch, so it never offers a version the registries don't have yet.
- **Contract:** `ClaudePluginContractTests`, `CodexPluginContractTests` and `AntigravityPluginContractTests` check that the marketplace and plugin names equal `McpClientSnippets.PluginMarketplace` and `PluginName`, that every manifest's `version` equals the add-on's, that every MCP server runs `McpClientConfig.NpxArgs(<add-on version>)` under `McpClientConfig.ServerName`, and that all required variables/options are declared.
- **Not in the npm package:** the plugin files live only in the repository; nothing in `npm/` or the NuGet package changes for them. The add-on writes no files: the site where the add-on runs is often not where the AI tool runs (Umbraco Cloud, editors without the source), and a shared file would sign everyone in as one API user.

`McpOverviewService` (`Overview/`) gathers the status, findings, products and API users once. The three health checks render the same findings through `McpHealthCheckRows` as short rows, and the dashboard renders them in full. The pointer to Settings → Umbrella (`McpHealthCheckRows.DashboardPointer`) is only in the "MCP client setup" description, so it shows once when the group runs.

## Umbrella AI

`UmbrellaAiGate` excludes Production in both ASP.NET and Umbraco, and a site can switch the feature off with `Umbraco:Mcp:UmbrellaAi:Enabled` (default `true`). The capabilities flag `umbrellaAi` must be explicitly true for `server.ts` to register the tools and the `umbrella-ai` prompt. Missing or null keeps them off.

Links between a person and an API user are one-to-one, and `McpUmbrellaAiConnectController` is the only way to make one, for everybody. `POST umbrella-ai/code` gives a signed-in person who isn't linked a code (`UmbrellaAiCodes`, in memory: six characters, 10 minutes, one use, the same code when asked again; returned as `{ code, validSeconds }`, so a wrong clock in the browser doesn't matter), and the page chat shows it in a sentence for the AI tool. While the person isn't linked, `GET umbrella-ai/requests` carries the code only as long as it works, so the chat replaces one that was used or lost in a restart. Once linked, the chat loads the page again (or offers to, when something is typed on it), because the site sends sections and drafts only to a linked person. The tool `connect-umbrella-ai` sends it to `POST umbrella-ai/connect` as the API user: without `confirm` that only says whose code it is and what the API user may do beyond that person (`extraRights`, a warning, never a block), with `confirm: true` it links. So neither side can link the other alone. Five wrong codes from one API user within 10 minutes give 429. `DELETE umbrella-ai/link` is the chat's Disconnect; somebody an administrator switched off can't use it to get a new code (`StateOfAsync` checks that before it looks at the API user). After a confirmed connect, `umbrella-ai.ts` forgets whom it listened to before (`listeningTo`), so the new person's requests arrive. Codes are never logged. `McpUmbrellaAiController` (Settings) lists the links and can only switch one off or on, or remove it. `GET umbrella-ai` also says `liveSite`, to tell a missing setting from a live site. In the dashboard, `umbrella-ai-people.js` (wording in `TEXT`, no backoffice imports) only shows the Umbrella AI tag on a connection somebody uses. `UmbrellaAiPageStartupFilter` adds the page UI. The chat (`page/umbrella-chat*.js`) has two modes, **Browse** and **Edit** (`browse` and `point` in code), one fixed blue, and Disconnect behind its status line. `McpAsksController` connects it to the AI through an in-memory `AskQueue`. In code one request is an `Ask`, as "request" already means HTTP there; users read "request". A place can carry `area` (its position in page pixels), `near` (up to nine neighbours, each with a `side`, a `distance` and the element) and `html` (at most 4,000 characters). Only the AI gets `near` and `html` (`AskResponse.ForAi`); the browser, which polls the list, does not (`AskResponse.From`). An answer to the AI's question has no places of its own, so `PlacesOf` follows `ReplyTo` to the request that has them. In the browser, `page/umbrella-ask-nearby.js` works both out: `nearby()` finds the element around an area, up to four inside it and the nearest on each side, and `htmlOf()` copies the HTML into a document of its own and takes out what can't be seen, scripts, comments, what somebody typed and tokens. A menu that stays in view while the page scrolls is no neighbour, as its place says nothing about the area. In `umbrella-ai.ts`, `defaultAskRequest` uses the same session transport as CMS requests. Every request names the site's address (`siteUrl`, the server's `UMBRACO_BASE_URL`), because a place only carries the path of its page. Pictures from a request are saved in the upload folder (`createPictureStore(uploads.path)`), so the AI can put one in Media straight away. `WAIT_DESCRIPTION` tells the AI how to work: file changes are live at once, content is saved as a draft, and no searching the disk for the project. Polling isn't recorded; a request answered `done` is listed in Sessions. Rewind records what the AI changes under the API user, with no separate session per request.

How a page knows the person differs from the Umbraco 19 line, so take care when cherry-picking (see `UmbrellaAiPageStartupFilter` and `page/umbrella-ask-server.js`):

- **The page.** Umbraco 18 has two backoffice cookies. Working in the backoffice renews only the "exposed" one (`Constants.Security.BackOfficeExposedAuthenticationType`), so that is asked first, then the login cookie.
- **The chat's calls.** The Management API takes only bearer tokens, and the real one is in a cookie that no script can read. The chat sends `Authorization: Bearer [redacted]`, as the backoffice does, and Umbraco puts the token in. After a 401 it renews the token once, under the backoffice's own web lock (`umb:token-refresh`), and tries again.
- **Drafts.** The preview cookie must hold a real token for the person, from `IPreviewTokenGenerator`. It is set on this one request only, and replaces one the browser sent.

Two ways open a page with the chat in `Edit`, both through `openInChat` (`umbrella-ai-open.js`): "Open in Umbrella AI" in the content editor (`umbrella-ai-menu-item.js`, shown by the condition in `umbrella-ai-condition.js`) and "Open Umbrella AI" on the Overview. Both show only when `umbrella-ai-allowed.js` says the person gets the chat, from the `state` of `GET umbrella-ai/requests`. The tab opens before anything is awaited, as browsers block a later one. `umbrella-ai-address.js` (no imports) works out the address, ending in `#umbrella-ai`, which the chat reads and takes off. Umbraco makes the heaviest item in the menu of Save and preview the button itself, and its own has weight 100, so keep ours (50) below that.

## Sessions and undo

The add-on records what each AI session changed in the CMS and lets a person undo it, for one item or the whole session. In code, settings and here it is called Rewind (`Rewind/`); users read "Sessions". The CMS's notifications tell it about content, media and types, and only those can be undone (content, elements and media). Everything else the tools change, in every product, and finished requests are [listed only](#listed-only-tools-and-requests).

### Sessions

The server sends these headers (`npm/src/core/session-headers.ts`), the first two on every request:

| Header | Value |
|---|---|
| `X-Umbrella-Session` | A new GUID each time the server starts |
| `X-Umbrella-Client` | The AI tool's name from MCP `clientInfo`, printable ASCII, at most 50 characters. Missing until the tool has introduced itself |
| `X-Umbrella-Tool` | The registered name of the tool that makes the request, for example `forms--create-form`. Only for tools without `readOnlyHint: true`. `tool-registrar.ts` binds the name to the call (`tool-context.ts`, an `AsyncLocalStorage`) |

They only group and name changes; who made them always comes from the access token. An API user is recorded when the server has connected as it, or when the request has a GUID in the session header (so it stays recorded after **Forget connection**). Without the header, changes are grouped per API user. A session is stored on its first change. It ends after 30 minutes without changes, after 24 hours, or when something in it is undone, so **Undo session** can't reach back over days of a server left running.

### Recording

`RewindNotificationHandlers` passes Umbraco's notifications to `RewindRecorder`. For documents, elements and media:

- **Before a write** ("-ing" notifications) the item's stored state is read again, as the object in the notification already holds the new values. The session's first read becomes the **snapshot**: name, property values per culture and segment for draft and published, languages, template and parent. Sort order is left out. A snapshot over 2 MB isn't kept.
- **After the write** the item is read once more. A hash of that state is the **fingerprint**, what the session left. When a later write finds that somebody else has written in between, the entry is marked with their name.
- **The write comes after the commit.** The "-ing" handlers run inside Umbraco's transaction, and a failed nested scope would roll the whole save back. So they keep what they read in memory, and it is stored once the scope context reports the commit (`RewindScope`). Nothing throws from there, as that would turn a stored save into an error: a failed write is logged and the session is marked incomplete. A process that stops in between loses that change.
- **Publishing with descendants** runs in the background without a user or request. The state from before is held until the published notification, and the item's `WriterId` says which API user it was (one that has connected). Other publishes without a user, such as scheduled ones, aren't recorded.
- **Order.** Parallel writes can call back in any order, so an entry is worked out from all the writes kept about its item (`RewindHistory`, `RewindEntries`), tested over every order by `RewindOrderTests`. This memory is per process.
- **Permanent deletes** mark the entry deleted and remove the item's snapshots from every session, also for a person's delete and while recording is off.
- **Listed only**, without a snapshot: document types, media types, data types, templates, dictionary items, and moving or trashing element folders.

### Listed only: tools and requests

Forms, Automate and Engage raise no CMS notifications, and neither does much of the CMS that Rewind follows. The add-on can't depend on the products, so `RewindToolFilter`, a global MVC filter, looks at the request instead. It lists a request when it isn't a GET, names a tool of a product the site has, comes from a recorded API user and succeeds.

- **`RewindToolChange`** works out the item, its name and what happened from the action's arguments, its answer and the address alone. A GUID is the item's key as it is; any other id is hashed with the product and the part of the address after the version, so persona 3 isn't goal 3. The request's ids are read before the action, as Engage's server sets a new item's id on the request's own object. The CMS names a new item in the `Umb-Generated-Resource` header, so the entry is made after the result.
- **No doubles.** `RewindNotificationHandlers` mark a request they followed (`RewindFollowed`), and its `cms--` tool isn't listed on top, except for sorting. Publishing with descendants is followed in the background, so its tool is never listed.
- **Left out:** checks, tests and temporary files. The names of members, users and form entries aren't kept, and not looked up either.
- **A finished request** is listed by `McpAsksController` when the AI answers `done`: its text (the first 100 characters), the page and the AI's answer. An AI that edits site files makes no request the site could follow, so its own words are all there is.

Both are stored through `RewindRecorder.Noted`, as the item types `Tool` and `Ask`, one entry per session and item. `umbrellaChange.detail` has the rest as JSON (`RewindToolDetail`: product and at most 20 tools; `RewindAskDetail`: page and answer). They have no snapshot, and `RewindUndoPlanner` blocks them as `notSupported`.

### Why not Umbraco's own versions

Umbraco makes a content version only when publishing. A draft save overwrites the current version in place, so there is nothing to roll back to after the most common AI edit. Its rollback also refuses trashed content and doesn't publish.

### Tables and settings

`RewindMigrationPlan` (a package migration; its name stores the reached step, so it must not change) creates two tables, and adds the `detail` column to those of an earlier version:

| Table | One row per |
|---|---|
| `umbrellaSession` | Session: API user, client session id and name, first and last change, closed, incomplete |
| `umbrellaChange` | Session and item: type, key, name, what happened, who else edited in between, snapshot, fingerprint, undone when and by whom, detail (for a tool or a request) |

| Setting | Default | Meaning |
|---|---|---|
| `Umbraco:Mcp:Rewind:Enabled` | `true` | Record changes |
| `Umbraco:Mcp:Rewind:RetentionDays` | `14` | Days a session is kept after its last change (at least 1) |

`RewindCleanupJob`, a daily distributed job, removes older sessions, also while recording is off. Snapshots are copies of content and can hold personal data: they never go to the MCP server, and the log gets exception types and error codes but never their messages (`RewindLog`), as those can quote content.

### What undo may overwrite

`RewindUndoPlanner` decides, and the tab shows the answer for each item before anything is written; permissions are only checked on undo. The blocks:

| Block | When | Undo anyway |
|---|---|---|
| `editedSince` | The item's state differs from the fingerprint | Yes |
| `editedInBetween` | Somebody else edited it between two of the session's writes | Yes |
| `holdsOthersItems` | Putting it in the recycle bin, unpublishing it or moving it would take along what others made, changed or published below it (`RewindOthers`) | No |
| `parentGone` | Its old parent is missing or in the recycle bin | No |
| `notSupported`, `tooLarge`, `deleted`, `alreadyUndone`, `noPermission` | As named; an edit to media alone is not supported | No |

Only the state is compared, not the last writer: sorting also sets the writer, and an item exactly as the session left it holds nobody else's work. **Undo anyway** is for one change at a time and sends the `stateHash` the person saw, so an item written since is skipped.

Each item is undone in a transaction of its own that holds its tree's write lock from the check to the write. The session is closed first, so what the AI writes meanwhile goes into a new one; the recorder's lock is never waited for while a tree is locked. The order is: moved and trashed items (parents first), other content, what goes offline (deepest first), created items into the recycle bin, and what goes back into the bin. `RewindRestorer` writes through Umbraco's services: back to its place, the published values and publish, the languages to unpublish, then the draft. It reads the item back and rolls back when it isn't as expected. Properties, languages and templates that no longer exist are skipped and named. Media only gets its place back. Nothing is deleted for good. Permissions are asked of Umbraco's own policies, as its document, element and media endpoints do (`RewindPermissions`).

### The tab

The tab is a log first, with undo as a quiet extra: its buttons show only where undo works, and nothing points out what can't be undone. `umbrella-sessions.js` shows the banner, `umbrella-session-activity.js` (one panel with a part per kind of change, and a bar per day, both also filters), search and a filter by API user, and a list grouped by day with one session open as a timeline; `umbrella-session-compare-modal.js` is Compare (its token is in `umbrella-session-modals.js`). The words and rules are in `umbrella-sessions-logic.js` and `umbrella-sessions-filters.js`, which import nothing and can be checked with plain `node`. The list, filters and summary are worked out on the server, as the list is paged. A row's avatar is the API user's, so one user looks as it does in Connections; the AI tool's name is only text, as it is whatever the client calls itself. The kinds' colours are UUI's meanings (created positive, moved or deleted danger, edited and published neutral), never the products' colours.

### Known limits

A publish schedule set after a session isn't noticed. An item put back lands last among its siblings. Several servers, or parallel AI sessions on one API user, can record writes in the wrong order. A person who changed an item and then put the AI's exact version back gets no warning. Only one of several people who edited during a session is named. Large sessions take some seconds to open.

## Weekly usage signal

One anonymous message for each week in which an AI tool used the site, so that real use can be told from downloads by bots. `src/Umbraco.Mcp/UsageSignal/`:

- **`UsageSignalAddress.Released`** is where it goes. It is null for now, and then nothing is asked, noted or sent.
- **`UsageSignalGate`** decides whether anything may happen: the setting, an address, Umbraco's telemetry level (not Minimal) and a person's yes. What can't be read counts as a no.
- **`UsageFilter`**, a global MVC filter, sees use: a request of an API user with a GUID in `X-Umbrella-Session` and a name in `X-Umbrella-Client`. The server sends that name only once an AI tool has connected, so starting it isn't use. A tool that only calls anonymous endpoints, such as `cms--get-server-status`, isn't seen, as Umbraco doesn't know the caller there. `UsageNotes` looks at the gate and stores the date (UTC) at most every ten minutes per server.
- **`UsageSignalJob`**, a daily distributed job, sends last week (Monday to Sunday, UTC) once: `POST <address>/v1/signal` with `{ "umbrella": "18", "days": "1" | "2-4" | "5-7" }` (`WeeklySignal`). Any 2xx means it arrived; otherwise it tries again the next day, until the week after is over. It also removes days older than two weeks, while the signal is off too.
- **`UsageSignalSender`** makes its own `HttpClient`, never one of `IHttpClientFactory`: a site can give all of those a user agent, headers or a retry, which would say whose signal it is or count it twice. No redirects, cookies or trace id. `UsageSignalSenderTests` checks the headers against a real listener.

Another field needs a new question, as people said yes to these two. Failures are logged at Debug, with the exception's type only. The question and the line at the bottom of the Overview are in `umbrella-usage-signal.js`.

## The server

### Startup

`npm/src/core/server.ts`, in this order:

1. **Sign in.** `initializeUmbracoFetch` with the three `UMBRACO_*` variables (missing → exit). API calls then go through a second toolkit client, set with `setCustomTransport`, that adds the [session headers](#sessions).
2. **Load CMS** and install the client context with the CMS client as the default.
3. **Credentials check.** `getUserCurrent()` fails fast (exit), and its result is the `user` that `collection.tools(user)` needs. `describeStartupError` (`startup-error.ts`) names the cause in the exit message: the site is not reachable (a socket error code such as `ECONNREFUSED`), its certificate was not accepted, or the token request was refused (bad credentials); anything else keeps the general message and prints the raw error.
4. **Version check.** The site's version goes to CMS first (`LoadedModule.setUmbracoVersion`), so CMS can offer tools that need a newer minor (CMS 17 gated tools on 17.4 and 17.6; CMS 18.3.0 gates five tools on 18.1, such as `create-and-publish-document`). Then the check against Umbraco major 18 (the toolkit's `checkUmbracoVersion`). A mismatch does not stop startup: its message goes into the server instructions and `umbrella-health-check`.
5. **Capabilities.** `fetchCapabilities()` returns `ok`, `no-addon` (HTTP 404) or `unavailable`, trying once more after `unavailable`. `unavailable` fails closed: every loaded module is read-only (`siteReadOnly`) and forced modules are skipped. The add-on answers 503 when it can't read its settings (`GetCapabilitiesForMcpServer`).
6. **Select modules** (below).
7. **Phase 1: load** each selected product module. A product package that isn't installed, or that has its own nested toolkit copy, is skipped with an issue. A load failure becomes an issue, never a crash.
8. **Create the `McpServer`.** Its `instructions` are fixed at construction, so they can only be built once phase 1 knows which modules loaded.
9. **Phase 2: select** the tools each module offers, through its filters (below). This happens for every module before any tool is registered, because a tool's description may only point at tools the API user gets.
10. **Phase 3: register** the selected tools.
11. **Report the catalogue** to the site (only when the add-on answered). A failure becomes a note in `umbrella-health-check`.
12. Register `umbrella-health-check` and `get-recipe`, then the optional Umbrella AI tools and prompt, then `useDraft202012ToolSchemas(server)`, which must run after every `registerTool`.

With `--list-tools`, the process prints the sorted tool names after startup and exits instead of connecting to stdio. It still reports the catalogue.

Failure rules: CMS always loads, and a CMS registration failure or a duplicate tool name stops startup. Product modules fail in isolation, and every failure shows in `umbrella-health-check`.

### Module selection

`selectModules()` decides per module, first match wins:

1. `required` (CMS) → load.
2. Switched off in the backoffice (`off` in capabilities) → skip, with `switchedOff` set. This wins over forcing, as the site's restrictions always apply. `umbrella-health-check` shows the reason as a note, not an issue.
3. The API user has no access to the product's section (`noSectionAccess` in capabilities) → skip, with `noSectionAccess` set. The product's API would refuse every tool, so this wins over forcing too. A note in `umbrella-health-check`, not an issue: an API user without some products is often on purpose.
4. Listed in `UMBRACO_MCP_MODULES` → load, unless the capabilities are unavailable (the site may have switched it off) → skip.
5. No add-on, or capabilities unavailable → skip.
6. Not installed, not enabled, unknown version, or a major other than the module's `expectedMajor` → skip.
7. Otherwise → load.

The reason is kept and shown in `umbrella-health-check`.

### Product modules

A module (`npm/src/modules/<id>.ts`) is data plus a dynamic import:

```ts
{ id, displayName, toolPrefix: `${id}--`, packageName, expectedMajor, description, useWhen, defaultDisabledCollections?, toolPatches?, required?, load() }
```

Before a product module loads, `checkPackageMajor` (`sdk-instance.ts`) reads the installed package's version. A package for another major than `expectedMajor` (for example a checkout whose `node_modules` still holds the v18 packages) skips the module with an `umbrella-health-check` issue; for CMS, which must load, it is only an issue. Its tools would describe another API version and fail in ways that look like product bugs.

`load()` imports the product package's `./collections` entry point and returns its `collections`, `allModes`, `allModeNames`, `allSliceNames`, `createApiClient` and, optionally, `setUmbracoVersion` (CMS only; its `load()` also calls `setAllowFilePathUploads(true)`, so media tools accept local file paths as in the standalone CMS server, but only from the folders in `UMBRACO_ALLOWED_MEDIA_PATHS`. `upload-folder.ts` adds a temporary folder to those at startup and removes it when the server ends, also at a signal; when it can't make one, everything else still loads and `umbrella-health-check` says so. `cms-upload-patches.ts` names the folders in the descriptions of the upload tools. It is never the folder the AI tool works in, as that can hold secrets and media is public). Absent products are never imported. `npm/src/modules/index.ts` lists the modules, CMS first, because it is the default module for unprefixed filter entries.

### Per-call client isolation

The toolkit (`@umbraco-cms/mcp-server-sdk`) keeps **one process-wide** API client provider (`configureApiClient` / `getApiClient`), but each product needs its own generated client. `client-context.ts` installs a provider once that reads the current product's client factory from an `AsyncLocalStorage`, and `tool-registrar.ts` wraps every handler in `bindClient(loaded.createApiClient, handler)`. Concurrent calls to different products therefore each get their own client.

This only works because product handlers call `getApiClient()` lazily, inside the call. Nothing else may call `configureApiClient`, and the toolkit's `clientFactory` proxy path must not be used: either would replace the provider. The concurrency tests in `client-context.test.ts` and `tool-registrar.test.ts` guard this through the real registration path.

### Exactly one toolkit copy

The shared provider only exists once if every product uses the same toolkit copy. `npm/package.json` pins `@umbraco-cms/mcp-server-sdk` to `1.3.0` (the version the product packages pin) and forces it on every product with `overrides`. npm only applies `overrides` in the root project, though, and under `npx` `umbrella-mcp` is a dependency. For users, single-copy relies on every product package depending on a compatible toolkit version. `scripts/pack-check.sh` installs the packed package that way to catch a mismatch, and at runtime `checkSingleSdk` skips a product that has its own nested copy rather than letting it break the provider.

### Tool names, descriptions and routing

- **Names:** every product tool is registered as `<toolPrefix><tool name>` (`forms--list-forms`). Core tools have no prefix (`umbrella-health-check`, `get-recipe` and, when enabled, `connect-umbrella-ai`, `wait-for-request` and `answer-request`). Two modules registering the same final name stops startup (`DuplicateToolNameError`).
- **Descriptions** start with the product: `[Umbraco Forms] …` (`describeTool`), so keyword-based tool search finds the right product.
- **Output schemas:** each tool is registered with the toolkit's `getRegisteredOutputSchema(tool)`. It is the tool's `outputSchema`, except while dry-run is on (`UMBRACO_DRY_RUN`, which the toolkit reads itself from beta.48 on): then the mutation tools `withDryRun` intercepts get none, because their preview result would not match it and the MCP SDK would reject it.
- **Tool mentions:** product descriptions mention sibling tools by their unprefixed names ("use list-forms first"). `prefixToolReferences` rewrites each mention, in the description and in top-level input field descriptions, to the registered name: the module's own tool first, otherwise the only loaded product that has it. A mention of a tool this API user isn't offered (switched off, removed by the access level or a filter, or not allowed) stays as written, so a description never sends the AI to a tool it doesn't have. Ambiguous names (`get-server-info`) and nested field descriptions stay as they are too. Names are looked up among every tool, the switched-off ones included, so a mention never ends up at another product's tool of the same name.
- **Recipes.** `recipe-book.ts` holds the built-in workflows. `recipes.ts` filters them against the registered names after the product tools load. Every prefixed tool named in a recipe is a prerequisite. Calling `get-recipe` without a name lists the available entries. The optional `also` IDs and available linked recipes are combined in `recipePlan` order, with duplicate steps removed. When Umbrella AI registers `wait-for-request`, `RecipeServer` wraps its callback. The first call starts rendering the available `handle-a-request` plan before polling. Its `understand-site` step uses only registered, bound CMS reads in `recipe-site.ts`. Concurrent waits share one promise per server. The first successful response (including an empty poll) carries the context and releases the sample. Failed waits leave it for a retry. Preparation can delay a queued request by at most two seconds. Manual recipe calls always read afresh.

- **Tool patches:** `tool-patches.ts` lets Umbrella work around a product package bug without waiting for a release, or add a shorter way to call a tool. A `ToolPatch` can rewrite a tool's description and input shape and wrap its handler (inside the client context, so the wrapper can call the product's API). `registerModuleTools` applies the general patches first, then the module's `toolPatches[tool.name]`. The general patch widens a top-level `concurrencyToken` to string or number and passes a number on as a string, because the token is all digits and some clients send it as a JSON number. Forms (`forms-patches.ts`): the `query-analytics-*` tools default a missing `startDate` to 1,095 days before the end date, the longest range the API accepts (the package sends 0001-01-01, which the API refuses); `update-form` reads the saved form first and keeps its values for the top-level keys the caller left out (the package fills them with defaults, which reset `created`, `createdBy` and settings such as retention), except `id`, `pages`, `concurrencyToken` and the `updated*` keys. CMS (`cms-patches.ts`) preserves Razor line endings when creating a partial view. `cms-file-edits.ts` lets the four CMS tools that replace a whole file (`update-template`, `update-partial-view`, `update-script`, `update-stylesheet`) take `edits` instead, a list of `{ find, replace }`: in one Umbrella AI session, retyping whole templates took almost a quarter of the AI's working time. The patch reads the file, applies all edits or none, and hands the full text to the package's own handler, one call at a time per tool, as an AI can send several at once, so permissions, dry-run and Sessions see an ordinary update. Each `find` must be in the file exactly once; otherwise nothing is saved and the answer says which edit it was. A contract test checks that every patched tool exists in the package. Remove a patch once the package release Umbrella pins fixes the bug.
- **Routing instructions:** `buildRoutingInstructions` turns each loaded module's `description` and `useWhen` phrases into the server `instructions`, which most clients fold into the system prompt. Words shared between products (for example "workflow") are disambiguated inside the `useWhen` text. A contract test keeps the text for all modules under 2,200 characters. It ends with one fixed rule: read a tool's input schema before calling it, and never probe a tool with empty or guessed arguments.

### Filters and backoffice settings

`filter-config.ts` splits the toolkit's filter variables per module, then each module's slice goes through the toolkit's `createCollectionConfigLoader` and `shouldIncludeTool`. Filters match the product's unprefixed tool names.

| Input | Scope |
|---|---|
| `UMBRACO_TOOL_MODES`, `UMBRACO_INCLUDE_/EXCLUDE_TOOLS` | Per module: unprefixed entries → CMS, `forms:<value>` → Forms, `forms:*` → no restriction. The `*_TOOLS` lists also accept `forms--list-forms` |
| `UMBRACO_INCLUDE_SLICES`, `UMBRACO_EXCLUDE_SLICES`, `UMBRACO_READONLY`, `UMBRACO_NO_DESTRUCTIVE` | Every module |
| Dashboard: disabled groups (`disabledCollections`) | Become `excludeToolCollections` for that module. A saved `[]` means nothing is off |
| Module: `defaultDisabledCollections` | Become `excludeToolCollections` only when the site has no saved list for the module (`disabledCollections` is `null` or missing, no add-on, or capabilities unavailable). `umbrella-health-check` then names them. No module sets it: every tool group is on by default, and the contract test checks that |
| Dashboard: read-only (`readOnly`) | Always applied, ORed with `UMBRACO_READONLY`, since it can only remove tools |
| Dashboard: switched-off tools (`disabledTools`) | Not a filter: `registerModuleTools` skips a named tool after `shouldIncludeTool` and the destructive check, so an include list can't bring it back and a tool already removed by its group or level isn't counted. Names the product doesn't have are ignored. `umbrella-health-check` notes the removed ones (`disabledToolsRemoved` per product) |
| Dashboard: off (`off`) | Not a filter: `selectModules()` does not load the module at all (see Module selection) |
| Dashboard: no destructive tools (`noDestructive`) | Always applied, ORed with `UMBRACO_NO_DESTRUCTIVE`. Removes tools where `isDestructive(tool)` (`npm/src/core/destructive.ts`: `annotations.destructiveHint === true`) holds. Read-only is the stricter level and wins in the stored levels. Umbrella keeps no list of its own |

`buildEffectiveFilterInput` combines these: the saved site list, else the module's defaults. `UMBRACO_INCLUDE_TOOL_COLLECTIONS` and `UMBRACO_EXCLUDE_TOOL_COLLECTIONS` were removed in 18.1.0; `removedCollectionEnvVars` lists the ones still set, and `umbrella-health-check` notes that they are no longer read. The catalogue sent back to the site is built before filters, so the dashboard can also show groups that are switched off; it marks default-off groups with `disabledByDefault: true`, and the dashboard starts a product without a saved list from them.

### Health

`umbrella-health-check` (`health.ts`) reports first `access`: the API user's name and one sentence on what it can use (each loaded product with its level and tool count, the products whose section it lacks, the products switched off). Then the add-on status, the Umbraco version check, and for each module whether it was detected, installed, enabled, loaded, its `access` (`full`, `noDestructive`, `readOnly`, `off`, `noSectionAccess` or `notLoaded`, with `UMBRACO_READONLY` and `UMBRACO_NO_DESTRUCTIVE` counted), its tool count and its issues, plus notes: products without section access, products the site has but the server has no module for, unknown ids in `UMBRACO_MCP_MODULES`, tools switched off in the backoffice (worded "for this API user" when `settingsScope` is `"user"`), removed `UMBRACO_*_TOOL_COLLECTIONS` variables still set, default-off tool groups, a failed catalogue report, and a server version that differs from the add-on's. The report's `server.version` is the running umbrella-mcp. On the site, the "MCP client setup" check and the dashboard compare each connected API user's last reported `umbrellaVersion` with the add-on's version in the same way.

## The cross-language contract

These must match on both sides:

| What | C# | npm |
|---|---|---|
| Product ids | detector `Id` | module `id` |
| Capabilities payload (camelCase) | `McpCapabilities`, `McpProductStatus` | `CapabilitiesPayload` (`disabledCollections`, `disabledTools`, `readOnly`, `noDestructive`, `off`, `noSectionAccess` and `settingsScope` optional, for older add-ons; a missing or null `off` or `noSectionAccess` is `false`, a missing or unknown `settingsScope` is `"site"`) |
| Session headers | `RewindCallerProvider` | `session-headers.ts` (`X-Umbrella-Session`, `X-Umbrella-Client`, `X-Umbrella-Tool`; all optional for the add-on) |
| The product that can't be off | `McpProducts.RequiredId` | the module with `required: true` (`NpmPackageContractTests`) |
| Catalogue payload | `McpCatalogueReport` (accepts a null `readOnlyToolCount` and `nonDestructiveToolCount` and a missing `disabledByDefault` from older servers) | `CataloguePayload` |
| npm package name and bin | `McpClientConfig.NpmPackage` | `name`, `bin` |
| Version | csproj `<Version>` | `version` |

`NpmPackageContractTests` reads `npm/package.json` and checks the name, bin and version. Each side's unit tests cover its own half of the payloads; only `scripts/e2e.sh` checks the ids and payloads across both, against a running site. CI runs it in the `e2e` job.

## Tests

- **.NET:** NUnit 3 with hand-written fakes (`tests/Umbraco.Mcp.Tests/Fakes.cs`) at the detection seams. No Umbraco host is started.
- **npm:** Jest with no HTTP mocking. Network edges are injected as functions (for example `fetchCapabilities(request)`), and pure logic is tested directly. `npm/src/modules/__tests__/contract.test.ts` checks every module automatically: id and prefix format, `load()` fields, well-formed tools, unique prefixed names and the routing length budget.
- **End to end:** `scripts/e2e.sh` (local build against the demo site) and `scripts/pack-check.sh` (the packed package installed with `npx`). See [development.md](development.md).
