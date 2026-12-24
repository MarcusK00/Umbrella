import { describe, expect, it } from "@jest/globals";
import { MARKING_TOOL_NAMES, registerMarkingTools, type MarkRequest } from "../marking.js";

type Result = { content: Array<{ type: string; text?: string }>; isError?: boolean };
type Answer = { status: number; data: unknown };

const DETAIL = "This code doesn't work.";
const person = (name: string) => ({ key: `key-${name}`, name });
const markFrom = (name: string): Answer => ({
  status: 200,
  data: { from: person(name), mark: { id: "1", wish: `${name}'s wish`, places: [], replyTo: null, pictures: [] }, houseRules: "", sectionNotes: {} },
});
const connect = (name: string, connected: boolean, extraRights: string[] = []): Answer => ({
  status: 200,
  data: { connected, person: person(name), extraRights },
});

/** The registered tools, on a site that gives these answers in order. */
function setup(...answers: Answer[]) {
  const calls: unknown[][] = [];
  const request: MarkRequest = async (...call) => {
    calls.push(call);
    const next = answers.shift();
    if (!next) throw new Error("No answer left.");
    return next;
  };
  const handlers = new Map<string, (args: unknown, extra: unknown) => Promise<Result>>();
  registerMarkingTools(
    {
      registerTool: ((name: string, _config: unknown, handler: never) => handlers.set(name, handler)) as never,
      registerPrompt: (() => undefined) as never,
    },
    { request, pictures: { save: () => "", clear: () => undefined } as never, now: () => 0, sleep: async () => undefined },
  );
  const run = async (name: string, args: unknown = {}) => {
    const result = await handlers.get(name)!(args, {});
    return { isError: result.isError === true, text: result.content.map((c) => c.text ?? "").join("\n") };
  };
  return { calls, handlers, answer: (next: Answer) => answers.push(next), connect: (args: unknown) => run("connect-point-and-ask", args), wait: () => run("wait-for-mark") };
}

describe("connect-point-and-ask", () => {
  it("is one of the marking tools", () => {
    expect([...setup().handlers.keys()].sort()).toEqual([...MARKING_TOOL_NAMES].sort());
  });

  it("asks first", async () => {
    const tools = setup(connect("Anna", false));
    const { text, isError } = await tools.connect({ code: "K7M-42Q" });

    expect(tools.calls).toEqual([["POST", "/connect", { code: "K7M-42Q", confirm: false }]]);
    expect(isError).toBe(false);
    expect(text).toContain("Anna");
    expect(text).toContain("Nothing is connected yet");
    expect(text).toContain("confirm: true");
  });

  it("names what the connection may do beyond the person", async () => {
    const { text } = await setup(connect("Anna", false, ["Settings section", "Publish"])).connect({ code: "K7M-42Q" });

    expect(text).toContain("Settings section, Publish");
  });

  it("connects after confirm", async () => {
    const tools = setup(connect("Anna", true));
    const { text, isError } = await tools.connect({ code: "K7M-42Q", confirm: true });

    expect(tools.calls).toEqual([["POST", "/connect", { code: "K7M-42Q", confirm: true }]]);
    expect(isError).toBe(false);
    expect(text).toContain("Connected to Anna");
    expect(text).toContain("wait-for-mark");
  });

  it.each([404, 409, 429])("passes on the site's words for HTTP %i", async (status) => {
    expect(await setup({ status, data: { detail: DETAIL } }).connect({ code: "nope" })).toEqual({ isError: true, text: DETAIL });
  });

  it("explains an add-on that doesn't know the endpoint", async () => {
    const { text, isError } = await setup({ status: 404, data: undefined }).connect({ code: "K7M-42Q" });

    expect(isError).toBe(true);
    expect(text).toContain("Update the Umbraco.Community.Umbrella package");
  });

  it("listens to the new person after connecting", async () => {
    const tools = setup(markFrom("Bo"), connect("Anna", true), markFrom("Anna"));

    expect((await tools.wait()).text).toContain("Bo's wish");
    await tools.connect({ code: "K7M-42Q", confirm: true });
    expect(await tools.wait()).toMatchObject({ isError: false, text: expect.stringContaining("Anna's wish") });
  });

  it("listens to the new person when the site connected but its answer got lost", async () => {
    const tools = setup(markFrom("Bo"));
    await tools.wait();

    const { text, isError } = await tools.connect({ code: "K7M-42Q", confirm: true });
    expect(isError).toBe(true);
    expect(text).toContain("Call wait-for-mark");
    tools.answer(markFrom("Anna"));
    expect((await tools.wait()).text).toContain("Anna's wish");
  });

  it("still refuses somebody new when the code was only looked up", async () => {
    const tools = setup(markFrom("Bo"), connect("Anna", false), markFrom("Anna"));

    await tools.wait();
    await tools.connect({ code: "K7M-42Q" });
    expect((await tools.wait()).isError).toBe(true);
  });
});
