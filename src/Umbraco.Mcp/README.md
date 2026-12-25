[![NuGet downloads](https://img.shields.io/nuget/dt/umbraco.community.umbrella)](https://www.nuget.org/packages/Umbraco.Community.Umbrella)

**One MCP server for your whole Umbraco site.** Install Umbrella in your site, and your AI tool gets the tools for exactly the Umbraco products you have: Umbraco CMS always, and Umbraco Forms, Automate and Engage when they are installed. It works with Claude Code, Codex, Antigravity, VS Code, Cursor, Claude Desktop and other MCP clients.

![One server for the whole site: CMS, Forms, Automate and Engage under one umbrella. One package in your site, one config for your AI tool](https://raw.githubusercontent.com/MarcusK00/Umbrella/v17/main/docs/images/cover-one-server.png)

> - "Create a sign-up form for the next meetup and put it on the homepage."
> - "Post in Slack every time someone signs up."
> - "Add a news article under News and save it as a draft."

## What you get

- **One server for every product.** Each tool name starts with its product (`forms--list-forms`), so the AI picks the right one, and one request can use them all.
- **A connection in three steps.** **New connection** creates an API user for a person or an AI agent, with its own access and client secret, and shows the config for their AI tool. Claude Code, Codex and Antigravity can use a plugin instead.
- **Access you decide.** **Off**, **Read-only**, **No deletes** or **Full** for each product, for everybody or for one API user. You can also switch off groups of tools, or single tools.
- **A log of what AI changed.** **Sessions** lists what each AI session changed in the CMS, Forms, Automate and Engage. You can compare content with how it was before, and undo it if you need to.
- **Umbrella AI (experimental).** Point at a place on your own page and say what you want changed. It is never available in production.
- **Health checks.** The backoffice and the tool `umbrella-health-check` say what loaded, what didn't, and why.

The pictures are from Umbraco 19, so version numbers and tool counts differ on Umbraco 17. The names and numbers in them are example data.

## How it works

![Animation: the AI tool starts umbrella-mcp with npx. It signs in to the site and asks what is installed, and the site answers CMS, Forms and Automate, but not Engage. Only those tools are loaded, with a product prefix](https://raw.githubusercontent.com/MarcusK00/Umbrella/v17/main/docs/images/how-it-works.gif)

| Part | Where it runs | What it does |
|---|---|---|
| `Umbraco.Community.Umbrella` (this package) | In your site | Finds the installed products, and adds the Umbrella dashboard and the health checks |
| [`umbrella-mcp`](https://www.npmjs.com/package/umbrella-mcp) | On the machine that runs the AI tool | The MCP server. The AI tool starts it with `npx`, so there is nothing to install |

The two are released together with the same version number. This package doesn't depend on any of the products: it finds them by name.

## Get started

1. **Install the package** and restart the site. Umbrella has the same major version as Umbraco:

   ```bash
   # Umbraco 19
   dotnet add package Umbraco.Community.Umbrella

   # Umbraco 18
   dotnet add package Umbraco.Community.Umbrella --version "18.*"

   # Umbraco 17
   dotnet add package Umbraco.Community.Umbrella --version "17.*"
   ```

2. **Create a connection.** In the backoffice, open Settings → **Umbrella** → **Overview** and click **New connection**. Name the person or agent, choose its access, and create it.

   ![Animation: New connection. Details with a name and a suggested client id, Access per product and user groups, Review, then the client secret, which is shown once](https://raw.githubusercontent.com/MarcusK00/Umbrella/v17/main/docs/images/new-connection.gif)

3. **Copy what the panel shows:** the client secret (shown only once) and the config for the AI tool. The config never contains the secret, so you can send it to a colleague.
4. **Restart the AI tool** and ask it to *"call umbrella-health-check"*. It lists each product and how many tools it loaded.

The machine that runs the AI tool needs Node.js 22.23.4 or later (24.22.1 or later on Node 24, 26.12.1 or later on Node 26).

**No New connection button?** It needs access to the Users section. Ask someone who has it, or have them create an API user with client credentials in Users. Then use **Client setup** on the Overview to copy its config.

## Decide what the AI may do

![Animation: the four access levels for Umbraco Forms. Off gives 0 of 117 tools, Read-only 81, No deletes 107 and Full all 117](https://raw.githubusercontent.com/MarcusK00/Umbrella/v17/main/docs/images/access-levels.gif)

The AI never gets a tool you took away, so it can't use it by mistake. This is a guardrail, not a security control: what the API user can do in Umbraco, through its user groups, is the real limit.

## See what AI changed

![Animation: the Sessions tab with example data. Changes by kind and by day, one row per session with its API user and AI tool, and an open session with each change](https://raw.githubusercontent.com/MarcusK00/Umbrella/v17/main/docs/images/sessions.gif)

To compare and undo, copies of the changed content are kept in your site's own database for about 14 days. They can hold personal data. You can shorten that time or switch recording off: see [Sessions and undo](https://github.com/MarcusK00/Umbrella/blob/v17/main/README.md#sessions-and-undo).

## Point at the page (experimental)

![Animation: in Edit, someone clicks a button on the page and asks for another text, then marks an area and asks for a countdown. The AI tool makes both changes, and they show on the page](https://raw.githubusercontent.com/MarcusK00/Umbrella/v17/main/docs/images/umbrella-ai.gif)

Umbrella AI is a chat on your own site, for signed-in backoffice users. It is on by default outside production, never available in production, and can be switched off. Content is saved as a draft, but changes to templates, stylesheets and scripts are live at once: see [Umbrella AI](https://github.com/MarcusK00/Umbrella/blob/v17/main/README.md#umbrella-ai).

## Full documentation

Set up step by step, [plugins](https://github.com/MarcusK00/Umbrella/blob/v17/main/README.md#claude-code-plugin), permissions, configuration, troubleshooting and limits: [Umbraco 19](https://github.com/MarcusK00/Umbrella/blob/v19/main/README.md), [Umbraco 18](https://github.com/MarcusK00/Umbrella/blob/v18/main/README.md), [Umbraco 17](https://github.com/MarcusK00/Umbrella/blob/v17/main/README.md).

- [Issues on GitHub](https://github.com/MarcusK00/Umbrella/issues): bugs, ideas and questions
- [Security policy](https://github.com/MarcusK00/Umbrella/blob/v17/main/SECURITY.md): report vulnerabilities privately

Umbrella is a community project, not an official Umbraco HQ package. MIT licensed.
