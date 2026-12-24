[![NuGet downloads](https://img.shields.io/nuget/dt/umbraco.community.umbrella)](https://www.nuget.org/packages/Umbraco.Community.Umbrella)

**Let your AI tool work with your Umbraco site: content, forms, automations and personalisation, through one MCP server.**

Tired of having to configure multiple config files to be able to use Umbraco's official MCP packages? Install Umbrella in your site, then connect Claude Code, Codex, Antigravity, VS Code, Cursor or Claude Desktop with one single config. The AI gets tools for exactly the Umbraco products your site has: Umbraco CMS always, plus Umbraco Forms, Automate and Engage when they are installed. No product installed, no tools for it, so the AI isn't buried in tools it can't use.

![Umbrella, an Umbraco community add-on: one AI connection for your whole Umbraco site. CMS, Forms, Automate and Engage](https://raw.githubusercontent.com/MarcusK00/Umbrella/v18/main/docs/images/umbrella-cover.png)

> "Create a contact form with name, email and message fields."
> "Add a news article under the News page and save it as a draft."
> "Which personas do we have in Engage?"
> "Create an automation that sends an email to me each time the contact form has been submitted"

## What you get

- **One server for every product.** Every tool is prefixed with its product (`forms--list-forms`), so the AI picks the right one.
- **Set up a person in one panel.** **New connection** on Settings → Umbrella → Overview creates their API user, its client secret and its access per product, then shows a ready-made setup for your preferred AI client, filled in with your site's address and the new client id. The setup holds no secret, so you can send it to an editor who has no access to the code.
- **Look after each user.** Click an API user's row on the Overview for its permissions, its sessions, its details, a new secret (for a lost or leaked one), disable and enable, and forget.
- **Plugins for Claude Code, Codex and Antigravity.** The Overview gives you install commands so you don't edit config files by hand and secrets stay out of source control.
- **Access per MCP user.** Each person or agent connects as its own API user. In **Settings → Umbrella → Permissions** each one gets its own access per product: **Off**, **Read-only**, **No deletes** or **Full**, and single groups of tools can be switched off.
- **See what AI changed.** **Settings → Umbrella → Sessions** lists what each AI session changed, in the CMS, Forms, Automate and Engage, with search and filters. Compare a page with how it was before, and undo a change when needed. Undo covers content and media, and on Umbraco 18 and later also elements. Changes are kept for about 14 days.
- **Point at the page (experimental).** With **Umbrella AI**, a signed-in backoffice user clicks a place on the site and tells their AI tool what to change there. It is on by default outside production, never works on a live production site, and can be switched off.
- **Easy to check.** Backoffice health checks show which products were found and which API user the AI signed in as. In the AI tool, `umbrella-health-check` explains what loaded and why.

## How it works

![Animation: an AI tool starts umbrella-mcp, which asks the Umbraco site which products are installed, loads CMS, Forms and Automate but not Engage, which isn't installed, and hands their prefixed tools back to the AI tool](https://raw.githubusercontent.com/MarcusK00/Umbrella/v18/main/docs/images/umbrella-animation.svg)

Umbrella has two parts, released together with the same version number:

| Part | Where it runs | Job |
|---|---|---|
| [`Umbraco.Community.Umbrella`](https://www.nuget.org/packages/Umbraco.Community.Umbrella) | In your site | Detects the installed products and adds the dashboard and health checks |
| [`umbrella-mcp`](https://www.npmjs.com/package/umbrella-mcp) | On the machine running your AI tool | The MCP server. Your AI tool starts it with `npx`, so there is nothing to install |

The server signs in as an Umbraco API user, asks the site which products it has, and loads the tools for exactly those. The package doesn't depend on any product package: it detects them by name.

## Multiple API users, each with its own access

![Animation: a dev agent, a content agent and an ops agent connect to the same site through umbrella-mcp, each as its own API user. The dev agent has full access; the content agent can list forms but gets no delete tool for pages; the ops agent runs an automation and asks umbrella-health-check what it can use. A table then shows each agent's access per product.](https://raw.githubusercontent.com/MarcusK00/Umbrella/v18/main/docs/images/umbrella-agents.svg)

Each person, or each AI agent (up to you how you want to use it), connects as its own API user and gets its own access per product. A content agent can list forms but never gets a tool to delete pages; an ops agent can run automations while Forms stays off for it. `umbrella-health-check` tells each agent what it can use.

### Overview Tab
![Overview tab: connection status, default permissions per product with a coloured strip showing how many of its tools are on, and one row per API user with its access per product, Client setup and New connection](https://raw.githubusercontent.com/MarcusK00/Umbrella/v18/main/docs/images/1%20Overview.png)

![An API user's Actions menu on the Overview: Edit permissions, Info, New secret, Disable API user and Forget connection](https://raw.githubusercontent.com/MarcusK00/Umbrella/v18/main/docs/images/2%20User%20Actions.png)

From here you can see the supported Umbraco products that are installed, the connected API users, and the default permissions. Here it's also possible to create new API users.

### Permissions Tab
![Site-wide default tool permissions: set Off, Read-only, No deletes or Full per product, see how many tools are on, and toggle tool groups or individual tools](https://raw.githubusercontent.com/MarcusK00/Umbrella/v18/main/docs/images/3%20Defaults.png)

Here you can configure the default tool permissions, but you can also go into an individual user and configure their tool permissions.

### Individual API Users
![One API user's tool permissions: products following the defaults stay compact with a Customise button, and Custom marks the products with their own settings](https://raw.githubusercontent.com/MarcusK00/Umbrella/v18/main/docs/images/4%20User%20Perm.png)

Here it is possible to click customise and it will open a box for changing the permissions

![Custom permissions for one API user: its own access level per product and how many of the product's tools it gets](https://raw.githubusercontent.com/MarcusK00/Umbrella/v18/main/docs/images/5%20Custom%20Perm.png)

If you really want to dig down into the tool permissions, it's also possible to change individual tool groups / tools

![Advanced permissions for one API user: switch tool groups and single tools on or off, with Destructive and Read-only badges and the tools the access level filters out](https://raw.githubusercontent.com/MarcusK00/Umbrella/v18/main/docs/images/6%20Advanced%20perm.png)

## Get started

1. **Install the package** and restart the site. Umbrella's major version follows Umbraco's, so pick the command for your Umbraco version:

   ```bash
   # Umbraco 19
   dotnet add package Umbraco.Community.Umbrella

   # Umbraco 18
   dotnet add package Umbraco.Community.Umbrella --version "18.*"

   # Umbraco 17
   dotnet add package Umbraco.Community.Umbrella --version "17.*"
   ```

   Without `--version`, NuGet installs the newest version, which needs the newest Umbraco (19), so on Umbraco 18 and 17 the `--version` is needed.
2. **Create the connection.** In **Settings → Umbrella → Overview**, click **New connection**: name the person or agent, pick what it may use per product and its user groups, and create it. Copy the client secret it shows once (Umbraco only keeps a hash), then the config for their AI tool, and follow the steps it shows. Using Claude Code, Codex or Antigravity? Pick the plugin there: see *Plugins* below.
3. **Say hello.** Ask the AI to *"call umbrella-health-check"*. It lists each product and how many tools it loaded.

No access to the Users section? Then New connection isn't shown: ask someone who has it, or have them create the API user in Users → Create → API user, then click **Client setup** on the Overview to copy its config. Older Umbrella versions have no New connection and work that way too.

The setup guide has each step in detail, including the secret, plugins and troubleshooting: [for Umbraco 19](https://github.com/MarcusK00/Umbrella/blob/v19/main/README.md), [for Umbraco 18](https://github.com/MarcusK00/Umbrella/blob/v18/main/README.md) and [for Umbraco 17](https://github.com/MarcusK00/Umbrella/blob/v17/main/README.md).

## Plugins (Claude Code, Codex, Antigravity)

Umbrella is also packaged as a plugin for Claude Code, Codex and Antigravity, so you don't edit a config file by hand and the secret never lands in one. You need the site with the package installed and an API user with its client secret (steps 1 and 2 above).

- **Claude Code:** run `claude plugin marketplace add MarcusK00/Umbrella#v19/main` (`#v18/main` for Umbraco 18, `#v17/main` for Umbraco 17) and `claude plugin install umbrella@umbrella --config base_url=https://your-site --config client_id=umbraco-back-office-mcp`, then `/plugin configure umbrella@umbrella` for the secret.
- **Codex:** run `codex plugin marketplace add MarcusK00/Umbrella#v19/main` (`#v18/main` for Umbraco 18, `#v17/main` for Umbraco 17) and `codex plugin add umbrella@umbrella`, and export `UMBRACO_BASE_URL`, `UMBRACO_CLIENT_ID` and `UMBRACO_CLIENT_SECRET`.
- **Antigravity:** run `agy plugin install https://github.com/MarcusK00/Umbrella/tree/v19/main/plugins/umbrella` (`v18/main` for Umbraco 18, `v17/main` for Umbraco 17), then enable **umbrella** in **Customizations → Installed** (or `/plugin`) and enter `UMBRACO_BASE_URL`, `UMBRACO_CLIENT_ID`, `UMBRACO_CLIENT_SECRET` and `NODE_TLS_REJECT_UNAUTHORIZED`.

More on values, updates and limits in the full documentation: [Umbraco 19](https://github.com/MarcusK00/Umbrella/blob/v19/main/README.md#claude-code-plugin), [Umbraco 18](https://github.com/MarcusK00/Umbrella/blob/v18/main/README.md#claude-code-plugin) or [Umbraco 17](https://github.com/MarcusK00/Umbrella/blob/v17/main/README.md#claude-code-plugin).

## Requirements

| | |
|---|---|
| Umbraco | 17 (Umbrella 17.x), 18 (Umbrella 18.x) or 19 (Umbrella 19.x) |
| Products | Umbraco CMS. Forms, Automate and Engage are optional: Umbrella adds their tools when they are installed |
| AI tool machine | Node.js 22.23.4+, 24.22.1+ or 26.12.1+ |

## More

- Full documentation, [Umbraco 19](https://github.com/MarcusK00/Umbrella/blob/v19/main/README.md), [Umbraco 18](https://github.com/MarcusK00/Umbrella/blob/v18/main/README.md) or [Umbraco 17](https://github.com/MarcusK00/Umbrella/blob/v17/main/README.md): configuration, tool groups, troubleshooting and known limitations
- [Issues on GitHub](https://github.com/MarcusK00/Umbrella/issues): bugs, ideas and questions
- [Security policy](https://github.com/MarcusK00/Umbrella/blob/v19/main/SECURITY.md): report vulnerabilities privately

Umbrella is a community project, not an official Umbraco HQ package. MIT licensed.

It is possible to extend Umbrella to have it support your own MCP servers as well, so you can have everything together.