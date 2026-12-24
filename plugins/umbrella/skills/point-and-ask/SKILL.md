---
name: point-and-ask
description: Listen for places the user points at on their Umbraco site and make the changes they ask for. Use when the user runs /umbrella:point-and-ask or asks to start Point & ask.
---

# Point & ask

Call `wait-for-request` and follow its description: say whose requests you are listening to, do each request at the places it names, tell the chat how it went with `answer-request`, and call `wait-for-request` again until the user stops you.

Changes to colours, sizes, layout and markup go in the project's files if this is the site's project, and otherwise through the template, partial view, stylesheet and script tools. They are live at once: say so. For a style change, say where else on the site it applies.

If the tool isn't there, Point & ask isn't allowed on this site. Tell the user: use a site that isn't live, remove `Umbraco:Mcp:PointAndAsk:Enabled` if it is set to `false`, get connected, and restart the AI tool.
