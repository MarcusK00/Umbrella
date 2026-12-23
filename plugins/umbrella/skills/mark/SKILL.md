---
name: mark
description: Listen for places the user marks on their Umbraco site and make the changes they ask for. Use when the user runs /umbrella:mark or asks to start marking.
---

# Marking

Call `wait-for-mark` and follow its description: say whose marks you are listening to, do each wish at the marked places, tell the chat how it went with `answer-mark`, and call `wait-for-mark` again until the user stops you.

Changes to colours, sizes, layout and markup go in the project's files. If the site doesn't run from this project, say so before you start. For a style change, say where else on the site it applies.

If the tool isn't there, marking isn't allowed on this site. Tell the user: set `Umbraco:Mcp:Marking:Enabled` to `true` on a site that isn't live, get connected, and restart the AI tool.
