import { jest } from "@jest/globals";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { RecipeServer } from "../recipe-server.js";
import { registerRecipeTool } from "../recipes.js";

const text = (value: string) => ({ type: "text" as const, text: value });

async function withAsker(
  server: RecipeServer,
  run: (client: Client) => Promise<void>,
  poll = () => ({ content: [text("Request 1")] }),
) {
  server.registerTool("wait-for-request", { inputSchema: {} }, poll);
  const [left, right] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: "test", version: "0" });
  await server.connect(right);
  await client.connect(left);
  try {
    await run(client);
  } finally {
    await client.close();
    await server.close();
  }
}

const wait = (client: Client) => client.callTool({ name: "wait-for-request", arguments: {} });

it("starts the scoped reads before polling and prepends guidance once without any recipe call", async () => {
  const calls: string[] = [];
  const server = new RecipeServer({ name: "test", version: "0" });
  server.preparePointAndAsk = registerRecipeTool(server, new Map([
    ["cms--get-document-by-id", "cms"], ["cms--get-language", "cms"],
  ]), new Map([["cms--get-language", () => {
    calls.push("languages");
    return { structuredContent: { items: [{ isoCode: "da-DK" }] } };
  }]]));
  await withAsker(server, async (client) => {
    await client.listTools();
    expect(calls).toEqual([]);
    const first = await wait(client);
    expect(JSON.stringify(first.content)).toMatch(/da-DK.*Handle a Point & ask request.*Request 1/);
    expect(JSON.stringify(first.content)).not.toContain("form-on-a-page");
    expect((await wait(client)).content).toEqual([text("Request 1")]);
    expect(calls).toEqual(["languages", "poll", "poll"]);
  }, () => {
    calls.push("poll");
    return { content: [text("Request 1")] };
  });
});

it("retains preparation across a failed wait and shares it between simultaneous retries", async () => {
  const server = new RecipeServer({ name: "test", version: "0" });
  const prepare = jest.fn(async () => [text("Sample")]);
  server.preparePointAndAsk = prepare;
  let polls = 0;
  await withAsker(server, async (client) => {
    expect((await wait(client)).content).toEqual([text("Unavailable")]);
    const results = await Promise.all([wait(client), wait(client)]);
    expect(results.map((result) => result.content)).toEqual(expect.arrayContaining([
      [text("Sample"), text("Request")], [text("Request")],
    ]));
    expect(prepare).toHaveBeenCalledTimes(1);
  }, () => ++polls === 1 ? { isError: true, content: [text("Unavailable")] } : { content: [text("Request")] });
});

it("delivers the request when preparation fails, times out or is unavailable", async () => {
  for (const prepare of [undefined, async () => { throw Error("failed"); }, () => new Promise<never>(() => {})]) {
    const server = new RecipeServer({ name: "test", version: "0" });
    server.preparePointAndAsk = prepare;
    await withAsker(server, async (client) => {
      expect((await wait(client)).content).toEqual([text("Request 1")]);
    });
  }
});
