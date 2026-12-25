[![NuGet downloads](https://img.shields.io/nuget/dt/umbraco.community.umbrella)](https://www.nuget.org/packages/Umbraco.Community.Umbrella)

**Let your AI tool work with your whole Umbraco site: content, forms, automations and personalisation, through one MCP server.**

Tired of setting up a separate config for each of Umbraco's MCP servers? Install Umbrella in your site and connect Claude Code, Codex, Antigravity, VS Code, Cursor or Claude Desktop with one single config. The AI gets tools for exactly the products your site has: Umbraco CMS always, and Umbraco Forms, Automate and Engage when they are installed. No product, no tools for it, so the AI isn't buried in tools it can't use.

![One server for the whole site: CMS, Forms, Automate and Engage under one umbrella. One package in your site, one config for your AI tool](https://raw.githubusercontent.com/MarcusK00/Umbrella/v19/dev/docs/images/cover-one-server.png)

> - "Create a sign-up form for the next meetup and put it on the homepage."
> - "Post in Slack every time someone signs up."
> - "Would another headline get more sign-ups? Test it."
> - "Add a news article under News and save it as a draft."

## One request, all your products

![Animation: one request, "Set up the January meetup: a form, a page, a Slack message and a goal". The AI tool makes the form in Umbraco Forms, the page in the CMS, the automation in Automate and the goal in Engage](https://raw.githubusercontent.com/MarcusK00/Umbrella/v19/dev/docs/images/one-request.gif)

Each tool name starts with its product, so the AI picks the right one. You just say what you want.

## Connect a person or an AI agent

![Animation: New connection. Details with a name and a suggested client id, Access per product and user groups, Review, then the client secret, which is shown once. The new API user is then listed as waiting for its first connection](https://raw.githubusercontent.com/MarcusK00/Umbrella/v19/dev/docs/images/new-connection.gif)

**New connection** in the backoffice creates an API user for a person or an AI agent, with its own access and client secret. It then shows a ready-made config for their AI tool, or the commands that install the plugin for Claude Code, Codex or Antigravity. The config holds no secret, so you can send it to an editor who has no access to the code.

## You decide what the AI may do

![Three API users with their own access: a developer with full access to every product, an editor without deletes and without Automate, and a content agent that only reads the CMS and Forms](https://raw.githubusercontent.com/MarcusK00/Umbrella/v19/dev/docs/images/api-users.png)

Choose **Off**, **Read-only**, **No deletes** or **Full** for each product, for everybody or for one API user. You can also switch off groups of tools, or single tools:

![Animation: the defaults for Umbraco Forms. An access level is chosen, a group of tools and a single tool are switched off, and the number of tools goes down. One API user then gets its own setting, No deletes, which takes out the delete tools](https://raw.githubusercontent.com/MarcusK00/Umbrella/v19/dev/docs/images/permissions.gif)

## See what AI changed

![Animation: the Sessions tab with example data. Changes by kind and by day, one row per session with its API user and AI tool, and an open session with each change](https://raw.githubusercontent.com/MarcusK00/Umbrella/v19/dev/docs/images/sessions.gif)

**Sessions** is a log of what each AI session changed in the CMS, Forms, Automate and Engage. Search it, filter it, and compare a page with how it was before. If you need to, you can also undo changes to content and media, and on Umbraco 18 and later to elements. Sessions are kept in your site's own database for about 14 days.

## Point at the page (experimental)

![Animation: in Edit, someone clicks a button on the page and asks for another text, then marks an area and asks for a countdown. The AI tool makes both changes, and they show on the page](https://raw.githubusercontent.com/MarcusK00/Umbrella/v19/dev/docs/images/umbrella-ai.gif)

**Umbrella AI** is a chat on your own site. Click a place, say what you want, and your AI tool makes the change while you watch. Content is saved as a draft. Umbrella AI is for signed-in backoffice users, is on by default outside production, is never available in production, and can be switched off.

## How it works

![Animation: the AI tool starts umbrella-mcp with npx. It signs in to the site and asks what is installed, and the site answers CMS, Forms and Automate, but not Engage. Only those tools are loaded, with a product prefix](https://raw.githubusercontent.com/MarcusK00/Umbrella/v19/dev/docs/images/how-it-works.gif)

| Part | Where it runs | What it does |
|---|---|---|
| [`Umbraco.Community.Umbrella`](https://www.nuget.org/packages/Umbraco.Community.Umbrella) | In your site | Finds the installed products, and adds the Umbrella dashboard and the health checks |
| [`umbrella-mcp`](https://www.npmjs.com/package/umbrella-mcp) | On the machine that runs the AI tool | The MCP server. The AI tool starts it with `npx`, so there is nothing to install |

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

2. **Create a connection.** In the backoffice, open Settings → **Umbrella** → **Overview** and click **New connection**. Copy the client secret and the config it shows into your AI tool.
3. **Say hello.** Ask the AI to *"call umbrella-health-check"*. It lists each product and how many tools it loaded.

Step by step, with plugins, permissions and troubleshooting: the documentation for [Umbraco 19](https://github.com/MarcusK00/Umbrella/blob/v19/main/README.md), [Umbraco 18](https://github.com/MarcusK00/Umbrella/blob/v18/main/README.md) and [Umbraco 17](https://github.com/MarcusK00/Umbrella/blob/v17/main/README.md).

## Requirements

| | |
|---|---|
| Umbraco | 17, 18 or 19, with the Umbrella version of the same major |
| Products | Umbraco CMS. Forms, Automate and Engage are optional |
| Machine that runs the AI tool | Node.js 22.23.4 or later (24.22.1 or later on Node 24, 26.12.1 or later on Node 26) |

The pictures are from Umbraco 19, and the names and numbers in them are example data.

## More

- [Issues on GitHub](https://github.com/MarcusK00/Umbrella/issues): bugs, ideas and questions
- [Security policy](https://github.com/MarcusK00/Umbrella/blob/v19/main/SECURITY.md): report vulnerabilities privately
- [Add a product](https://github.com/MarcusK00/Umbrella/blob/v19/main/docs/adding-a-product.md): Umbrella is open source, and can be extended with another product's MCP tools

Umbrella is a community project, not an official Umbraco HQ package. MIT licensed.
