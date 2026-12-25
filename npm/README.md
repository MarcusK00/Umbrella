# umbrella-mcp

> **This server needs the [`Umbraco.Community.Umbrella`](https://www.nuget.org/packages/Umbraco.Community.Umbrella) NuGet package in your Umbraco site.** Install it first:
>
> ```bash
> dotnet add package Umbraco.Community.Umbrella --version "18.*"
> ```
>
> Without it the server starts with the Umbraco CMS tools only: no Forms, Automate or Engage, and no New connection, Permissions, Sessions or Umbrella AI.

One MCP server for your whole Umbraco site. It asks the site which products are installed and gives your AI tool the tools for exactly those: Umbraco CMS always, and Umbraco Forms, Automate and Engage when the site has them. Each tool name starts with its product: `cms--`, `forms--`, `automate--` or `engage--`.

![Animation: the AI tool starts umbrella-mcp with npx. It signs in to the site and asks what is installed, and the site answers CMS, Forms and Automate, but not Engage. Only those tools are loaded, with a product prefix](https://raw.githubusercontent.com/MarcusK00/Umbrella/v18/main/docs/images/how-it-works.gif)

## Set up

You don't install this package yourself: your AI tool starts it with `npx`.

1. Install the NuGet package above in your site and restart it.
2. In the backoffice, open Settings → **Umbrella** → **Overview** and click **New connection**. It creates an API user and shows its client secret and the config for your AI tool.
3. Add the config to your AI tool, restart it, and ask it to *"call umbrella-health-check"*. It says what loaded, and why something didn't.

The config looks like this:

```json
{
  "mcpServers": {
    "umbraco": {
      "command": "npx",
      "args": ["-y", "umbrella-mcp@18.1.8"],
      "env": {
        "UMBRACO_BASE_URL": "https://your-site",
        "UMBRACO_CLIENT_ID": "umbraco-back-office-mcp",
        "UMBRACO_CLIENT_SECRET": "<your client secret>"
      }
    }
  }
}
```

- Use the same version as the NuGet package. The two are released together.
- `UMBRACO_BASE_URL` must start with `https://`.
- Requires Umbraco 18, and Node.js 22.23.4 or later (24.22.1 or later on Node 24, 26.12.1 or later on Node 26).

## Options

Most settings are in the backoffice, under Settings → Umbrella → **Permissions**. These environment variables work on top of them:

| Variable | Meaning |
|---|---|
| `UMBRACO_READONLY` | `true` gives only read-only tools, in every product |
| `UMBRACO_NO_DESTRUCTIVE` | `true` leaves out the tools a product marks as destructive, in every product |
| `UMBRACO_INCLUDE_TOOLS`, `UMBRACO_EXCLUDE_TOOLS` | Only these tools, or all but these, for example `forms--delete-form` |
| `UMBRACO_MCP_MODULES` | Loads products also when the site doesn't report them as installed, for example `forms,automate` |
| `UMBRACO_TOOL_MODES`, `UMBRACO_INCLUDE_SLICES`, `UMBRACO_EXCLUDE_SLICES` | More filters from Umbraco's MCP toolkit |
| `UMBRACO_ALLOWED_MEDIA_PATHS` | Folders on this machine that files may be uploaded to Media from, separated by commas |

`umbrella-mcp --list-tools`, run with the same variables, prints the names of the tools the AI would get.

For the [Sessions](https://github.com/MarcusK00/Umbrella/blob/v18/main/README.md#sessions-and-undo) log in the backoffice, the server adds headers to its requests to your site: `X-Umbrella-Session` (a new id for each run), `X-Umbrella-Client` (the AI tool's name) and, for a tool that can change something, `X-Umbrella-Tool` (the tool's name).

## Documentation

- [Full documentation for Umbraco 18](https://github.com/MarcusK00/Umbrella/blob/v18/main/README.md): plugins, permissions, Sessions, Umbrella AI, troubleshooting and limits
- Other Umbraco versions: [Umbraco 19](https://github.com/MarcusK00/Umbrella/blob/v19/main/README.md), [Umbraco 17](https://github.com/MarcusK00/Umbrella/blob/v17/main/README.md)
- [Issues on GitHub](https://github.com/MarcusK00/Umbrella/issues): bugs, ideas and questions

Umbrella is a community project, not an official Umbraco HQ package. MIT licensed.
