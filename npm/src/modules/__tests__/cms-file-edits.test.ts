import { jest } from "@jest/globals";
import { z, type ZodRawShape } from "zod";
import type { ToolHandler } from "../../core/tool-patches.js";
import { applyEdits, fileEditPatches } from "../cms-file-edits.js";

const edit = (find: string, replace: string) => ({ find, replace });

describe("applyEdits", () => {
  it("applies edits in order, each on the result of the one before", () => {
    expect(applyEdits("a b", [edit("a", "c"), edit("c b", "d")])).toEqual({ content: "d" });
  });

  it("puts replacement text in literally", () => {
    expect(applyEdits("x", [edit("x", "$& $1")])).toEqual({ content: "$& $1" });
  });

  it("keeps Windows line endings", () => {
    expect(applyEdits("a\r\nb\r\nc", [edit("a\nb", "a\nx\nb")])).toEqual({ content: "a\r\nx\r\nb\r\nc" });
  });

  it("leaves a file with mixed line endings alone apart from the edit", () => {
    expect(applyEdits("a\r\nb\nc", [edit("b\nc", "d")])).toEqual({ content: "a\r\nd" });
  });

  it("says which edit isn't found", () => {
    expect(applyEdits("a", [edit("a", "b"), edit("zz", "")])).toEqual({
      problem: "Edit 2: the text to find is not in the file. Nothing was saved. Read the file again and copy the text exactly.",
    });
  });

  it("refuses text that is there more than once", () => {
    expect(applyEdits("a a a", [edit("a", "b")])).toEqual({
      problem: "Edit 1: the text to find is in the file 3 times. Nothing was saved. Add more of the text around it.",
    });
  });

  it("counts places that overlap, as either could be meant", () => {
    expect(applyEdits("</div></div></div>", [edit("</div></div>", "")])).toEqual({
      problem: "Edit 1: the text to find is in the file 2 times. Nothing was saved. Add more of the text around it.",
    });
  });
});

const content = z.string().describe("[raw]");
const path = z.string();
const saved = { id: "1", name: "Home", alias: "home", path: "/a", content: "<h1>Old</h1>\n<p>Old text</p>" };
const edits = [edit("Old text", "New text")];
const edited = "<h1>Old</h1>\n<p>New text</p>";

type ToolName = keyof typeof fileEditPatches;
const tools: Array<{ name: ToolName; read: string; key: Record<string, string>; shape: ZodRawShape; full: Record<string, unknown>; sent: Record<string, unknown> }> = [
  {
    name: "update-template", read: "getTemplateById", key: { id: "1" },
    shape: { id: z.string(), data: z.object({ name: z.string(), alias: z.string(), content: z.string().nullish() }) },
    full: { data: { name: "Home", alias: "home", content: "x" } },
    sent: { id: "1", data: { name: "Home", alias: "home", content: edited } },
  },
  {
    name: "update-partial-view", read: "getPartialViewByPath", key: { path: "/a" },
    shape: { path, data: z.object({ content: z.string() }) }, full: { data: { content: "x" } }, sent: { path: "/a", data: { content: edited } },
  },
  {
    name: "update-script", read: "getScriptByPath", key: { path: "/a" },
    shape: { path, data: z.object({ content: z.string() }) }, full: { data: { content: "x" } }, sent: { path: "/a", data: { content: edited } },
  },
  {
    name: "update-stylesheet", read: "getStylesheetByPath", key: { path: "/a" },
    shape: { path, content }, full: { content: "x" }, sent: { path: "/a", content: edited },
  },
];

