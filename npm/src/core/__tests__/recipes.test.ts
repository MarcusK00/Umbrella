import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { recipes } from "../recipe-book.js";
import { availableRecipes, registerRecipeTool } from "../recipes.js";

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
    expect(list.content).toEqual([{ type: "text", text: expect.stringContaining("handle-a-mark") }]);
    expect(JSON.stringify(list.content)).not.toContain("form-on-a-page");
    const recipe = await client.callTool({ name: "get-recipe", arguments: { name: "handle-a-mark" } });
    expect(JSON.stringify(recipe.content)).toContain("owner document key");
    const unavailable = await client.callTool({ name: "get-recipe", arguments: { name: "form-on-a-page" } });
    expect(unavailable.isError).toBe(true);
    expect(JSON.stringify(unavailable.content)).not.toContain("forms--create-simple-form");
  } finally {
    await client.close();
    await server.close();
  }
});

it("has eleven distinct recipes with at least one tool prerequisite each", () => {
  expect(new Set(recipes.map(({ id }) => id)).size).toBe(11);
  expect(availableRecipes(new Map())).toEqual([]);
});
