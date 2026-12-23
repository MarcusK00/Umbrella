import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { recipes } from "./recipe-book.js";

export const RECIPE_TOOL_NAME = "get-recipe";
export const RECIPE_INSTRUCTIONS = "Use get-recipe before building across tools or handling a visual mark.";

export function availableRecipes(registered: ReadonlyMap<string, string>) {
  return recipes.filter(({ instructions }) =>
    (instructions.match(/\b(?:cms|forms|automate|engage)--[a-z][a-z0-9-]*/g) ?? [])
      .every((name) => registered.has(name)),
  );
}

export function registerRecipeTool(server: McpServer, registered: ReadonlyMap<string, string>): void {
  const available = availableRecipes(registered);
  const index = available.map(({ id, title, when }) => `${id} — ${title}. ${when}.`).join("\n");
  server.registerTool(RECIPE_TOOL_NAME, {
    description: "Read a built-in Umbraco recipe before a multi-step task. Omit name for the available recipes. " +
      "Use the tools and permissions you have for this session.",
    inputSchema: { name: z.string().optional().describe("Recipe ID from the index") },
    annotations: { readOnlyHint: true },
  }, async ({ name }) => {
    const recipe = available.find(({ id }) => id === name);
    const list = index || "No recipes match the tools available in this session.";
    const text = recipe
      ? `# ${recipe.title}\n\n${recipe.instructions}\n\nCheck your tool schemas and permissions before acting.\n`
      : name === undefined ? list : `Recipe unavailable. Available recipes:\n${list}`;
    return { content: [{ type: "text", text }], ...(name !== undefined && !recipe ? { isError: true } : {}) };
  });
}
