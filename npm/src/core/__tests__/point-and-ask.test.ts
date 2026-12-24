import { describe, expect, it } from "@jest/globals";
import { POINT_AND_ASK_TOOL_NAMES, registerPointAndAskTools, type AskRequest } from "../point-and-ask.js";

type Result = { content: Array<{ type: string; text?: string }>; isError?: boolean };
type Answer = { status: number; data: unknown };

const DETAIL = "This code doesn't work.";
const person = (name: string) => ({ key: `key-${name}`, name });
const askFrom = (name: string): Answer => ({
  status: 200,
  data: { from: person(name), ask: { id: "1", text: `${name}'s request`, places: [], replyTo: null, pictures: [] }, houseRules: "", sectionNotes: {} },
});
const connect = (name: string, connected: boolean, extraRights: string[] = []): Answer => ({
  status: 200,
  data: { connected, person: person(name), extraRights },
});

/** The registered tools, on a site that gives these answers in order. */
function setup(...answers: Answer[]) {
  return setupAt("https://site.test", answers);
}

function setupAt(siteUrl: string, answers: Answer[], saved: string | null = "") {
  const calls: unknown[][] = [];
  const request: AskRequest = async (...call) => {
    calls.push(call);
    const next = answers.shift();
    if (!next) throw new Error("No answer left.");
    return next;
  };
  const handlers = new Map<string, (args: unknown, extra: unknown) => Promise<Result>>();
  const descriptions = new Map<string, string>();
  registerPointAndAskTools(
    {
      registerTool: ((name: string, config: { description: string }, handler: never) => {
        handlers.set(name, handler);
        descriptions.set(name, config.description);
      }) as never,
      registerPrompt: (() => undefined) as never,
    },
    { request, siteUrl, pictures: { save: () => saved }, now: () => 0, sleep: async () => undefined },
  );
  const run = async (name: string, args: unknown = {}) => {
    const result = await handlers.get(name)!(args, {});
    return { isError: result.isError === true, text: result.content.map((c) => c.text ?? "").join("\n") };
  };
  return { calls, handlers, descriptions, answer: (next: Answer) => answers.push(next), connect: (args: unknown) => run("connect-point-and-ask", args), wait: () => run("wait-for-request") };
}

describe("connect-point-and-ask", () => {
  it("is one of the Point & ask tools", () => {
    expect([...setup().handlers.keys()].sort()).toEqual([...POINT_AND_ASK_TOOL_NAMES].sort());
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
    expect(text).toContain("wait-for-request");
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
    const tools = setup(askFrom("Bo"), connect("Anna", true), askFrom("Anna"));

    expect((await tools.wait()).text).toContain("Bo's request");
    await tools.connect({ code: "K7M-42Q", confirm: true });
    expect(await tools.wait()).toMatchObject({ isError: false, text: expect.stringContaining("Anna's request") });
  });

  it("listens to the new person when the site connected but its answer got lost", async () => {
    const tools = setup(askFrom("Bo"));
    await tools.wait();

    const { text, isError } = await tools.connect({ code: "K7M-42Q", confirm: true });
    expect(isError).toBe(true);
    expect(text).toContain("Call wait-for-request");
    tools.answer(askFrom("Anna"));
    expect((await tools.wait()).text).toContain("Anna's request");
  });

  it("still refuses somebody new when the code was only looked up", async () => {
    const tools = setup(askFrom("Bo"), connect("Anna", false), askFrom("Anna"));

    await tools.wait();
    await tools.connect({ code: "K7M-42Q" });
    expect((await tools.wait()).isError).toBe(true);
  });
});

describe("wait-for-request", () => {
  it.each(["https://site.test", "https://site.test/"])("says where the site is (%s)", async (siteUrl) => {
    const { text } = await setupAt(siteUrl, [askFrom("Anna")]).wait();
    expect(text).toContain("The site is at https://site.test. Page addresses below are paths on it.");
  });

  it.each([["/tmp/x.png", "Picture, also saved at /tmp/x.png:"], [null, "Picture:"]])("gives the AI a picture (saved at %s)", async (saved, line) => {
    const ask = askFrom("Anna");
    (ask.data as { ask: { pictures: unknown[] } }).ask.pictures = [{ id: "p" }];
    const { text } = await setupAt("https://site.test", [ask, { status: 200, data: { contentType: "image/png", data: "QUJD" } }], saved).wait();
    expect(text).toContain(line);
    expect(text).not.toContain("couldn't be read");
  });

  it("says where files are changed, and that they are live at once", () => {
    const text = setup().descriptions.get("wait-for-request")!;
    expect(text).toContain("with edits for a small change");
    expect(text).toContain("live at once");
    expect(text).toContain("Don't search the disk");
    expect(text).not.toContain("if you don't, answer \"failed\"");
  });
});
