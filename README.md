<p align="center"><img src="docs/images/umbrella-icon.png" alt="Umbrella logo" width="128" height="128"></p>

# Umbrella

[![NuGet downloads](https://img.shields.io/nuget/dt/umbraco.community.umbrella)](https://www.nuget.org/packages/Umbraco.Community.Umbrella)

**One MCP server for your whole Umbraco site.** Umbrella finds out which Umbraco products your site has and gives your AI tool the tools for exactly those: Umbraco CMS always, and Umbraco Forms, Automate and Engage when they are installed. It works with Claude Code, Codex, Antigravity, VS Code, Cursor, Claude Desktop and other MCP clients.

![One server for the whole site: CMS, Forms, Automate and Engage under one umbrella. One package in your site, one config for your AI tool](docs/images/cover-one-server.png)

- **One request can use every product.** Ask for a form, a page, an automation and a goal at once. Each tool name starts with its product, so the AI picks the right one.
- **Everybody gets their own access.** Each person or AI agent connects as its own API user, and you choose what it may do in each product: [Off, Read-only, No deletes or Full](#tool-permissions).
- **You can see what AI changed.** [Sessions](#sessions-and-undo) is a log of every AI session, in all four products.
- **Point at the page.** With [Umbrella AI](#umbrella-ai) (experimental, never in production) you click a place on your own site and say what you want changed there.
- **It tells you what is wrong.** [Health checks](#health-checks) in the backoffice and in your AI tool say what loaded, what didn't, and why.

![Animation: one request, "Set up the January meetup: a form, a page, a Slack message and a goal". The AI tool makes the form in Umbraco Forms, the page in the CMS, the automation in Automate and the goal in Engage](docs/images/one-request.gif)

## Quick start

You need Umbraco 19, and [Node.js](https://nodejs.org) 22.23.4 or later on the machine that runs your AI tool ([other versions](#compatibility)).

1. **Install the add-on** in your site and restart it:

   ```bash
   dotnet add package Umbraco.Community.Umbrella
   ```

2. **Create a connection.** In the backoffice, open Settings → **Umbrella** → **Overview** and click **New connection**. Name the person or agent, choose its access, and create it.
3. **Copy what the panel shows:** the client secret (shown only once) and the config for your AI tool. Claude Code, Codex and Antigravity can use a [plugin](#claude-code-plugin) instead of a config file.
4. **Restart your AI tool** and approve the `umbraco` server. Then ask it to *"call umbrella-health-check"*: it lists each product and how many tools it loaded.

Each step in detail, with every option: [Set up](#set-up).

On Umbraco 17 or 18, use Umbrella 17.x or 18.x: follow the [Umbraco 17](https://github.com/MarcusK00/Umbrella/blob/v17/main/README.md) or [Umbraco 18](https://github.com/MarcusK00/Umbrella/blob/v18/main/README.md) documentation. Moving a site to Umbraco 19? See [Upgrade from Umbraco 18](#upgrade-from-umbraco-18).

## Contents

- [How it works](#how-it-works)
- [What you can ask for](#what-you-can-ask-for)
- [Set up](#set-up): [the config](#the-config), and the plugins for [Claude Code](#claude-code-plugin), [Codex](#codex-plugin) and [Antigravity](#antigravity-plugin)
- [Teams, editors and hosted sites](#teams-editors-and-hosted-sites)
- [Tool permissions](#tool-permissions), also [per API user](#different-settings-per-api-user)
- [Umbrella AI](#umbrella-ai)
- [Sessions and undo](#sessions-and-undo)
- [Recipes](#recipes)
- [Weekly usage signal](#weekly-usage-signal)
- [Health checks](#health-checks)
- [Configuration](#configuration)
- [Troubleshooting](#troubleshooting)
- [Upgrade from Umbraco 18](#upgrade-from-umbraco-18)
- [Compatibility](#compatibility)
- [Known limitations](#known-limitations)
- [Develop](#develop)

The names, sessions, visitor numbers and test results in the pictures are example data.

## How it works

![Animation: the AI tool starts umbrella-mcp with npx. It signs in to the site and asks what is installed, and the site answers CMS, Forms and Automate, but not Engage. Only those tools are loaded, such as cms--empty-recycle-bin and forms--empty-recycle-bin](docs/images/how-it-works.gif)

Umbrella has two parts, released together with the same version number:

| Package | Where it runs | What it does |
|---|---|---|
| [`Umbraco.Community.Umbrella`](https://www.nuget.org/packages/Umbraco.Community.Umbrella) (NuGet) | In your Umbraco site | Finds the installed products, and adds the **Umbrella** dashboard and the **MCP** health checks to the backoffice |
| [`umbrella-mcp`](https://www.npmjs.com/package/umbrella-mcp) (npm) | On your machine | The MCP server. Your AI tool starts it with `npx`, which downloads it the first time |

1. Your AI tool starts `umbrella-mcp`, which signs in to the site as an Umbraco API user.
2. It asks the add-on which products the site has, and what this API user may use.
3. It loads the tools for exactly that, each with its product in front: `cms--`, `forms--`, `automate--` or `engage--`. So `cms--empty-recycle-bin` and `forms--empty-recycle-bin` can't be mixed up.
4. It tells the AI which prefix to use for which kind of request.

**Without the add-on,** the server still starts, but with the CMS tools only: no Forms, Automate or Engage, and no dashboard.

Details for contributors: [docs/architecture.md](docs/architecture.md).

## What you can ask for

Ask in your own words. You don't need to name the product or the tool.

> - "Create a sign-up form for the next meetup and put it on the homepage."
> - "Post in Slack every time someone signs up."
> - "Would another headline get more sign-ups? Test it."
> - "Add a news article under News and save it as a draft."

**From a form to a Slack message.** Forms makes the form, the CMS puts it on the page and gives the page a new design, and Automate sends a message for each sign-up:

![Animation: the AI makes a sign-up form, puts it on the homepage, gives the page a new design and creates an automation. A visitor then signs up and a message arrives in Slack](docs/images/build-a-form.gif)

**An A/B test, and what came out of it.** Engage runs the test, and the AI reads the result and where people leave the form:

![Animation: the AI starts an A/B test of the headline in Umbraco Engage. Later it reads which version did best and where people leave the form. The numbers are example data](docs/images/ab-test.gif)

For jobs with pitfalls, such as a form on a page or approval before publishing, the server has [recipes](#recipes) the AI follows.

## Set up

### 1. Install the add-on

Run the command in [Quick start](#quick-start) and restart the site. The site needs only this package, but installing it doesn't connect any AI tool yet: each person connects their own.

### 2. Create the connection

Each person or AI agent gets its own API user. **New connection**, on Settings → **Umbrella** → **Overview**, creates it in three steps:

![Animation: New connection. Details with a name and a suggested client id, Access per product and user groups, Review, then the client secret, which is shown once. The new API user is then listed as waiting for its first connection](docs/images/new-connection.gif)

- **Details:** a name for the person or agent. The client id is suggested from it (`umbraco-back-office-<name>`).
- **Access:** for each product, **Defaults** (follow the site's [default permissions](#tool-permissions), also when they change later), or **Off**, **Read-only**, **No deletes** or **Full** for this user only. Below that, the user groups. The panel preselects groups that grant the sections the products need, never Administrators, and warns when a section is missing.
- **Review:** check it and click **Create API user**.

The panel then shows the **client secret, once**. Copy it: Umbraco stores only its hash, and Umbrella doesn't store it at all. Below it is the config for the AI tool. You can close the panel at any time. The user is listed under **Connections** as **Waiting for first connection** until its AI tool has started.

**No New connection button?** Then your backoffice user has no access to the Users section, so you can't create API users. Ask someone who has it, or have them create the user in Users → Create → API user, with client credentials and user groups that grant the sections the AI should use. Then use **Client setup**.

### 3. Add the config to your AI tool

**Client setup**, on the same page, shows the config again for any API user that has a client id:

![Animation: Client setup. Pick the API user and the AI tool, then copy the config, which holds no secret. For Claude Code it can also show the commands that install the plugin](docs/images/client-setup.gif)

| AI tool | Where the config goes |
|---|---|
| Claude Code | `.mcp.json` in the folder you open in Claude Code |
| Claude Code (command) | A `claude mcp add` command to run in that folder. Claude Code keeps it in your own settings |
| Claude Code (plugin) | Commands that install the [plugin](#claude-code-plugin), for every folder you open |
| Claude Desktop | `claude_desktop_config.json` (Settings → Developer → Edit Config) |
| VS Code | `.vscode/mcp.json` |
| Cursor | `.cursor/mcp.json` |
| Codex (plugin) | Commands that install the [plugin](#codex-plugin) and set the site and client id |
| Antigravity (plugin) | The command that installs the [plugin](#antigravity-plugin) |
| Other clients | The general `mcpServers` config |

The config has the address you opened the backoffice on, so open it over HTTPS and on the site the AI should use.

### 4. Add the client secret

The config never contains the secret, so you can send it to a colleague. Send the secret separately. Each tool gets it in its own way:

| AI tool | How it gets the secret |
|---|---|
| Claude Code (`.mcp.json`), Cursor | From the environment variable `UMBRELLA_CLIENT_SECRET` |
| Claude Code plugin | Run `/plugin configure umbrella@umbrella` in Claude Code. It goes to your system's credential store |
| Codex plugin | From the environment variable `UMBRACO_CLIENT_SECRET`, with `UMBRACO_BASE_URL` and `UMBRACO_CLIENT_ID` |
| Antigravity plugin | It asks for it when you enable the plugin |
| VS Code | It asks for it when the server starts |
| `claude mcp add`, Claude Desktop, other clients | Replace the placeholder with the secret. That config then contains it, so keep it out of source control |

To set the variable on macOS or Linux (add it to your shell profile to keep it):

```bash
export UMBRELLA_CLIENT_SECRET="<the client secret>"
```

On Windows, in PowerShell (it applies to programs you start afterwards):

```powershell
setx UMBRELLA_CLIENT_SECRET "<the client secret>"
```

### 5. Start it and check

Restart your AI tool, as it only sees variables that were set before it started, and approve the `umbraco` server when it asks. If the New connection panel is still open, it says when the tool has connected and which products it loaded.

Then ask the AI to call `umbrella-health-check`:

![umbrella-health-check in an AI tool: connected as MeetupMCP, with the access level and the number of tools for CMS, Forms, Automate and Engage](docs/images/health-check.png)

### The config

Every setup that uses a config file is a variant of this one:

```json
{
  "mcpServers": {
    "umbraco": {
      "command": "npx",
      "args": ["-y", "umbrella-mcp@19.2.0"],
      "env": {
        "UMBRACO_BASE_URL": "https://your-site",
        "UMBRACO_CLIENT_ID": "umbraco-back-office-mcp",
        "UMBRACO_CLIENT_SECRET": "<your client secret>"
      }
    }
  }
}
```

- **Version:** the server should have the same version as the add-on. After you upgrade the add-on, change the version in the config. The Overview, the "MCP client setup" health check and `umbrella-health-check` say when the two differ.
- **HTTPS:** `UMBRACO_BASE_URL` must start with `https://`, because Umbraco refuses to sign in over plain HTTP.
- **Local sites:** for a site on `localhost` the config also sets `NODE_TLS_REJECT_UNAUTHORIZED=0`, because Node.js doesn't trust the ASP.NET Core development certificate. That turns off certificate checks for the MCP server only. Don't use it for a site on another machine.

### Claude Code plugin

For Claude Code in the terminal, in VS Code and JetBrains, and in the Desktop app's Code tab. This repository is a plugin marketplace, so there is nothing to download by hand, and the client secret goes to your system's credential store instead of a file.

1. **Install it.** **Claude Code (plugin)** in Client setup shows these commands with your site and client id filled in:

   ```bash
   claude plugin marketplace add MarcusK00/Umbrella#v19/main
   ```

   ```bash
   claude plugin install umbrella@umbrella --config base_url=https://your-site --config client_id=umbraco-back-office-mcp
   ```

   Inside Claude Code, `/plugin marketplace add MarcusK00/Umbrella#v19/main` and then `/plugin install umbrella@umbrella` do the same and ask for each value.

2. **Add the secret.** Run `/plugin configure umbrella@umbrella` in Claude Code. It hides the secret as you type. Use the same command later to change a value, for example after a **New secret**.

3. **Start it.** Restart Claude Code, or run `/reload-plugins`. `/mcp` lists the server as `plugin:umbrella:umbraco`.

The plugin also adds two commands: `/umbrella:health` explains what loaded and what to fix, and `/umbrella:chat` starts listening for requests from [Umbrella AI](#umbrella-ai).

| Value | Meaning |
|---|---|
| `base_url` | The site's `https://` address |
| `client_id` | The API user's client id. Default `umbraco-back-office-mcp` |
| `client_secret` | The API user's client secret. Kept in your system's credential store |
| `tls_reject_unauthorized` | `1` (the default) checks the site's HTTPS certificate. `0` turns the check off for this MCP server: only for a site on your own machine. Client setup sets it for a `localhost` site |

- **Updates:** after you upgrade the add-on, run `claude plugin marketplace update umbrella` and `claude plugin update umbrella@umbrella`, then restart Claude Code. It doesn't update by itself unless you turn on auto-update (`/plugin` → Marketplaces).
- **Version:** the marketplace follows `v19/main`, so it installs the latest 19.x release. To install a specific one, add the marketplace from its release tag, for example `MarcusK00/Umbrella#v<version>`.
- **One site per install:** the plugin keeps one set of values. For a second site, use the `claude mcp add` command from Client setup.
- **Only Claude Code:** Claude Desktop's chat, Cursor and VS Code's own MCP settings don't load Claude Code plugins. Use their configs instead.

### Codex plugin

For Codex CLI and the ChatGPT desktop app.

1. **Install it.** **Codex (plugin)** in Client setup shows these commands with your site and client id filled in:

   ```bash
   codex plugin marketplace add MarcusK00/Umbrella#v19/main
   codex plugin add umbrella@umbrella
   ```

2. **Set the variables.** Codex passes them on to the server. Add them to your shell profile to keep them, then restart Codex:

   ```bash
   export UMBRACO_BASE_URL=https://your-site
   export UMBRACO_CLIENT_ID=umbraco-back-office-mcp
   export UMBRACO_CLIENT_SECRET="<the client secret>"
   ```

   For a `localhost` site, also `export NODE_TLS_REJECT_UNAUTHORIZED=0`.

3. **Check it.** Ask Codex to run `$health`. `$chat` starts listening for requests from [Umbrella AI](#umbrella-ai).

After you upgrade the add-on, run `codex plugin marketplace upgrade umbrella` and install `umbrella@umbrella` again.

### Antigravity plugin

For Google Antigravity (CLI, IDE and desktop app).

1. **Install it.** **Antigravity (plugin)** in Client setup shows the command and the values to enter:

   ```bash
   agy plugin install https://github.com/MarcusK00/Umbrella/tree/v19/main/plugins/umbrella
   ```

2. **Enable it.** Open **Customizations → Installed** (or run `/plugin` in the Antigravity CLI) and enable **umbrella**. It asks for four values:

   | Variable | Meaning |
   |---|---|
   | `UMBRACO_BASE_URL` | The site's `https://` address |
   | `UMBRACO_CLIENT_ID` | The API user's client id, for example `umbraco-back-office-mcp` |
   | `UMBRACO_CLIENT_SECRET` | The API user's client secret |
   | `NODE_TLS_REJECT_UNAUTHORIZED` | `1` to check HTTPS certificates. `0` only for a `localhost` site with the ASP.NET Core development certificate |

3. **Check it.** Restart or reload, then run `/health`. `/chat` starts listening for requests from [Umbrella AI](#umbrella-ai).

After you upgrade the add-on, run `agy plugin install` again.

## Teams, editors and hosted sites

Give each person, and each AI agent, an API user of their own. Then each one can have its own access, and you can see who changed what. People who share an API user share its settings and show up as one.

![Three API users with their own access: a developer with full access to every product, an editor without deletes and without Automate, and a content agent that only reads the CMS and Forms](docs/images/api-users.png)

The **Overview** shows whether everything works, the default permissions for each product, and one row per API user with its access:

![The Overview: a status banner, the default permissions for CMS, Forms, Automate and Engage with their tool counts, and the connected API users with their access to each product](docs/images/overview.png)

Click a row to look after that user:

![Animation: a row under Connections opens with Edit permissions, Sessions, Info and More. Info shows the last connection and the number of tools for each product, and More holds New secret, Disable API user and Forget connection](docs/images/api-user-actions.gif)

- **Edit permissions:** [its own settings](#different-settings-per-api-user) for each product.
- **Sessions:** what its AI tool [changed](#sessions-and-undo).
- **Info:** client id, last connection, `umbrella-mcp` version, user groups, sections, and how many tools it gets in each product.
- **More → New secret:** replaces a lost or leaked secret and shows the new one once. The old one stops working.
- **More → Disable API user:** its AI tool can no longer sign in. The row then has **Enable API user**.
- **More → Forget connection:** removes the row. The API user isn't deleted.

New secret and Disable need access to the Users section.

**What the rows say.** A user is **Active** when it connected within the last 7 days, and otherwise **Idle**. For each product you see **Default**, the access level when the user has its own settings, **Disabled**, or **No access** when none of its user groups grant that product's section.

**Editors** don't need the site's source code, only Node.js and an AI tool such as Claude Desktop. The dashboard is in the Settings section, so someone with access to it sets them up.

**Hosted sites, such as Umbraco Cloud:** the MCP server runs on each person's machine and connects over HTTPS, so it works with any environment. Open the dashboard on the environment the AI tool should use. API users, permissions and sessions are stored in each environment's own database.

**Shared repositories:** a committed `.mcp.json` holds one client id, so everybody who uses it signs in as the same API user. Use a plugin or the `claude mcp add` command instead, or keep `.mcp.json` out of the repository.

## Tool permissions

Settings → **Umbrella** → **Permissions** decides which tools each AI tool gets. Every product has one of four access levels:

![Animation: the four access levels for Umbraco Forms. Off gives 0 of 117 tools, Read-only 81, No deletes 107 and Full all 117](docs/images/access-levels.gif)

- **Off:** the product isn't loaded, so the AI sees none of its tools. This also wins over `UMBRACO_MCP_MODULES`. Umbraco CMS can't be switched off, because the MCP server signs in through it.
- **Read-only:** only the tools that list and fetch.
- **No deletes:** everything except the tools a product marks as destructive. Those are the deletes and emptying a recycle bin. Also: in Automate, stopping a run, removing or disconnecting steps and rolling back a version. In Forms, running an action on entries. In Engage, ending an A/B test, the main switch off and document type permissions. Unpublishing, moving to the recycle bin, and rolling back content or forms aren't marked, so they stay.
- **Full:** every tool that is switched on. This is the default.

**Defaults** apply to every API user. On top of the level you can switch off whole groups of tools, or single tools:

![Animation: the defaults for Umbraco Forms. An access level is chosen, a group of tools and a single tool are switched off, and the number of tools goes down. One API user then gets its own setting, No deletes, which takes out the delete tools](docs/images/permissions.gif)

The AI never gets a tool you took away, so it can't use it by mistake:

![Animation: an API user set to No deletes is asked to delete a form. The AI answers that it has no tool for that, and Permissions shows delete-form as filtered](docs/images/no-delete-tool.gif)

- **When it applies:** the next time the MCP server starts. Reconnect it in your AI tool after you save.
- **Fewer tools, better choices.** The bar shows how many of the product's tools the AI gets. Switch off the groups you don't use.
- **Your choices are kept.** A tool that the level already removes is shown as **Filtered (Read-only)** or **Filtered (No deletes)**, and comes back when the level allows it. Switching a group off and on keeps the single tools you switched off.
- **Before the first start,** Permissions has no tool groups, because the MCP server reports them when it starts.
- **Unsaved changes:** the page asks before you leave it.
- **If the server can't read the settings** when it starts, because the site answers with an error, it loads the CMS read-only and nothing else. Restart it when the site answers. To be sure of a limit no matter what, set `UMBRACO_READONLY` or `UMBRACO_NO_DESTRUCTIVE` in the [config](#mcp-server-environment-variables). They only take tools away, for every product, and so does the dashboard: neither can undo the other.
- **Older servers** may not know a newer setting. One older than 18.1.0, for example, still offers tools you switched off one by one. The Overview warns about it. Update the version in that AI tool's config.

**This is not a security control.** Anybody with an API user's credentials can call Umbraco's Management API directly. What the API user can do in Umbraco, through its user groups, is the real limit.

The settings are stored in the site's database, so they survive a restart and are shared by all servers of a load-balanced site. Changing them needs access to the Settings section.

### Different settings per API user

Pick an API user in the list on the left to give it settings of its own. A dot marks the users that have some.

- **Customise** copies the defaults for that product, so you can change them for this user. **Use defaults** goes back.
- **A product is either custom or default.** A user can't follow the default tool groups with a level of its own. Products you don't customise keep following the defaults, also when those change.
- **Any API user can be picked,** also one that has never connected. Disabled ones aren't listed.
- **Products without access aren't listed** for a user whose groups don't grant the product's section. Grant the section to one of its groups in Users first.
- **Tool counts** come from that user's own last start, because they depend on its Umbraco permissions. Until its first start there are none. Under Defaults you see the highest count any API user got.

## Umbrella AI

> **Experimental, and never available in production.** It stays off when the ASP.NET Core environment or Umbraco's runtime mode is Production. Anywhere else it is on by default, also on a test or staging site, for every signed-in backoffice user.

Umbrella AI is a chat on your own site. You point at a place on a page and say what you want, and your AI tool makes the change:

![Animation: in Edit, someone clicks a button on the page and asks for another text, then marks an area and asks for a countdown. The AI tool changes the form and the template, and both changes show on the page](docs/images/umbrella-ai.gif)

### Connect it

Your AI tool needs a [connection](#set-up) to the site first. Restart it if it was running before the site had Umbrella AI.

![Animation: the chat on the page shows a sentence with a code. Pasted into the AI tool, it says whose code it is and asks before it connects. The chat then says it is connected](docs/images/umbrella-ai-connect.gif)

1. While signed in to the backoffice, open the site. The chat in the corner shows a sentence such as **Connect to Umbrella AI, code K7M-42Q**.
2. Give that sentence to your AI tool. It tells you whose code it is and asks whether that is you. Say yes.
3. Tell the AI tool to **wait for my requests**, or use the plugin's `chat` command.

Everybody connects this way, and nobody needs access to Settings for it. A code works once, for 10 minutes. **Only use a code from your own chat:** with somebody else's code, their requests would go to your AI tool.

### Use it

![Animation: three requests on a page. Make box 2 look like box 1, with both selected. A shorter text, by clicking it. A sign-up form, by pointing between two elements](docs/images/umbrella-ai-places.gif)

- **Edit** lets you click a place, drag to mark an area, or hold Shift and click to choose several elements. **Browse** lets you use the page as usual. **E** switches between them, and **Esc** leaves Edit.
- **Pictures:** add up to three (PNG, JPG or WebP), also by pasting or dropping them.
- **Ready-made requests** that fit the place, such as **Shorter text**, are under the text field. Type `/` to search them. **Save shortcut** keeps your own.
- **From the backoffice:** choose **Open in Umbrella AI** in the menu beside **Save and preview**, or **Open Umbrella AI** on the Overview. Each opens the page in a new tab. The page must be published, and on the domain you are signed in to. Save first, as the page doesn't show unsaved changes.

### What happens to your site

- **Content is saved as a draft,** unless you ask the AI to publish. You see your drafts on the page, and visitors don't.
- **Templates, partial views, stylesheets and scripts are live at once,** because files have no drafts. The chat says so when it happens.
- **What the AI gets:** the HTML of the place you point at, as you see it, drafts included. Hidden fields and what you typed in fields are left out. For an area it gets the position and what is around it.
- **Permissions:** the AI tool uses its API user's permissions, even where they go beyond your own. The AI tool and the chat say so when they do.
- **In the log:** changes, and each finished request with what the AI says it did, are listed in [Sessions](#sessions-and-undo). The rest of the conversation isn't kept. A change to a file can't be undone there. Several requests can share a session, so look at its other changes before you use **Undo session**.

### Stop it

- **Your own connection:** press **AI is listening** (or **AI isn't listening**) at the top of the chat and choose **Disconnect**. You have one connection at a time, and a connection belongs to one person. The Overview marks it with **Umbrella AI**.
- **The whole site:** set `Umbraco:Mcp:UmbrellaAi:Enabled` to `false` and restart.
- **Somebody else's connection:** an administrator can use the Management API, under `/umbraco/management/api/v1/mcp`. `GET umbrella-ai` lists the people, `DELETE umbrella-ai/people/{userKey}` removes a connection, and `PUT umbrella-ai/people/{userKey}` with `{"enabled":false}` blocks that person until it is switched on again.

## Sessions and undo

Settings → **Umbrella** → **Sessions** is a log of what AI changed on the site, in the CMS, Forms, Automate and Engage:

![Animation: the Sessions tab with example data. Changes by kind and by day, one row per session with its API user and AI tool, and an open session with each change and the Umbrella AI requests](docs/images/sessions.gif)

- **At the top:** the number of sessions, and the changes counted as **Created**, **Edited**, **Published or unpublished** and **Moved or deleted**, and by day. Press a count or a day to filter the list.
- **The list:** one row per session, named after what it changed, with its API user and AI tool. Search by the name of an item, or filter by API user.
- **An open session:** its changes, oldest first. **Open** goes to the item, and **Compare** shows it before the session next to now.

A **session** is what one API user changed from one run of the MCP server. It ends after 30 minutes without changes, after 24 hours, or when something in it is undone. What people change themselves isn't recorded. An older `umbrella-mcp` that sends no session id has its changes grouped per API user, without the name of the AI tool.

### What is recorded

| Items | On the tab | Can be undone |
|---|---|---|
| Content and elements | Created, edited, published, unpublished, moved, moved to the recycle bin, deleted | Yes, except a permanent delete |
| Media | The same, without publishing | New, moved and recycled media, not edits |
| Document types, media types, data types, templates, dictionary items | Created, changed, deleted | No |
| Element folders | Moved, moved to the recycle bin | No |
| Forms, Automate, Engage, and the rest of the CMS (sorting, members, users, languages, partial views and so on) | The product and the tools used, for example **Umbraco Forms: create form** | No |
| Finished [Umbrella AI](#umbrella-ai) requests | What you wrote, the page, and what the AI says it did | No |

- A row for a tool says which tools changed the item, not what they changed in it. It needs an `umbrella-mcp` of the same version as the add-on, or newer.
- The site can't check what an AI says it did, so the row shows it as the AI's own words.
- Checks, tests, uploads of temporary files, scheduled publishes and things a tool failed to do aren't listed.
- A session marked **Incomplete** has a change that couldn't be recorded.

### Undo

![Compare for a page: the text before the session next to the text now, with an Undo button, beside a list of the last changes by API user](docs/images/compare.png)

For content, elements and media, **Undo** puts one item back and **Undo session** everything that can be. The buttons show only where they work.

- **It puts back** the draft and the published version from before the session's first change, and a moved item under its old parent. That can publish or unpublish: the row says beforehand what happens on the live site.
- **It never deletes permanently.** An item the session created goes to the recycle bin.
- **It doesn't overwrite other people's work.** An item somebody edited during or after the session is skipped and named. **Undo anyway** undoes that one item, after saying whose work is lost.
- **It skips an item** when undoing would take other people's pages along (move them first), when its old parent is gone, when it was too large to copy (over 2 MB), or when you lack permission. When Umbraco refuses a step, for example because a mandatory value is missing, the item stays as it was. Properties, languages and templates that no longer exist are left out and named.
- **Start with the latest session** when two changed the same item.
- **It can't take back** what already left the site, such as emails and webhooks.

### Stored copies and personal data

To compare and undo, the site keeps a copy of each item as it was before the session: its name and property values, draft and published. The copies are in the site's own database (tables `umbrellaSession` and `umbrellaChange`), so also in its backups, and **they can hold personal data**.

- A daily job removes each session, with its copies, about 14 days after its last change. Set `Umbraco:Mcp:Rewind:RetentionDays` to keep them for a shorter time.
- Deleting an item permanently removes its copies at once.
- For changes that are only listed, the site keeps the item's name, the tools and the times. For a finished request it keeps the start of its text, the page address and the AI's answer. Names of members, users and form entries are left out.
- To switch recording off, set `Umbraco:Mcp:Rewind:Enabled` to `false`. What is already stored still expires.

### Who can use it

- Everybody with access to the Settings section sees all sessions, with the names of the changed items (also outside their own start nodes) and the finished requests.
- **Compare** needs permission to read the item, and undo needs your own Umbraco permissions on it.
- API users can't see sessions or undo.

### Limits

- A publish schedule set after a session isn't noticed, and undo doesn't restore schedules.
- An item put back lands last among its siblings.
- On a site with several servers, or with two AI sessions of one API user at the same time, changes can be recorded in the wrong order. Undoing one can then take the other's change along without a warning.
- There is no warning when somebody changed an item after the session and then put the AI's exact version back.
- When several people edited an item during a session, only one of them is named.
- A large session takes some seconds to open.

## Recipes

Some jobs in Umbraco have pitfalls an AI can't see from the tools alone. For those the server has short instructions, which the AI gets with `get-recipe`. There are five. Ask for a list to see which ones fit your API user's tools:

- **Put a form on a page,** with blocks or without, with the right form picker and validation scripts, and an automation afterwards if you want one.
- **Set up approval before publishing** in Automate. The approval publishes the draft as it is at that moment, so check it right before you approve.
- **Move or retire pages,** with a check of references and redirects.
- **Handle a request** and **understand the site,** for [Umbrella AI](#umbrella-ai).

The last one gives the AI a short overview of the site before your first Umbrella AI request: up to three root pages, eight languages and one example page with its template and fields, without the content of the fields. Ask for `understand-site` to refresh it.

## Weekly usage signal

Download numbers don't say whether people use Umbrella, as most downloads are bots. So the Overview will ask whether your site may be counted. **This version can't send it yet:** there is no address to send it to, so it asks nothing, notes nothing and sends nothing.

Once it can, this is how it works:

- **Off until a person with the Settings section says yes.** An AI tool can't say yes. The answer counts for the whole site.
- **What is sent,** once for each week in which an AI tool used the site: Umbrella's major version, and whether that was on 1, 2–4 or 5–7 days. For example `{ "umbrella": "19", "days": "2-4" }`. No site id, address, names, content or tool names.
- **What the receiver sees:** as with every web request, the IP address of your server. It must not be stored.
- **Stop it** at the bottom of the Overview. That works at once. Signals already sent can't be deleted, as nothing in them says which site they came from.
- **Never on this site:** set `Umbraco:Mcp:UsageSignal:Enabled` to `false`. It is also off while Umbraco's own telemetry is set to Minimal. The answer is in the database, so do this on a copy of the site too, such as a developer's.

The site keeps the answer, when it was given and by whom, and the days of the last two weeks on which it was used. Only MCP servers from version 19.2.0 count as use.

## Health checks

**In your AI tool,** `umbrella-health-check` says which API user it is signed in as, what each product loaded, and what to fix. It also says when the server and the add-on have different versions.

**In the backoffice,** Settings → Health Check → **MCP** has three checks. They show the same findings as the Overview:

- **MCP products:** which products the site has, whether their APIs answer, and whether the connected MCP servers loaded them.
- **MCP API user:** each API user that has connected, when it last did, whether it can still sign in, and which products its sections reach.
- **MCP client setup:** whether each API user's MCP server has the add-on's version.

An MCP server signs in once, when your AI tool starts it. So the checks show the last connection, not whether one is open right now.

## Configuration

### Site (`appsettings.json`)

| Setting | Default | Meaning |
|---|---|---|
| `Umbraco:Mcp:ClientId` | `umbraco-back-office-mcp` | The client id Client setup starts with, until an API user is picked |
| `Umbraco:Mcp:UmbrellaAi:Enabled` | `true` | Allow [Umbrella AI](#umbrella-ai) outside production |
| `Umbraco:Mcp:Rewind:Enabled` | `true` | Record what API users change, for [Sessions](#sessions-and-undo) |
| `Umbraco:Mcp:Rewind:RetentionDays` | `14` | How many days a session is kept after its last change. At least 1 |
| `Umbraco:Mcp:UsageSignal:Enabled` | `true` | Allow the [weekly usage signal](#weekly-usage-signal), after a person said yes |

### MCP server (environment variables)

| Variable | Meaning |
|---|---|
| `UMBRACO_BASE_URL`, `UMBRACO_CLIENT_ID`, `UMBRACO_CLIENT_SECRET` | The site (`https://`) and the API user. Required |
| `UMBRACO_READONLY` | `true` gives only read-only tools, in every product |
| `UMBRACO_NO_DESTRUCTIVE` | `true` leaves out the destructive tools, in every product |
| `UMBRACO_MCP_MODULES` | Loads products also when the site doesn't report them as installed, for example `forms,automate`. Not a product that is **Off** in Permissions |
| `UMBRACO_INCLUDE_TOOLS`, `UMBRACO_EXCLUDE_TOOLS` | Only these tools, or all but these. Use the name you see, for example `cms--delete-document` or `forms--list-forms` |
| `UMBRACO_TOOL_MODES`, `UMBRACO_INCLUDE_SLICES`, `UMBRACO_EXCLUDE_SLICES` | More filters from Umbraco's MCP toolkit. Slices apply to every product. In the other lists an entry without a product applies to the CMS, `forms:<value>` to one product, and `forms:*` means no limit for that product |
| `UMBRACO_ALLOWED_MEDIA_PATHS` | Folders on the machine the MCP server runs on that files may be uploaded to Media from, separated by commas. A temporary folder is always allowed |

For example, to leave out the tool that deletes forms:

```json
"env": {
  "UMBRACO_EXCLUDE_TOOLS": "forms--delete-form"
}
```

`npx -y umbrella-mcp@<version> --list-tools`, run with the same variables, prints the names of the tools the AI would get.

`UMBRACO_INCLUDE_TOOL_COLLECTIONS` and `UMBRACO_EXCLUDE_TOOL_COLLECTIONS` were removed in 18.1.0. Choose tool groups in [Permissions](#tool-permissions) instead.

## Troubleshooting

Start with `umbrella-health-check` in your AI tool and the **MCP** health checks in the backoffice. If they don't explain it, [open an issue](https://github.com/MarcusK00/Umbrella/issues/new/choose) with both versions and the output of `umbrella-health-check`. Report security vulnerabilities privately: see the [security policy](SECURITY.md).

**The server doesn't start**

| What you see | Likely cause | What to do |
|---|---|---|
| `Could not reach Umbraco at …` | Nothing answers at `UMBRACO_BASE_URL`: the site isn't running, or the host or port is wrong | Start the site or correct the address, then reconnect |
| `Umbraco refused the API user's token request` | A wrong client id or secret, a disabled API user, or an `http://` address | Check the three values. The "MCP API user" check says whether the user can sign in |
| `Could not authenticate against Umbraco` | The first call to the site failed for another reason, shown after the message | Check the three `UMBRACO_*` values and the site's log |
| `UMBRACO_CLIENT_SECRET is required`, or the sign-in fails although the secret is right | `UMBRELLA_CLIENT_SECRET` wasn't set when your AI tool started | Set it, then restart the AI tool, not only the MCP server |
| `UMBRACO_BASE_URL is required` (or another variable) | The config has no `env` entry for it | Copy the config from Client setup again |
| `its HTTPS certificate was not accepted`, or `self-signed certificate` | Node.js doesn't trust the site's certificate | Set `NODE_EXTRA_CA_CERTS=<path to the .pem>`. Only for a site on your own machine: `NODE_TLS_REJECT_UNAUTHORIZED=0` |
| Claude Code plugin: `/mcp` doesn't list `plugin:umbrella:umbraco` | A value is missing, usually the secret | Run `/plugin configure umbrella@umbrella`, then `/reload-plugins` |
| Codex plugin: `umbraco` doesn't start | A variable isn't set where Codex starts | Export all three in your shell profile, then restart Codex |
| Antigravity plugin: `umbrella` stays disabled | Not all four values are filled in | Enable it in **Customizations → Installed** and fill them in |

**Tools are missing**

| What you see | Likely cause | What to do |
|---|---|---|
| Only `cms--` tools | The add-on isn't installed or can't be reached, or a product isn't installed, enabled or on major version 19 | `umbrella-health-check` gives the reason for each product |
| One installed product is missing | It is **Off** in Permissions, or the API user's groups don't grant its section | Change its access, or grant the section to one of its groups. Then reconnect |
| Permissions says "No tool groups reported yet" | No MCP server has started against this site yet | Start it once from your AI tool, then reload the page |
| A change in Permissions has no effect | The server reads the settings when it starts | Reconnect the MCP server |
| The versions differ | Your AI tool's config still has an earlier `umbrella-mcp` | Set `umbrella-mcp@<add-on version>` in the config |

**In the backoffice**

| What you see | Likely cause | What to do |
|---|---|---|
| No **New connection**, and no New secret or Disable under **More** | Your backoffice user has no access to the Users section | Ask someone who has it, then use **Client setup** |
| New connection says the API user could not be created | Often a user group you aren't a member of, or a name or client id that is taken | Go back in the panel, change it and create again |
| Client setup shows the wrong client id | Another API user is picked. Only users with client credentials are listed | Pick the right one |
| The client secret is lost or leaked | Umbraco can't show it again | **More** → **New secret** on the user's row, and put the new one in the AI tool |
| Sessions says `Sessions needs a database update` | The package migration didn't run | Run Umbrella's migration under Packages, then reload |
| A change isn't in Sessions | Recording is off, the server is older than the add-on, the AI edited files on disk, or the change wasn't made by a connected API user | Check `Umbraco:Mcp:Rewind:Enabled`, the server's version and the API user |

**After an upgrade to Umbraco 19**

| What you see | Likely cause | What to do |
|---|---|---|
| A document blueprint tool is refused | Blueprints moved to the Library section | Give one of the API user's groups that section and a blueprint start node |
| Saving is refused when it changes values shared between languages | User groups have a new permission, "Allow editing shared content" | Give it to one of the API user's groups |
| The site doesn't start, and the log mentions `HMACSecretKey` | .NET 11 refuses a badly formed `Umbraco:CMS:Imaging:HMACSecretKey` | Replace it with a valid Base64 key. Keys Umbraco made itself are fine |

## Upgrade from Umbraco 18

1. **Back up the database,** then upgrade the site to Umbraco 19 and `Umbraco.Community.Umbrella` to 19.x together. Umbrella 18.x doesn't install on Umbraco 19. Your permissions, API users and connections are kept.
2. **Change the server version** in every AI tool's config to the add-on's version, for example `umbrella-mcp@19.2.0`. The Overview shows which API users still use an older one.
3. **Plugin users** switch to the plugin for Umbraco 19:
   - **Claude Code:** remove the old marketplace first, then follow [Claude Code plugin](#claude-code-plugin) again. This also removes the saved client secret, so have it ready, or make a new one with **More** → **New secret**.

     ```bash
     claude plugin marketplace remove umbrella
     ```

   - **Codex:** remove the `umbrella` marketplace and plugin, then follow [Codex plugin](#codex-plugin) again. Your variables stay the same.
   - **Antigravity:** run the install command under [Antigravity plugin](#antigravity-plugin), and check that the four values are still filled in.
4. **Restart the AI tool** and ask it to call `umbrella-health-check`.
5. **Check Permissions.** Tool groups that are new in 19 are on by default, such as Engage's `start-page`. The CMS groups `indexer` and `searcher` are now one group, `search`. If you had switched off either of them, `search` is off, and tools you had switched off stay off under their new names.

## Compatibility

| Component | Version |
|---|---|
| Umbraco CMS | 19.x (.NET 11) |
| Node.js | 22.23.4 or later. On Node 24: 24.22.1 or later. On Node 26: 26.12.1 or later |
| Umbraco Forms, Umbraco Automate, Umbraco Engage | 19.x |
| `@umbraco-cms/mcp-server-sdk` | 1.3.0 (one copy shared by all products) |
| `@umbraco-cms/mcp-dev` | 19.0.0 |
| `@umbraco-forms/mcp` | 19.0.1 |
| `@umbraco-automate/mcp` | 19.0.1 |
| `@umbraco-engage/mcp` | 19.0.1 |

## Known limitations

- Permissions are guardrails in the MCP server, not access control. The API user's own Umbraco permissions are the limit ([Tool permissions](#tool-permissions)).
- Sessions lists changes in every product, but only content, elements and media can be undone, with some [limits](#limits).
- Umbrella AI is experimental and never works in production.
- Tool names have a prefix (`cms--get-document`), so they differ from the names in the CMS's own MCP server.
- Switching on one tool group doesn't switch on the groups it depends on. For example, `media` doesn't add `temporary-file`.
- `--list-tools` is the only command-line option.

## Develop

The add-on is in `src/Umbraco.Mcp`, the server in `npm/`, and a demo site with Forms, Automate and Engage in `demo-site/`.

```bash
dotnet test Umbraco.Mcp.slnx
cd npm && npm install && npm test && npm run build
```

- Setup from scratch, the demo site and the end-to-end checks: [docs/development.md](docs/development.md)
- How it works inside: [docs/architecture.md](docs/architecture.md)
- Adding a product: [docs/adding-a-product.md](docs/adding-a-product.md)
- Before merging: [docs/merging.md](docs/merging.md)
- Releasing: [docs/releasing.md](docs/releasing.md)

Umbrella is a community project, not an official Umbraco HQ package.

## License

[MIT](LICENSE)
