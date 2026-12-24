# umbrella-mcp

One MCP server for your Umbraco site. It loads the Umbraco CMS tools, plus Umbraco Forms, Umbraco Automate and Umbraco Engage tools when the site has those products installed. Tools are prefixed `cms--`, `forms--`, `automate--` and `engage--`, and `umbrella-health-check` explains what loaded and why.

## Setup

Product detection needs the [`Umbraco.Community.Umbrella`](https://www.nuget.org/packages/Umbraco.Community.Umbrella) NuGet package in the site. That package also adds **New connection** to the backoffice (Settings → Umbrella → Overview), which creates an API user with its client secret and access and shows the config for your AI tool, so you normally never install this package by hand. Your AI tool starts it with `npx`:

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

- Use the same version as the NuGet package: the two are released together.
- The client id and secret belong to an Umbraco API user with client credentials. **New connection** on Settings → Umbrella → Overview creates one, with its secret and its user groups; without access to the Users section, create it in Users and give its user groups the sections of the products the AI should use.
- `UMBRACO_BASE_URL` must be `https://`: the Management API token endpoint rejects plain HTTP.

Without the NuGet package, the server still starts, with CMS tools only.

With it, what a session changes in any product is listed on Settings → Umbrella → **Sessions**, where changes to content, elements and media can be compared and undone ([details and limits](https://github.com/MarcusK00/Umbrella/blob/v18/main/README.md#sessions-and-undo)). For that, the server adds headers to its requests: `X-Umbrella-Session` (a new id per run), `X-Umbrella-Client` (the AI tool's name) and, for a tool that can change something, `X-Umbrella-Tool` (the tool's name).

[Umbrella AI](https://github.com/MarcusK00/Umbrella/blob/v18/main/README.md#umbrella-ai) (experimental) lets a linked user choose a place on a page and ask their AI tool to change it. It is on by default and unavailable in production. Sessions lists finished requests with what the AI says it did. File edits can't be undone there.

To change part of a template, partial view, stylesheet or script, the AI sends only the text that changes (`edits`), not the whole file.

## Options

| Environment variable | Meaning |
|---|---|
| `UMBRACO_MCP_MODULES` | Force modules on without detection, for example `forms,automate` |
| `UMBRACO_READONLY` | `true` registers only read-only tools, for every product |
| `UMBRACO_NO_DESTRUCTIVE` | `true` leaves out tools the products mark as destructive (`destructiveHint`), for every product |
| `UMBRACO_INCLUDE_SLICES`, `UMBRACO_EXCLUDE_SLICES` | Toolkit slice filters, for every product |
| `UMBRACO_ALLOWED_MEDIA_PATHS` | Folders on the machine the MCP server runs on that files may be uploaded to Media from, separated by commas. A temporary folder is always allowed; the AI is told which one, and copies a file there first |
| `UMBRACO_INCLUDE_TOOLS`, `UMBRACO_EXCLUDE_TOOLS`, `UMBRACO_TOOL_MODES` | Filters. Unprefixed entries apply to CMS, `forms:<value>` to Forms; the tool lists also accept names like `forms--list-forms` |

Tool groups switched off in the backoffice (Settings → Umbrella) are left out on the next start. A product set to read-only there registers only its read-only tools, and one set to no destructive tools leaves out its destructive tools; both always apply.

Every tool group is on until the dashboard saves a list for that product (the defaults, or that API user's own settings).

`UMBRACO_INCLUDE_TOOL_COLLECTIONS` and `UMBRACO_EXCLUDE_TOOL_COLLECTIONS` were removed in 18.1.0: choose tool groups in Permissions.

`umbrella-mcp --list-tools`, run with the same environment variables, prints the tool names it would register, then exits.

Requires Node.js 22.23.4 or later (24.22.1 or later on Node 24, 26.12.1 or later on Node 26) and Umbraco 18. The add-on this server pairs with, including setup and configuration: https://www.nuget.org/packages/Umbraco.Community.Umbrella

On another Umbraco version, use the umbrella-mcp version that matches the site's add-on: the add-on's Umbrella dashboard shows the exact `npx` line. Documentation: [Umbraco 19](https://github.com/MarcusK00/Umbrella/blob/v19/main/README.md), [Umbraco 17](https://github.com/MarcusK00/Umbrella/blob/v17/main/README.md).

Bugs, ideas and questions: https://github.com/MarcusK00/Umbrella/issues