describe.each(tools)("$name", ({ name, read, key, shape, full, sent }) => {
  const patch = fileEditPatches[name];
  const schema = z.object(patch.inputSchema!(shape));

  function setup(answer: unknown = { status: 200, data: saved }) {
    const get = jest.fn(async (..._args: unknown[]) => answer);
    const original = jest.fn(async (..._args: unknown[]) => ({ content: [], saved: true }));
    const handler = patch.handler!(original as unknown as ToolHandler, { createApiClient: () => ({ [read]: get }), inputKeys: Object.keys(shape) });
    const run = async (args: Record<string, unknown>) => (await handler(args, "extra")) as { isError?: boolean; saved?: boolean };
    return { get, original, run };
  }

  it("saves the whole file with the edits in it", async () => {
    const { get, original, run } = setup();
    const result = await run({ ...key, edits });
    expect(get).toHaveBeenCalledTimes(1);
    expect(get.mock.calls[0][0]).toBe(Object.values(key)[0]);
    expect(original.mock.calls).toEqual([[sent, "extra"]]);
    expect(result.saved).toBe(true);
  });

  it("passes the whole content on as it is", async () => {
    const { get, original, run } = setup();
    await run({ ...key, ...full });
    expect(get).not.toHaveBeenCalled();
    expect(original.mock.calls).toEqual([[{ ...key, ...full }, "extra"]]);
  });

  it.each([
    ["both", { ...full, edits }, "Send either the whole content or edits, not both."],
    ["neither", {}, "Send edits, or the whole content."],
    ["text that isn't there", { edits: [edit("zz", "")] }, "Edit 1: the text to find is not in the file."],
  ])("saves nothing with %s", async (_case, args, problem) => {
    const { original, run } = setup();
    const result = await run({ ...key, ...args });
    expect(result.isError).toBe(true);
    expect(JSON.stringify(result)).toContain(problem);
    expect(original).not.toHaveBeenCalled();
  });

  it("gives the site's own answer when the file can't be read", async () => {
    const { original, run } = setup({ status: 404, statusText: "Not Found", data: { title: "The file does not exist" } });
    const result = await run({ ...key, edits });
    expect(result.isError).toBe(true);
    expect(JSON.stringify(result)).toContain("The file does not exist");
    expect(original).not.toHaveBeenCalled();
  });

  it("saves nothing when the site can't be reached", async () => {
    const original = jest.fn();
    const down = async () => { throw new Error("connect ECONNREFUSED"); };
    const handler = patch.handler!(original as unknown as ToolHandler, { createApiClient: () => ({ [read]: down }), inputKeys: [] });
    const result = (await handler({ ...key, edits })) as { isError?: boolean };
    expect(result.isError).toBe(true);
    expect(JSON.stringify(result)).toContain("ECONNREFUSED");
    expect(original).not.toHaveBeenCalled();
  });

  it("takes edits without the content, and only usable ones", () => {
    const ok = (args: Record<string, unknown>) => schema.safeParse({ ...key, ...args }).success;
    expect(ok({ edits: [edit("a", "")] })).toBe(true);
    expect(ok(full)).toBe(true);
    expect(ok({ edits: [edit("", "a")] })).toBe(false);
    expect(ok({ edits: [] })).toBe(false);
    expect(ok({ edits: Array.from({ length: 51 }, () => edit("a", "b")) })).toBe(false);
  });

  it("says in the description how to use it, and that a file is live at once", () => {
    expect(patch.description!("Updates it.")).toMatch(/^Updates it\. .*send edits.*changes the site at once/);
  });
});

// An AI can send several calls at once, and the server runs them side by side.
it("keeps both of two edits that are sent at the same time, and goes on after a failed one", async () => {
  let file = "a{color:red}\nb{color:blue}";
  const wait = () => new Promise((done) => setTimeout(done, 5));
  const original = async (args: Record<string, unknown>) => {
    await wait();
    file = args.content as string;
    return { content: [] };
  };
  const getStylesheetByPath = async () => {
    const content = file;
    await wait();
    return { status: 200, data: { content } };
  };
  const patch = fileEditPatches["update-stylesheet"];
  const run = patch.handler!(original as unknown as ToolHandler, { createApiClient: () => ({ getStylesheetByPath }), inputKeys: [] });
  await Promise.all([
    run({ path: "/a.css", edits: [edit("red", "green")] }),
    run({ path: "/a.css", edits: [edit("not there", "")] }),
    run({ path: "/a.css", edits: [edit("blue", "pink")] }),
  ]);
  expect(file).toBe("a{color:green}\nb{color:pink}");
  expect(patch.description!("Updates it.")).toContain("Put all changes to a file in one call");
});

it("keeps a template's name and alias, unless the caller sends new ones", async () => {
  const original = jest.fn(async (..._args: unknown[]) => ({}));
  const handler = fileEditPatches["update-template"].handler!(original as unknown as ToolHandler, {
    createApiClient: () => ({ getTemplateById: async () => ({ status: 200, data: saved }) }), inputKeys: ["id", "data"],
  });
  await handler({ id: "1", data: { name: "Front page", alias: "home" }, edits });
  expect(original.mock.calls[0][0]).toEqual({ id: "1", data: { name: "Front page", alias: "home", content: edited } });
});

it("keeps the mark that lets a stylesheet hold any text", () => {
  const shape = fileEditPatches["update-stylesheet"].inputSchema!({ path, content });
  expect((shape.content as z.ZodType).description).toBe("[raw]");
});

it("reads files with methods the CMS client has", async () => {
  const { UmbracoManagementClient } = await import("@umbraco-cms/mcp-dev/collections");
  const client = UmbracoManagementClient.getClient() as Record<string, unknown>;
  for (const { read } of tools) expect(typeof client[read]).toBe("function");
});
