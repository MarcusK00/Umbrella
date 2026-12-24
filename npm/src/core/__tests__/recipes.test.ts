import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { recipes } from "../recipe-book.js";
import { siteOverview } from "../recipe-site.js";
import { availableRecipes, recipePlan, registerRecipeTool } from "../recipes.js";

it("returns only recipes whose referenced tools are registered, including for direct lookups", async () => {
  const registered = new Map([
    ["cms--get-document-by-id", "cms"],
  ]);
  const server = new McpServer({ name: "test", version: "0" });
  registerRecipeTool(server, registered);
  const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: "test", version: "0" });
  await server.connect(serverTransport);
  await client.connect(clientTransport);
  try {
    expect((await client.listTools()).tools[0].annotations?.readOnlyHint).toBe(true);
    const list = await client.callTool({ name: "get-recipe" });
    expect(list.content).toEqual([{ type: "text", text: expect.stringContaining("handle-a-request") }]);
    expect(JSON.stringify(list.content)).not.toContain("form-on-a-page");
    const recipe = await client.callTool({ name: "get-recipe", arguments: { name: "handle-a-request" } });
    expect(JSON.stringify(recipe.content)).toContain("owner document key");
    const unavailable = await client.callTool({ name: "get-recipe", arguments: { name: "form-on-a-page" } });
    expect(unavailable.isError).toBe(true);
    const mixed = await client.callTool({
      name: "get-recipe", arguments: { name: "handle-a-request", also: ["form-on-a-page"] },
    });
    expect(mixed.isError).toBe(true);
    expect(JSON.stringify(mixed.content)).not.toContain("forms--create-simple-form");
    expect(JSON.stringify(unavailable.content)).not.toContain("forms--create-simple-form");
  } finally {
    await client.close();
    await server.close();
  }
});

it("has 5 distinct recipes with at least one tool prerequisite each", () => {
  expect(new Set(recipes.map(({ id }) => id)).size).toBe(5);
  expect(availableRecipes(new Map())).toEqual([]);
  const byId = new Map(recipes.map((recipe) => [recipe.id, recipe]));
  for (const recipe of recipes) expect(recipePlan([recipe.id], byId)).toContain(recipe.id);
});

it("puts a form on a page without blocks the short way, with the same tools as before", () => {
  const tools = ["forms--create-simple-form", "cms--create-document-block"];
  const offered = availableRecipes(new Map(tools.map((name) => [name, ""])));
  expect(offered.map(({ id }) => id)).toEqual(["form-on-a-page"]);
  const text = offered[0].instructions;
  const short = text.indexOf("If the page has no block list or block grid");
  expect(short).toBeGreaterThan(0);
  expect(text.indexOf("If the page has no form block")).toBeGreaterThan(short);
});

it("tells the AI who sees a draft, and doesn't send it looking for source files", () => {
  const text = recipes.find(({ id }) => id === "handle-a-request")!.instructions;
  expect(text).toContain("The person sees a saved draft on the page; you can't, so read the item back to check it.");
  expect(text).not.toContain("source access");
});

it("orders combined work, adds the related steps and drops duplicates", () => {
  const available = new Map(recipes.map((recipe) => [recipe.id, recipe]));
  expect(recipePlan(["approve-before-publish", "form-on-a-page", "handle-a-request", "form-on-a-page"], available))
    .toEqual(["understand-site", "handle-a-request", "form-on-a-page", "approve-before-publish"]);
  available.delete("understand-site");
  expect(recipePlan(["handle-a-request"], available)).toEqual(["handle-a-request"]);
});

it("prepares Umbrella AI on demand with permitted metadata only", async () => {
  const calls: string[] = [];
  const id = "b871f83c-2395-4894-be0f-5422c1a71e48";
  const root = { id, documentType: { id }, isTrashed: false };
  const handlers = new Map<string, () => unknown>([
    ["cms--get-document-root", () => {
      calls.push("roots");
      return { structuredContent: { items: [{ ...root, noAccess: true }, { ...root, noAccess: false }] } };
    }],
    ["cms--get-document-by-id", () => {
      calls.push("page");
      return { structuredContent: { values: [
        { alias: "title", editorAlias: "Umbraco.TextBox", value: "private text" },
        { alias: "rows", editorAlias: "Umbraco.BlockList", value: { contentData: [{ contentTypeKey: id }] } },
      ] } };
    }],
    ["cms--get-document-types-by-id-array", () => {
      calls.push("types");
      return { structuredContent: { items: [{ id, name: "Quote", description: "private text" }] } };
    }],
  ] as const);
  const registered = new Map([...handlers.keys()].map((key) => [key, "cms"]));
  const server = new McpServer({ name: "test", version: "0" });
  registerRecipeTool(server, registered, handlers);
  const [left, right] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: "test", version: "0" });
  await server.connect(right);
  await client.connect(left);
  try {
    await client.callTool({ name: "get-recipe" });
    expect(calls).toEqual([]);
    const result = await client.callTool({ name: "get-recipe", arguments: { name: "handle-a-request", also: ["understand-site"] } });
    expect(calls).toEqual(["roots", "page", "types"]);
    const content = JSON.stringify(result.content);
    expect(content.indexOf("Understand this site")).toBeLessThan(content.indexOf("Handle an Umbrella AI request"));
    expect(content).toContain("Quote");
    expect(content).toContain("Umbraco.BlockList");
    expect(content).not.toContain("private text");
    expect(content).not.toContain("form-on-a-page");
  } finally {
    await client.close();
    await server.close();
  }
});

it("degrades gracefully on inaccessible roots and failing language reads", async () => {
  const id = "b871f83c-2395-4894-be0f-5422c1a71e48";
  const overview = await siteOverview(new Map([
    ["cms--get-document-root", () => ({ structuredContent: { items: [
      { id, documentType: { id }, noAccess: true, isTrashed: false },
    ] } })],
    ["cms--get-language", () => { throw new Error("private error"); }],
  ]), ["cms"]);
  expect(JSON.parse(overview)).toEqual({ products: ["cms"], roots: [], languages: null, example: null });
});
