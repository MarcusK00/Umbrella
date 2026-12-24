<p align="center"><img src="docs/images/umbrella-icon.png" alt="Umbrella logo" width="128" height="128"></p>

# Umbrella

[![NuGet downloads](https://img.shields.io/nuget/dt/umbraco.community.umbrella)](https://www.nuget.org/packages/Umbraco.Community.Umbrella)

One MCP server for your Umbraco site. Umbrella detects which Umbraco products the site has installed and gives your AI tool (Claude Code, Codex, Antigravity, VS Code, Cursor, Claude Desktop) the tools for exactly those products.

| Package | Where it runs | What it does |
|---|---|---|
| [`Umbraco.Community.Umbrella`](https://www.nuget.org/packages/Umbraco.Community.Umbrella) (NuGet) | In your Umbraco site | Detects installed products, serves `GET /umbraco/management/api/v1/mcp/capabilities`, adds **MCP** health checks, and the **Umbrella** dashboard with the config for each AI tool and [undo for what an AI changed](#sessions-and-undo) |
| [`umbrella-mcp`](https://www.npmjs.com/package/umbrella-mcp) (npm) | On your machine, started by your AI tool | Stdio MCP server: CMS tools always, Forms, Automate and Engage tools when the site has them. Tools are prefixed `cms--`, `forms--`, `automate--`, `engage--`; `umbrella-health-check` explains what loaded and why |

The site only needs the NuGet package, but installing it doesn't connect your AI tool. Each person connects their own: on Settings → **Umbrella** → **Overview**, **New connection** creates their API user, its access and its client secret, and hands over the config for their AI tool ([Get started](#get-started)). The AI tool then starts `umbrella-mcp` with `npx`, which downloads it the first time.

**Using Claude Code, Codex or Antigravity?** Install the plugin ([Claude Code](#claude-code-plugin), [Codex](#codex-plugin) or [Antigravity](#antigravity-plugin)) instead of editing a config file. For Claude Code, there is nothing to download by hand:

```bash
claude plugin marketplace add MarcusK00/Umbrella#v19/main
claude plugin install umbrella@umbrella --config base_url=https://your-site --config client_id=umbraco-back-office-mcp
```

Then run `/plugin configure umbrella@umbrella` in Claude Code to add the client secret, which it keeps in your system's credential store. See [Codex plugin](#codex-plugin) and [Antigravity plugin](#antigravity-plugin) for Codex and Antigravity install commands.

## Contents

- [How it works](#how-it-works)
- [Get started](#get-started)
- [Teams, editors and hosted sites](#teams-editors-and-hosted-sites)
- [Configuration](#configuration)
- [Tool permissions](#tool-permissions)
- [Umbrella AI](#umbrella-ai)
- [Sessions and undo](#sessions-and-undo)
- [Recipes](#recipes)
- [Health checks](#health-checks)
- [Troubleshooting](#troubleshooting)
- [Compatibility](#compatibility)
- [Known limitations](#known-limitations)
- [Develop](#develop)

## How it works

![Animation: an AI tool starts umbrella-mcp, which asks the Umbraco site which products are installed, loads CMS, Forms and Automate but not Engage, which isn't installed, and hands their prefixed tools back to the AI tool](docs/images/umbrella-animation.svg)

1. The add-on finds each product by its assembly and checks that its Management API is live.
2. When your AI tool starts `umbrella-mcp`, the server signs in as an Umbraco API user and asks the site which products it has.
3. It loads the CMS tools, plus the tools of every detected product, and prefixes each tool with its product (`forms--list-forms`).
4. The server's MCP `instructions` tell the agent which prefix to use for which kind of request, and every tool description starts with its product, for example `[Umbraco Forms] …`.

Without the add-on, the server still starts, with CMS tools only. Details for contributors: [docs/architecture.md](docs/architecture.md).

## Get started

You need Umbraco 19, and Node.js 22.23.4 or later (24.22.1 or later on Node 24, 26.12.1 or later on Node 26) on the machine that runs your AI tool.

On Umbraco 17 or 18, use Umbrella 17.x or 18.x instead: follow the [Umbraco 17](https://github.com/MarcusK00/Umbrella/blob/v17/main/README.md) or [Umbraco 18](https://github.com/MarcusK00/Umbrella/blob/v18/main/README.md) documentation. Moving a site to Umbraco 19? See [Upgrade from Umbraco 18](#upgrade-from-umbraco-18).

1. **Install the add-on** in your site and restart it:

   ```bash
   dotnet add package Umbraco.Community.Umbrella
   ```

2. **Create the connection.** In the backoffice, open Settings → **Umbrella** → **Overview** and click **New connection** in **Connections**. Each person, or each AI agent, that uses an AI tool with the site gets an API user of their own (see [Teams, editors and hosted sites](#teams-editors-and-hosted-sites)), and the panel creates it in three steps:
   - **Details:** a name for the person or agent. The client id is suggested from it (`umbraco-back-office-<name>`).
   - **Access:** per product, **Defaults** (follow the [tool permission](#tool-permissions) defaults, also when they change later) or **Off**, **Read-only**, **No deletes** or **Full** for this user only. Below that, the user groups: the panel preselects groups that grant the sections the products need, never Administrators, and warns when a product's section is missing.
   - **Review:** check it and click **Create API user**. Umbrella creates the API user, its client credentials and its access through Umbraco's own user endpoints.

   The panel then shows the **client secret, once**: copy it. Umbraco stores only its hash and Umbrella doesn't store it at all. Below it is the config for the person's AI tool:

   | AI tool | Where it goes |
   |---|---|
   | Claude Code | `.mcp.json` in the folder you open in Claude Code |
   | Claude Code (command) | a `claude mcp add` command to run in that folder; Claude Code keeps it in your own settings |
   | Claude Code (plugin) | two commands that install the [Umbrella plugin](#claude-code-plugin), for every folder you open in Claude Code |
   | Claude Desktop | `claude_desktop_config.json` (Claude Desktop: Settings → Developer → Edit Config) |
   | VS Code | `.vscode/mcp.json` |
   | Cursor | `.cursor/mcp.json` |
   | Codex (plugin) | commands to add the [Codex plugin](#codex-plugin) and export the site and client id |
   | Antigravity (plugin) | command to install the [Antigravity plugin](#antigravity-plugin) |
   | Other clients | the generic `mcpServers` config |

   The config is filled in with the address you opened the backoffice on and the new client id. Send the secret separately from the config. You can close the panel any time; the user is listed in **Connections** with **Waiting for first connection** until its MCP server starts.

   **Without access to the Users section,** you can't create API users, so New connection isn't shown. Ask someone who has it to use New connection, or to create the API user in Users → Create → API user, with client credentials (a client id and a secret of their choice) and user groups that grant the sections of the products the AI should use. Then click **Client setup** on the Overview, pick that API user and your AI tool, and copy the config.

3. **Supply the secret.** The config never contains the secret, only a way to supply it:
   - **VS Code** asks for it when the server starts.
   - **The Claude Code plugin** asks for it when you run `/plugin configure umbrella@umbrella` in Claude Code, and keeps it in your system's credential store.
   - **The Antigravity plugin** prompts for it (along with the site URL, client id and certificate check setting) when you enable the plugin in **Customizations → Installed** or `/plugin`.
   - **Claude Code (`.mcp.json`) and Cursor** read it from the `UMBRELLA_CLIENT_SECRET` environment variable.
   - **The Codex plugin** reads `UMBRACO_CLIENT_SECRET` (together with `UMBRACO_BASE_URL` and `UMBRACO_CLIENT_ID`) from your environment.
   - **The `claude mcp add` command, Claude Desktop and other clients** have a placeholder: replace it with the secret. That config then contains the secret, so keep it out of source control.

   To set the environment variable on macOS / Linux (add it to your shell profile to keep it):

   ```bash
   export UMBRELLA_CLIENT_SECRET="<the client secret>"
   ```

   Windows (PowerShell; applies to programs you start afterwards):

   ```powershell
   setx UMBRELLA_CLIENT_SECRET "<the client secret>"
   ```

   Restart your AI tool afterwards: it only sees variables that were set before it started.

4. **Start it.** Restart or reload your AI tool and approve the `umbraco` server when it asks. `npx` downloads and starts `umbrella-mcp`.

5. **Check it works.** If the New connection panel is still open, it says when the AI tool has connected and which products it loaded. Ask the AI to call `umbrella-health-check`: it sums up what the API user can use, and lists each product, whether its tools loaded, and how many. In the backoffice, Settings → **Umbrella** → **Overview** shows the API user the server connected as, whether it can reach each product, and what to fix if not.

### The config

The setups on the Overview that use a config file are variants of this one:

```json
{
  "mcpServers": {
    "umbraco": {
      "command": "npx",
      "args": ["-y", "umbrella-mcp@19.1.8"],
      "env": {
        "UMBRACO_BASE_URL": "https://your-site",
        "UMBRACO_CLIENT_ID": "umbraco-back-office-mcp",
        "UMBRACO_CLIENT_SECRET": "<your client secret>"
      }
    }
  }
}
```

- **Version:** the config pins `umbrella-mcp` to the add-on's version: the two packages are released together with the same version number. After upgrading the add-on, change the version in your config; the Overview, the "MCP client setup" check and `umbrella-health-check` say when they differ.
- **HTTPS:** `UMBRACO_BASE_URL` must be `https://`, because the Management API token endpoint rejects plain HTTP. Open the backoffice over HTTPS to get the right address in the config.
- **Local sites:** for a site on `localhost` the config sets `NODE_TLS_REJECT_UNAUTHORIZED=0`, because Node does not trust the ASP.NET Core development certificate. This turns off certificate checks for the MCP server process only, and only when the site is on the local machine.

### Claude Code plugin

In Claude Code (the terminal, the VS Code and JetBrains extensions, and the Desktop app's Code tab) you can connect without editing a config file. This repository is a Claude Code plugin marketplace, and its Umbrella plugin starts `umbrella-mcp` with the site and API user you give it. The client secret goes to your system's credential store, not into a file.

1. **Install the plugin.** Claude Code fetches it from GitHub, so there is nothing to download by hand. The Overview's **Claude Code (plugin)** option shows these two commands with your site and client id filled in:

   ```bash
   claude plugin marketplace add MarcusK00/Umbrella#v19/main
   ```

   ```bash
   claude plugin install umbrella@umbrella --config base_url=https://your-site --config client_id=umbraco-back-office-mcp
   ```

   Inside Claude Code, `/plugin marketplace add MarcusK00/Umbrella#v19/main` and then `/plugin install umbrella@umbrella` do the same and ask for each value.

2. **Add the secret.** In Claude Code, run `/plugin configure umbrella@umbrella`. It asks for the client secret and hides it as you type. The same command changes the other values later. After a **New secret** on the Overview, run it again with the new one.

3. **Start it.** Restart Claude Code, or run `/reload-plugins`. `/mcp` lists the server as `plugin:umbrella:umbraco`.

The plugin also adds `/umbrella:health`, which calls `umbrella-health-check` and explains what loaded and what to fix, and `/umbrella:chat`, which starts listening for your requests from [Umbrella AI](#umbrella-ai).

| Value | Meaning |
|---|---|
| `base_url` | The site's `https://` address |
| `client_id` | The API user's client id. Default `umbraco-back-office-mcp` |
| `client_secret` | The API user's client secret. Kept in your system's credential store |
| `tls_reject_unauthorized` | `1` (the default) checks the site's HTTPS certificate. `0` turns the checks off for this MCP server: only for a site on your own machine with the ASP.NET Core development certificate. The Overview's command sets it for a `localhost` site |

- **Updates:** Claude Code doesn't update plugins from this marketplace on its own unless you turn auto-update on (`/plugin` → Marketplaces). After upgrading the add-on, run `claude plugin marketplace update umbrella` and `claude plugin update umbrella@umbrella`, then restart Claude Code.
- **Version:** the marketplace follows `v19/main`, so it installs the latest 19.x release. If your site runs an older add-on, the Overview and `umbrella-health-check` note that the versions differ. To install a specific release instead, add the marketplace from its release tag, for example `MarcusK00/Umbrella#v<version>`.
- **One site per install:** the plugin keeps one set of values. For a second site, use the `claude mcp add` command from the Overview.
- **Claude Code only:** Claude Desktop's chat, Cursor and VS Code's own MCP settings don't load Claude Code plugins. Use their configs from the Overview; Codex and Antigravity have their own plugin setups below.

### Codex plugin

This repository is also a Codex plugin marketplace (`.agents/plugins/marketplace.json`), and `plugins/umbrella/.codex-plugin/plugin.json` packages the `umbraco` MCP server and the `$health` and `$chat` ([Umbrella AI](#umbrella-ai)) skills for Codex CLI and the ChatGPT desktop app.

1. **Install the plugin.** The Overview's **Codex (plugin)** option shows these commands with your site and client id filled in:

   ```bash
   codex plugin marketplace add MarcusK00/Umbrella#v19/main
   codex plugin add umbrella@umbrella
   ```

2. **Set the environment variables.** Codex forwards `UMBRACO_BASE_URL`, `UMBRACO_CLIENT_ID`, `UMBRACO_CLIENT_SECRET`, and (for a `localhost` site) `NODE_TLS_REJECT_UNAUTHORIZED=0` to `umbrella-mcp`:

   ```bash
   export UMBRACO_BASE_URL=https://your-site
   export UMBRACO_CLIENT_ID=umbraco-back-office-mcp
   export UMBRACO_CLIENT_SECRET="<the client secret>"
   ```

   Add those exports to your shell profile so Codex sees them across sessions, then restart Codex.

3. **Check it.** Ask Codex to run `$health` (or call `umbrella-health-check`). After upgrading the add-on, run `codex plugin marketplace upgrade umbrella` and reinstall `umbrella@umbrella`.

### Antigravity plugin

`plugins/umbrella/.antigravity-plugin/plugin.json` and `plugins/umbrella/mcp_config.json` package the `umbraco` MCP server and the `/health` and `/chat` ([Umbrella AI](#umbrella-ai)) skills for Google Antigravity (CLI, IDE and desktop app).

1. **Install the plugin.** The Overview's **Antigravity (plugin)** option shows the install command and the values to enter:

   ```bash
   agy plugin install https://github.com/MarcusK00/Umbrella/tree/v19/main/plugins/umbrella
   ```

   From a local checkout of this repository, `agy plugin install ./plugins/umbrella` installs the same bundle.

2. **Configure and enable it.** Open **Customizations → Installed** (or run `/plugin` in the Antigravity CLI) and enable **umbrella**. Antigravity prompts for four variables:

   | Variable | Meaning |
   |---|---|
   | `UMBRACO_BASE_URL` | The site's `https://` address |
   | `UMBRACO_CLIENT_ID` | The API user's client id (for example `umbraco-back-office-mcp`) |
   | `UMBRACO_CLIENT_SECRET` | The API user's client secret |
   | `NODE_TLS_REJECT_UNAUTHORIZED` | `1` to verify HTTPS certificates, or `0` only for a `localhost` site using the ASP.NET Core development certificate |

3. **Check it.** Restart or reload, then run `/health` (or ask Antigravity to call `umbrella-health-check`). To update after upgrading the add-on, run `agy plugin install` again from the release branch or checkout.

## Teams, editors and hosted sites

Several people, or several AI agents, can work on the same site at once. Each connects as its own API user, and each API user can have its own access per product:

![Animation: a dev agent, a content agent and an ops agent connect to the same site through umbrella-mcp, each as its own API user. The dev agent has full access; the content agent can list forms but gets no delete tool for pages; the ops agent runs an automation and asks umbrella-health-check what it can use. A table then shows each agent's access per product.](docs/images/umbrella-agents.svg)

![Overview tab: connection status, default permissions per product with a coloured strip showing how many of its tools are on, and one row per API user with its access per product, Client setup and New connection](docs/images/1%20Overview.png)

![An API user's Actions menu on the Overview: Edit permissions, Info, New secret, Disable API user and Forget connection](docs/images/2%20User%20Actions.png)

Give each person who connects an AI tool their own API user:

- **Why one each:** the Overview's **Connections** table shows each API user that connected, and [Permissions](#different-settings-per-api-user) can give each one their own settings. People who share an API user share its settings and show up as one user.
- **Setting someone up:** on Settings → **Umbrella** → **Overview**, click **New connection**, name the person, pick their access and groups, and create it. Copy the client secret and the config for their AI tool, and send them separately. For an API user that already exists, click **Client setup**, pick that user and copy the config.
- **Looking after an API user:** click its row in **Connections** for **Edit permissions**, **Sessions** (what its AI tool [changed](#sessions-and-undo)), **Info** (client id, last connection, `umbrella-mcp` version, user groups, sections, and how many of each product's tools it gets, as a bar and per product) and **More**, which holds **New secret** (replaces a lost or leaked secret and shows the new one once; the old one stops working), **Disable API user** (its AI tool can no longer sign in; a disabled user has **Enable API user** in place of Edit permissions) and **Forget connection** (drops the row; the API user is not deleted). New secret and Disable need access to the Users section.
- **Editors:** an editor doesn't need the site's source code. They need Node.js (the versions under [Compatibility](#compatibility)) and an AI tool, for example Claude Desktop. The Umbrella dashboard is in the Settings section, so someone with access to it sets them up.
- **Hosted sites, such as Umbraco Cloud:** the MCP server runs on each person's machine and connects to the site over HTTPS, so it works with any environment. Open the dashboard on the environment the AI tools should use, so the config gets its address. Tool settings, sessions and the connection list are stored in that environment's database, so each environment has its own; create the API users on the environment the AI tools connect to.
- **Shared repositories:** a `.mcp.json` committed to a repository holds one client id, so everyone who uses it signs in as the same API user. Use a plugin ([Claude Code](#claude-code-plugin), [Codex](#codex-plugin) or [Antigravity](#antigravity-plugin)) or the `claude mcp add` command instead, which each tool keeps in each person's own settings, or keep `.mcp.json` out of the repository.

Tool settings are guardrails, not access control: see [Known limitations](#known-limitations).

## Configuration

### Site (`appsettings.json`)

| Setting | Default | Meaning |
|---|---|---|
| `Umbraco:Mcp:ClientId` | `umbraco-back-office-mcp` | The client id the config on Settings → Umbrella → Overview starts with when no API user is picked yet. The "MCP API user" check does not use it: it reports on whichever API user the MCP server connected as |
| `Umbraco:Mcp:UmbrellaAi:Enabled` | `true` | Allow [Umbrella AI](#umbrella-ai) outside production |
| `Umbraco:Mcp:Rewind:Enabled` | `true` | Record what API users change, for [Sessions and undo](#sessions-and-undo) |
| `Umbraco:Mcp:Rewind:RetentionDays` | `14` | How many days a session, with its copies of content, is kept after its last change. At least 1 |

### MCP server (environment variables)

| Variable | Meaning |
|---|---|
| `UMBRACO_BASE_URL`, `UMBRACO_CLIENT_ID`, `UMBRACO_CLIENT_SECRET` | The site (`https://`) and the API user to sign in as. Required: the server exits without them |
| `UMBRACO_MCP_MODULES` | Force modules on without detection, for example `forms,automate` |
| `UMBRACO_TOOL_MODES`, `UMBRACO_INCLUDE_/EXCLUDE_TOOLS` | Toolkit filters. Unprefixed entries apply to CMS; `forms:<value>` targets a module; `forms:*` means no restriction for that module. In the two `*_TOOLS` lists you can also use the visible name, for example `cms--delete-document` or `forms--list-forms` |
| `UMBRACO_READONLY` | `true` registers only read-only tools, for every module. To do this for one product, use the Umbrella dashboard |
| `UMBRACO_NO_DESTRUCTIVE` | `true` leaves out the destructive tools, for every module. To do this for one product, use the Umbrella dashboard |
| `UMBRACO_INCLUDE_SLICES`, `UMBRACO_EXCLUDE_SLICES` | Apply to every module |
| `UMBRACO_ALLOWED_MEDIA_PATHS` | Folders on the machine the MCP server runs on that files may be uploaded to Media from, separated by commas. A temporary folder is always allowed; the AI is told which one, and copies a file there first |

`UMBRACO_INCLUDE_TOOL_COLLECTIONS` and `UMBRACO_EXCLUDE_TOOL_COLLECTIONS` were removed in 18.1.0: choose tool groups in [Permissions](#tool-permissions).

Filters match the products' own tool names, before the prefix is added. For example, to leave out the Forms tool that deletes forms (the tool groups are chosen on the dashboard):

```json
"env": {
  "UMBRACO_EXCLUDE_TOOLS": "forms--delete-form"
}
```

The command `npx -y umbrella-mcp@<version> --list-tools`, run with the same environment variables, prints the tool names the server would register and exits.

## Tool permissions

![Site-wide default tool permissions: set Off, Read-only, No deletes or Full per product, see how many tools are on, and toggle tool groups or individual tools](docs/images/3%20Defaults.png)

Settings → **Umbrella** → **Permissions** sets which tools the MCP server exposes. (The switcher at the top left has **Overview**, and under it **Permissions** and **Sessions**.) On the left you pick whose settings you edit: **Defaults** (shared by every API user) or one API user. On the right, pick a product tab to configure its **access** setting, four steps from least to most:

- **Off:** the MCP server doesn't load the product at all. Your AI tool sees none of its tools, and the server's instructions don't mention it. `umbrella-health-check` notes that it was switched off in the backoffice. Umbraco CMS can't be switched off, because the MCP server signs in through it.
- **Read-only:** only tools marked read-only (the ones that list and fetch), so the AI can look at that product but not change it.
- **No deletes:** leaves out the tools the product marks as destructive (`destructiveHint`), so the AI can create and edit but not delete. That is mostly deletes, emptying recycle bins and terminating runs, plus removing and disconnecting Automate steps, Automate version rollback, running a Forms record action, and a few Engage switches and permission changes. Unpublishing, moving to the recycle bin, and CMS and Forms version rollback are not flagged, so they stay available.
- **Full:** every tool in the groups that are switched on, the default.

Under the access setting, a bar shows how many of the product's tools the AI tool gets (for example **433 of 433 tools available**). On the defaults, the coloured strip along the top of each product box fills the same way, as it does on each **Default permissions** card on the **Overview**. Under **Tool groups**, toggle entire groups on or off (for example Umbraco Forms → **Prevalue source**). Fewer tools means better tool choice. Selecting a group lists its tools on the right with their descriptions and **Read-only** / **Destructive** badges so you can untick single tools; the group then shows how many stay on and an `N off` badge. A tool that the chosen access already removes is shown disabled with the reason (**Filtered (Read-only)** or **Filtered (No deletes)**), and your choice is kept, so it comes back when the access allows it again. Switching a group off and on again keeps the tools you switched off. **Filter groups or tools...** searches both. For one API user, **Customise** copies the defaults' switched-off tools too.

- **Unsaved changes:** while the page differs from what is saved, the footer at the bottom says **Unsaved changes** with **Discard changes** and **Save**. Changing something back makes the page clean again. Leaving with unsaved changes (another tab, another API user, another part of the backoffice) asks first; closing or reloading the browser tab gets the browser's own prompt.
- **On by default:** every group starts ticked. Untick the ones you don't want; once you save a product, the saved list is used from then on.
- **When it applies:** the next time the MCP server starts. Reconnect it in your AI tool after saving.
- **Before the first start:** Permissions has no tool groups until an MCP server has started once, because the server reports its tool groups when it starts.
- **The access setting always applies:** it only removes tools, so the environment can't undo it. A product switched off stays off even when `UMBRACO_MCP_MODULES` forces it on. If the MCP server can't read the settings when it starts (the site answers with an error), it loads the CMS read-only and no other product, also not a forced one, and `umbrella-health-check` says so; restart it once the site answers. `UMBRACO_READONLY=true` makes every product read-only and `UMBRACO_NO_DESTRUCTIVE=true` removes destructive tools from every product, whatever the dashboard says.
- **If the site can't be read:** when the MCP server can't read the site's settings it can't apply the dashboard's access settings, so set `UMBRACO_NO_DESTRUCTIVE=true` (or `UMBRACO_READONLY=true`) in the AI tool's config to enforce it regardless.
- **Older servers:** an MCP server from before the No deletes step ignores it, one from before Off loads the product anyway, and one older than 18.1.0 still offers the tools switched off one by one. The Overview warns when that is the case (for example **1 tool is switched off, but the MCP server of … is older and still offers them**); update the server version in each AI tool's config. The version notes on the Overview and in `umbrella-health-check` flag a server that isn't the add-on's version.
- **Not a security control:** anyone with the API user's credentials can call the Management API directly. Use the API user's groups and sections to limit what it can do.

The settings and the reported tool groups are stored in the `umbracoKeyValue` table, so they survive restarts and are shared by every server of a load-balanced site. Changing them needs access to the Settings section.

### Different settings per API user

![One API user's tool permissions: products following the defaults stay compact with a Customise button, and Custom marks the products with their own settings](docs/images/4%20User%20Perm.png)

![Custom permissions for one API user: its own access level per product and how many of the product's tools it gets](docs/images/5%20Custom%20Perm.png)

![Advanced permissions for one API user: switch tool groups and single tools on or off, with Destructive and Read-only badges and the tools the access level filters out](docs/images/6%20Advanced%20perm.png)

When each developer has their own API user, the tool settings can differ per user. The list on the left starts on **Defaults**: the settings you see and save there are the defaults every API user follows. Pick one API user to give it its own settings; a blue dot marks users that have custom settings for one or more products.

- **Customise:** for a single API user, a product that follows the defaults stays compact with a **Follows default** indicator on its tab and a **Customise** button. Clicking **Customise** expands the editor and copies the current defaults into a **Custom** override for that product (marked with a **Custom** badge on its tab). **Use defaults** reverts it to the site defaults. Saving stores the customised products as that user's own settings; the others keep following the defaults, also when you change the defaults later.
- **No section access:** for a single API user, a product whose section none of its user groups grant isn't listed: its MCP server doesn't load that product, whatever the access says. The Overview's Connections table shows it as **No access**. Grant the section to one of its groups in Users to give it access.
- **Per product, all or nothing:** a custom setting holds a product's groups and access together. A user can't follow the default groups with its own access.
- **Any API user:** every API user on the site can be picked, also one that has never connected, so you can set up a new developer before their first start. Disabled API users aren't listed; enable one again (**Enable API user** on its row on the Overview) to edit its settings.
- **When it applies:** the next time that user's MCP server starts, so they reconnect it in their AI tool. `umbrella-health-check` says when the settings are the user's own ("for this API user").
- **Counts:** for a single API user, the tool counts come from that user's own last start. A user whose MCP server hasn't started yet shows its groups and access without counts until it has, because the counts depend on each API user's permissions (the CMS tools in particular). A product that was off for the user isn't in its last report, so its groups come from the defaults until the user's server starts with it on. Under **Defaults**, each group shows the highest count any API user's MCP server reported.
- **Overview:** Settings → Umbrella → **Overview** has a status banner beside the view switcher (**Everything is working**, **Ready to connect**, or how many things need attention, grouped by products, MCP server and API users, with info notes such as an older `umbrella-mcp` behind an info toggle). Below it, **Default permissions** shows one card per installed product with its version, default access level and tool count, plus **Edit default permissions**. **Connections** lists each connected API user (and users created with **New connection**, marked **Waiting for first connection** until first start) with how recently it connected (**Active** within 7 days, otherwise **Idle**; the tooltip has the date and time), its access per product (**Default**, the access level when the user has its own settings, **Disabled** or **No access**) and, when you click the row, **Edit permissions**, **Sessions**, **Info** and **More** (see [Teams, editors and hosted sites](#teams-editors-and-hosted-sites)). A product that is installed but that an API user's MCP server didn't load at its last start (although it is on for that user and the user has its section) is a warning under products; ask the AI to call `umbrella-health-check` for the reason.

## Umbrella AI

**Umbrella AI** is experimental. On a development site, you choose a place on a page and tell your AI tool what to change. It is on by default. It stays off if either the ASP.NET environment or the Umbraco runtime mode is Production. Anywhere else, a test or staging site included, every signed-in backoffice user gets the chat on the site's pages.

1. To switch it off for a site, set `Umbraco:Mcp:UmbrellaAi:Enabled` to `false` and restart the site.
2. Restart the AI tool if it was running before the site had Umbrella AI. It needs a connection to the site ([Teams, editors and hosted sites](#teams-editors-and-hosted-sites)); if you have none, ask an administrator.
3. While signed in to the backoffice, open the site. The chat in the corner shows a sentence with a code, such as **Connect to Umbrella AI, code K7M-42Q**. Give it to your AI tool. The tool says whose code it is and asks whether that is you; say yes, and the chat shows that you are connected.
4. Tell the AI tool to **wait for my requests**. In the chat, choose **Edit**, click a place and send your request. Drag to mark an area, or hold Shift and click to choose several elements. **Browse** lets you use the page as usual. **E** switches between the two, and **Esc** leaves Edit.

You can add up to three pictures (PNG, JPG or WebP) to a request, also by pasting or dropping them. The buttons under the text field are ready-made requests that fit the place, such as **Shorter text**; type `/` to search all that fit. **Save shortcut** keeps what you wrote as one of your own.

There are two quick ways to a page with the chat ready to edit, each in a new tab:

- **Content:** open the page and choose **Open in Umbrella AI** in the menu beside **Save and preview**.
- **Settings → Umbrella → Overview:** choose **Open Umbrella AI** and pick a page.

The page has to be published, and on the domain you are signed in to. Save first: changes you haven't saved in the editor aren't on the page.

The AI saves changes to content as drafts, unless you ask it to publish, and you see your drafts on the page. Changes to templates, partial views, stylesheets and scripts are live at once, as files have no drafts; the chat says when that happens.

With each place you point at, your AI tool gets the HTML of that spot as you see it, drafts included. Hidden fields and what you typed in fields are left out. For an area it gets the position and what is around it.

Everybody connects this way, administrators and editors alike, and nobody needs access to Settings for it. A code works once, for 10 minutes. Only give your AI tool a code from your own chat: with a code from somebody else, their requests would go to your AI tool.

You use one connection at a time, and a connection belongs to one person. Its AI tool can use the API user's permissions even where those exceed your own; the AI tool and the chat say so when they do. To stop or to change to another connection, press **AI is listening** (or **AI isn't listening**) at the top of the chat and choose **Disconnect**. In Settings → **Umbrella**, a connection somebody uses this way shows **Umbrella AI**.

An administrator can end or pause somebody's link through the Management API, under `/umbraco/management/api/v1/mcp`: `GET umbrella-ai` lists the people, `DELETE umbrella-ai/people/{userKey}` removes a link, and `PUT umbrella-ai/people/{userKey}` with `{"enabled":false}` switches it off, so that person can't connect again until it is switched on.

The AI connects with `connect-umbrella-ai`, and uses `wait-for-request` and `answer-request` for the conversation. What it changes appears under the linked API user in [Sessions](#sessions-and-undo), and so does each finished request: what you wrote, the page, and what the AI says it did. That is the only trace there of a change an AI tool makes to the project's files itself, without Umbrella's tools. No change to a file can be undone through Sessions. The rest of the conversation isn't recorded. Several requests can share a session, so check the other changes before using **Undo session**.

## Sessions and undo

Settings → **Umbrella** → **Sessions** is a log of what each AI session changed, in the CMS, Forms, Automate and Engage, so you can follow and check what the AI does. Changes to content, elements and media can also be undone. The site records the changes, for API users that have connected through Umbrella (or send a session id, as `umbrella-mcp` does). What people edit themselves isn't recorded.

A **session** is what one API user changed from one run of the MCP server. It ends after 30 minutes without changes, after 24 hours, or when something in it is undone; the next change starts a new one. An older `umbrella-mcp` sends no session id, so its changes are grouped per API user and show no AI tool.

### What is recorded

| Items | On the tab | Undo |
|---|---|---|
| Content and elements | Created, edited, published, unpublished, moved, moved to the recycle bin, deleted | Yes, except what was deleted permanently |
| Media | The same, without publishing | New, moved and recycled media. Edits to media aren't undone |
| Document types, media types, data types, templates, dictionary items | Created, changed, deleted | No |
| Element folders | Moved, moved to the recycle bin | No |
| Everything else a tool changes: Forms, Automate, Engage, and the rest of the CMS (sorting, members, users, languages, partial views and so on) | The product and the tools used, for example **Umbraco Forms: create form** | No |
| Finished [Umbrella AI](#umbrella-ai) requests | What you wrote, the page, and what the AI says it did | No |

The row "Everything else" needs an `umbrella-mcp` of the same version as the add-on, or newer: an earlier one doesn't name its tools.

- A row for a tool says which tools changed the item, not what they changed in it. When the item's name isn't known, the row says what kind of thing it is.
- The site can't check what the AI says about a request, so the row shows it as the AI's words.
- Checks, tests and uploads of temporary files aren't listed, and neither is anything a tool couldn't do.
- A publish that runs on a schedule isn't recorded.

### The tab

- **At the top:** the number of sessions, the changes counted as **Created**, **Edited**, **Published or unpublished** and **Moved or deleted**, and changes by day. Press a count or a day to filter the list.
- **The list:** sessions by day, each named after what it changed, with its API user (the avatar is that user's) and AI tool. Search the changes by the name of what was changed, and filter by API user. A session marked **Incomplete** has a change that couldn't be recorded.
- **An open session:** its changes, oldest first. **Open** goes to the item, **Compare** shows it before the session next to now, **Undo** puts that one back, and **Undo session** everything that can be. The buttons show only where they work.

### What undo does

- It puts the draft and the published version back as they were before the session's first change, and a moved or recycled item back under its old parent. That can publish or unpublish: the row says beforehand what happens on the live site, and **Undo session** asks first.
- An item the session created goes to the recycle bin. Undo never deletes permanently.
- **It doesn't overwrite other people's work.** An item edited since the session, or by someone else during it, is skipped and named. **Undo anyway** undoes that one item, after saying whose work is lost.
- An item is also skipped when undoing it would take other people's pages offline or to the recycle bin (move them first; this can also stop an undo for a published page that was only moved, saved or sorted under it since the session began), when its old parent is gone, when it was too large to copy (over 2 MB), or when you lack permission.
- When Umbraco refuses a step (for example a mandatory value is missing), that item is left as it was. Properties, languages and templates that no longer exist are left out and named.
- If a later session changed the same item, undo the later one first.
- It can't take back what already left the site, such as emails and webhooks. Publishing again raises Umbraco's normal events.

### Stored copies and personal data

To compare and undo, the site keeps a copy of each item as it was before the session's first change: its name and property values, draft and published. The copies are in the site's own database (tables `umbrellaSession` and `umbrellaChange`, so also in its backups), and **they can hold personal data**. A daily job removes each session, with its copies, about 14 days after its last change. Deleting an item permanently removes its copies at once.

Of what can't be undone, only the item's name, the tools and the times are kept, and of a finished request the start of its text, the page address and the AI's answer. The names of members, users and form entries are left out.

To keep them for a shorter time, lower `Umbraco:Mcp:Rewind:RetentionDays`. To switch recording off, set `Umbraco:Mcp:Rewind:Enabled` to `false`; what is already stored still expires. See [Configuration](#site-appsettingsjson).

### Who can use it

- Everyone with access to the Settings section sees all sessions, the names of the changed items, also items outside their own start nodes, and the finished requests with the AI's answers.
- **Compare** needs permission to read the item. Undoing needs your own Umbraco permissions on it (update, publish, unpublish, move, delete; for media, access to its folder).
- API users can't see sessions or undo.

### Limits

- Forms, Automate, Engage and most CMS settings are listed only. Change them back in the product itself.
- A publish schedule set after a session isn't noticed, and undo doesn't restore schedules.
- An item put back lands last among its siblings.
- On a site with several servers, or with two AI sessions of one API user at once, changes can be recorded in the wrong order. Undoing one can then take the other's change along without a warning.
- There is no warning when somebody changed an item after the session and then put the AI's exact version back.
- When several people edited an item during a session, only one of them is named.
- A large session takes some seconds to open.

## Recipes

Some jobs in Umbraco have pitfalls an AI can't see from the tools alone. For those, the server points your AI to `get-recipe`, which returns short instructions. Ask for a list to see which of the 5 recipes fit your connected API user's tools.

- **Put a form on a page**, with blocks or without, with the right form picker and validation scripts, and an optional follow-up in Automate.
- **Set up approval before publishing** in Automate. The approval publishes the draft as it is at that moment, so check it right before you approve.
- **Move or retire pages** with a check of references and redirects.
- **Understand the site and handle a request** when using Umbrella AI.

A recipe is only offered when the tools it needs are available.

When Umbrella AI is available, the first `wait-for-request` automatically prepares `handle-a-request` if the connection can read documents. The AI receives the overview once, before the first request or during an earlier empty wait. Slow or unavailable lookups can leave the overview incomplete or missing. Ask for `understand-site` to refresh it. It samples up to three roots, eight languages and one accessible example page, including its template, field aliases and up to eight observed block types. The server returns metadata without the example's content values. The AI can reuse this context in the conversation and check the exact owner when you point at something. Some checks need a browser, project files or a test submission.

## Health checks

Settings → Health Check → **MCP** has three checks:

- **MCP products**: which Umbraco products the add-on detected, their versions, whether their Management APIs are available, and whether the connected MCP servers loaded them.
- **MCP API user**: every API user the MCP server has connected as, whatever its name or client id: when it last connected, whether it can still sign in, and which detected products its sections reach. A missing section is not reported as a problem: an API user for content only doesn't need Automate or Engage. Its MCP server doesn't load those products, and `umbrella-health-check` says so. The MCP server connects once when your AI tool starts it, so until then the check only says no MCP server has connected yet. A stdio MCP server has no lasting connection, so the check shows the last connection, not whether one is open right now. Connections are stored in the `umbracoKeyValue` table.
- **MCP client setup**: whether each connected API user's MCP server is the add-on's version.

The checks show short rows with the same findings as Settings → Umbrella → Overview, which has the details and the config to copy. The "MCP client setup" description points there, once for the whole group.

In your AI tool, the `umbrella-health-check` tool shows what the server loaded and why: the add-on's status, the Umbraco version check, each product with its tool count and issues, and notes on what to fix, including when the server is not the add-on's version.

## Troubleshooting

Start with `umbrella-health-check` in your AI tool and the **MCP** health checks in the backoffice. They cover most of the cases below.

If none of this explains it, [open an issue](https://github.com/MarcusK00/Umbrella/issues/new/choose) with the add-on and `umbrella-mcp` versions and the `umbrella-health-check` output. Report security vulnerabilities privately, see the [security policy](SECURITY.md).

| Symptom | Likely cause | Fix |
|---|---|---|
| The server exits with `Could not reach Umbraco at …` | Nothing answered at `UMBRACO_BASE_URL`: the site is not running, or the host or port is wrong. The code in brackets (`ECONNREFUSED`, `ENOTFOUND`, …) says which | Start the site, or fix `UMBRACO_BASE_URL`, then reconnect the MCP server |
| The server exits with `Umbraco refused the API user's token request` | Wrong client id or secret; the API user is disabled; or `UMBRACO_BASE_URL` is `http://` | Check `UMBRACO_CLIENT_ID` and `UMBRACO_CLIENT_SECRET`. The URL must be `https://`. The "MCP API user" check shows whether the user can still sign in |
| The server exits with `Could not authenticate against Umbraco` | The first call to the site failed for another reason; the error after the message has the details | Check the three `UMBRACO_*` values and the site's log |
| Authentication fails although the secret is right, or the server exits with `Error: UMBRACO_CLIENT_SECRET is required.` | `UMBRELLA_CLIENT_SECRET` was not set when your AI tool started, so the server received the literal text `${UMBRELLA_CLIENT_SECRET}`, or nothing | Set the variable, then restart the AI tool (not just the MCP server) |
| The Overview's config has the wrong client id | The API user picker is on another user, or no API user has a client id yet | Pick the API user under **Client setup**. Only API users with client credentials are listed |
| There's no **New connection** button, and **More** on an API user's row has no New secret or Disable | Your backoffice user has no access to the Users section, so it can't create or change API users | Ask someone with access to the Users section to use New connection, or to create the API user in Users; then use **Client setup** |
| **New connection** says the API user could not be created | Umbraco refused it: often a user group you aren't a member of yourself (only administrators can give any group), or a name or client id that is taken | Use **Back to Access** or **Back to Details**, change it, and create again. Groups you can't assign are marked in the panel |
| The client secret is lost or leaked | Umbraco stores only its hash, so it can't be shown again | **More** → **New secret** on the user's row makes a new one; the old one stops working. Put the new one into the AI tool |
| The server exits with `Error: UMBRACO_BASE_URL is required.` (or another variable) | The MCP client config has no `env` entry for it | Use the config from Settings → Umbrella → Overview |
| With the Claude Code plugin, `/mcp` doesn't list `plugin:umbrella:umbraco` | A required value, usually the client secret, isn't set yet, so Claude Code doesn't start the server | Run `/plugin configure umbrella@umbrella` in Claude Code, then `/reload-plugins` |
| With the Codex plugin, `umbraco` doesn't start or exits with a missing variable | `UMBRACO_BASE_URL`, `UMBRACO_CLIENT_ID` or `UMBRACO_CLIENT_SECRET` isn't exported in Codex's launch environment | Export them in your shell profile (`NODE_TLS_REJECT_UNAUTHORIZED=0` for localhost too), then restart Codex |
| With the Antigravity plugin, `umbrella` stays disabled or doesn't start | Required variables aren't filled in yet, or `NODE_TLS_REJECT_UNAUTHORIZED` isn't set | Enable `umbrella` in **Customizations → Installed** (or `/plugin`) and fill in all four variables (`1`, or `0` for localhost) |
| The server exits with `its HTTPS certificate was not accepted`, or other TLS errors such as `self-signed certificate` | Node does not trust the site's certificate. The config from the Overview only turns checks off for `localhost` | Trust the certificate with `NODE_EXTRA_CA_CERTS=<path to the .pem>`, or for a local development host only, add `NODE_TLS_REJECT_UNAUTHORIZED=0` to `env` |
| Only `cms--` tools are listed | The add-on is not installed or not reachable, or a product is not installed, not enabled, or not on major version 19 | `umbrella-health-check` gives the reason per product. "MCP products" in the backoffice shows what the site detected |
| One product's tools are missing although it is installed | It is switched **Off** in Settings → Umbrella → Permissions, in the defaults or for this API user | `umbrella-health-check` notes "Switched off in the backoffice". Set its access to another step and reconnect |
| A product's tools are missing, and `umbrella-health-check` says the user groups don't grant its section | The API user's groups don't grant that product's section, so the MCP server leaves it out | If the user should have it, grant the section to one of its groups and reconnect. The "MCP API user" check names the section |
| "MCP client setup", the dashboard or `umbrella-health-check` says the versions differ | Your AI tool's config still pins the `umbrella-mcp` of an earlier add-on | Set `umbrella-mcp@<add-on version>` in the config |
| Permissions shows "No tool groups reported yet" | No MCP server has started against this site yet | Start it once from your AI tool, then reload the dashboard. If it stays empty, `umbrella-health-check` notes why the tool groups could not be reported |
| Dashboard changes have no effect | The server reads the settings when it starts | Reconnect the MCP server |
| **Sessions** says `Sessions needs a database update` | The tables for sessions aren't there or are from an earlier version: the package migration didn't run | Run Umbrella's package migration under Packages, then reload |
| Something an AI changed isn't on **Sessions** | Recording is off, `umbrella-mcp` is older than the add-on, the AI edited site files (only a finished [Umbrella AI](#umbrella-ai) request shows that), or the change was made by a user that isn't an API user connected through Umbrella | Check `Umbraco:Mcp:Rewind:Enabled`, the server's version, and which user the AI tool signs in as |
| After the upgrade to Umbraco 19, a document blueprint tool is refused | Blueprints moved to the Library section. Umbraco gives groups that had Settings access to it on upgrade; other groups need the section and a blueprint start node | Grant them to one of the API user's groups |
| On Umbraco 19, saving a document or element is refused when it changes values shared between languages | User groups have a new permission, "Allow editing shared content", and new groups start without it | Grant it to one of the API user's groups |
| After the upgrade to Umbraco 19, the site doesn't start and the log mentions `HMACSecretKey` | .NET 11 refuses a badly formed `Umbraco:CMS:Imaging:HMACSecretKey` | Replace it with a valid Base64 key. Keys Umbraco generated itself are fine |

## Upgrade from Umbraco 18

1. **Back up the database**, then upgrade the site to Umbraco 19 and `Umbraco.Community.Umbrella` to 19.x together. Umbrella 18.x doesn't install on Umbraco 19. Your tool permissions, API users and connections are kept.
2. **Change the server version** in every AI tool's config from 18.x to the add-on's version, for example `umbrella-mcp@19.1.8`. The Overview shows which API users still use an older one.
3. **Plugin users** switch from the Umbraco 18 plugin to this one:
   - **Claude Code:** remove the old marketplace first, as it can't be replaced in place. This also removes the plugin and its saved client secret, so have the secret ready, or make a new one with **More** → **New secret** on its row.

     ```bash
     claude plugin marketplace remove umbrella
     ```

     Then follow [Claude Code plugin](#claude-code-plugin) again.
   - **Codex:** remove the `umbrella` marketplace and plugin, then follow [Codex plugin](#codex-plugin) again. The exported variables stay the same.
   - **Antigravity:** run the install command under [Antigravity plugin](#antigravity-plugin), and check that the four values are still filled in.
4. **Restart the AI tool** and ask it to call `umbrella-health-check`.
5. **Check the Permissions view.** Tool groups that are new in 19 are on by default, such as Engage's `start-page`. The CMS groups `indexer` and `searcher` are now one group, `search`: if you had switched off either of them, `search` is off, and tools you had switched off one by one stay off under their new names.

## Compatibility

| Component | Version |
|---|---|
| Umbraco CMS | 19.x (.NET 11) |
| Node.js | 22.23.4+, 24.22.1+ or 26.12.1+ |
| Umbraco Forms, Umbraco Automate, Umbraco Engage | 19.x |
| `@umbraco-cms/mcp-server-sdk` | 1.3.0 (one copy shared by all products) |
| `@umbraco-cms/mcp-dev` | 19.0.0 |
| `@umbraco-forms/mcp` | 19.0.1 |
| `@umbraco-automate/mcp` | 19.0.1 |
| `@umbraco-engage/mcp` | 19.0.1 |

## Known limitations

- Tool names are prefixed (`cms--get-document`), so they differ from the standalone CMS MCP's names.
- Tool settings, per API user or for everyone, are guardrails applied by the MCP server on each developer's machine, not access control. Anyone with an API user's credentials can call the Management API directly, so the API user's Umbraco permissions (groups and sections) are the boundary.
- Only `--list-tools` is supported as a CLI flag; `--describe-tool` is not implemented.
- Collection filters do not pull in dependent collections (for example `media` does not add `temporary-file`) the way the standalone CMS MCP does.
- Sessions lists changes in every product, but undoes only content, elements and media, and has [limits of their own](#limits).

## Develop

The repository has the add-on in `src/Umbraco.Mcp`, the server in `npm/`, and a demo site with Forms, Automate and Engage in `demo-site/`.

```bash
dotnet test Umbraco.Mcp.slnx
cd npm && npm install && npm test && npm run build
```

Setup from scratch, the demo site, and the end-to-end checks: [docs/development.md](docs/development.md).

- How it works inside: [docs/architecture.md](docs/architecture.md)
- Before merging: [docs/merging.md](docs/merging.md) (CI checks, guards, PR checklist)
- Releasing: [docs/releasing.md](docs/releasing.md)
- Adding a product: [docs/adding-a-product.md](docs/adding-a-product.md)

## License

[MIT](LICENSE)
