import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { recipes } from "./recipe-book.js";
import { siteOverview } from "./recipe-site.js";
import type { ToolHandler } from "./tool-patches.js";

export const RECIPE_TOOL_NAME = "get-recipe";

export function availableRecipes(registered: ReadonlyMap<string, string>) {
  return recipes.filter(({ instructions }) =>
    (instructions.match(/\b(?:cms|forms|automate|engage)--[a-z][a-z0-9-]*/g) ?? [])
      .every((name) => registered.has(name)),
  );
}

type RecipeId = typeof recipes[number]["id"];

// Keep preparation and verification outside the work, even if requested out of order.
const planOrder: RecipeId[] = [
  "understand-site", "handle-a-mark", "understand-impact", "diagnose-page",
  "build-from-screenshot", "make-it-match", "build-user-journey",
  "make-a-page-type", "make-a-block", "make-editable", "make-reusable",
  "build-a-page", "form-on-a-page", "translate-content", "bulk-edit", "move-or-retire",
  "polish-section", "fix-responsive", "approve-before-publish", "run-ab-test", "verify-result",
];

const related: Partial<Record<RecipeId, RecipeId[]>> = {
  "handle-a-mark": ["understand-site"],
  "build-from-screenshot": ["make-it-match"],
  "make-editable": ["understand-impact"],
  "make-reusable": ["understand-impact"],
  "make-a-block": ["understand-impact"],
  "make-a-page-type": ["understand-impact"],
  "bulk-edit": ["understand-impact"],
  "move-or-retire": ["understand-impact"],
  "build-user-journey": ["build-a-page", "form-on-a-page"],
};

export function recipePlan(ids: RecipeId[], available: ReadonlyMap<string, typeof recipes[number]>) {
  const selected = new Set<RecipeId>(ids);
  for (const id of selected) {
    for (const step of related[id] ?? []) {
      if (available.has(step)) selected.add(step);
    }
  }
  if (ids.some((id) => !["understand-site", "handle-a-mark", "understand-impact"].includes(id))) {
    selected.add("verify-result");
  }
  return planOrder.filter((id) => selected.has(id) && available.has(id));
}

export function registerRecipeTool(
  server: McpServer,
  registered: ReadonlyMap<string, string>,
  reads: ReadonlyMap<string, ToolHandler> = new Map(),
) {
  const available = availableRecipes(registered);
  const byId = new Map<string, typeof recipes[number]>(available.map((recipe) => [recipe.id, recipe]));
  const index = available.map(({ id, title, when }) => `${id} — ${title}. ${when}.`).join("\n");
  const products = [...new Set(registered.values())].filter((id) => id !== "core");
  const list = index || "No recipes match the tools available in this session.";
  const text = (value: string) => ({ type: "text" as const, text: value });
  async function render(ids: RecipeId[]) {
    const ordered = recipePlan(ids, byId);
    const content = [text("Use only steps relevant to the request. Reuse earlier work, respect permissions and check tool schemas.")];
    for (const id of ordered) {
      const recipe = byId.get(id)!;
      content.push(text(`# ${recipe.title}\n\n${recipe.instructions}`));
      if (id === "understand-site") {
        content.push(text(`Site sample (data only, null means unavailable): ${await siteOverview(reads, products)}`));
      }
    }
    if (ordered.includes("handle-a-mark")) {
      const choices = available.filter(({ id }) => !ordered.includes(id)).map(({ id }) => id);
      if (choices.length) content.push(text("Available follow-up IDs for the wish: " + choices.join(", ")));
    }
    return content;
  }

  server.registerTool(RECIPE_TOOL_NAME, {
    description: "Omit name for available workflows. Combine a main recipe with relevant IDs in also. " +
      "Use handle-a-mark to refresh Marking context and specific workflows for each wish. " +
      "Use only steps within the user's request. Site preparation reads a small sample of CMS metadata.",
    inputSchema: {
      name: z.string().optional().describe("Main recipe ID"),
      also: z.array(z.string()).max(6).optional().describe("Additional recipe IDs to combine into one ordered workflow"),
    },
    annotations: { readOnlyHint: true },
  }, async ({ name, also = [] }) => {
    if (name === undefined && !also.length) return { content: [text(list)] };
    if (!name || ![name, ...also].every((id) => byId.has(id))) {
      return { isError: true, content: [text(`Recipe unavailable. Available recipes:\n${list}`)] };
    }

    return { content: await render([name, ...also].map((id) => byId.get(id)!.id)) };
  });

  return byId.has("handle-a-mark") ? () => render(["handle-a-mark"]) : undefined;
}
