import { CAPTURE_RAW_HTTP_RESPONSE, UmbracoManagementClient, setCustomTransport, type CustomTransport } from "@umbraco-cms/mcp-server-sdk";
import { POINT_AND_ASK_PATH, defaultAskRequest } from "../point-and-ask.js";
import { CLIENT_HEADER, SESSION_HEADER, TOOL_HEADER, cleanClientName, withSessionHeaders } from "../session-headers.js";
import { bindTool } from "../tool-context.js";

const SESSION = "11111111-2222-3333-4444-555555555555";

type Config = Parameters<CustomTransport>[0];
type Options = Parameters<CustomTransport>[1];

function recorder() {
  const calls: Array<{ config: Config; options: Options }> = [];
  const send = (async (config: Config, options?: Options) => {
    calls.push({ config, options });
    return "sent";
  }) as CustomTransport;
  return { calls, send };
}

describe("cleanClientName", () => {
  it("keeps printable ASCII only", () => {
    expect(cleanClientName("Clåude\r\nCode")).toBe("CludeCode");
    expect(cleanClientName("  Header check 🚀")).toBe("Header check");
  });

  it("gives undefined when nothing is left", () => {
    expect(cleanClientName("🚀🤖")).toBeUndefined();
    expect(cleanClientName("   ")).toBeUndefined();
    expect(cleanClientName("")).toBeUndefined();
    expect(cleanClientName(undefined)).toBeUndefined();
  });

  it("cuts to 50 characters, without a space at the end", () => {
    expect(cleanClientName("a".repeat(80))).toBe("a".repeat(50));
    expect(cleanClientName(`${"a".repeat(49)} b`)).toBe("a".repeat(49));
  });
});

describe("withSessionHeaders", () => {
  it("adds the session id and the client name", async () => {
    const { calls, send } = recorder();
    const transport = withSessionHeaders(send, SESSION, () => "Claude Code");

    await expect(transport({ url: "/x", method: "GET" })).resolves.toBe("sent");

    expect(calls[0].config).toEqual({
      url: "/x",
      method: "GET",
      headers: { [SESSION_HEADER]: SESSION, [CLIENT_HEADER]: "Claude Code" },
    });
    expect(calls[0].options).toBeUndefined();
  });

  it("keeps the caller's headers and options, and changes none of the caller's objects", async () => {
    const { calls, send } = recorder();
    const config = { url: "/x", method: "POST", data: { a: 1 }, params: { b: 2 }, headers: { "X-Config": "c" } };
    const options = { headers: { "Content-Type": "multipart/form-data" }, returnFullResponse: true };

    await withSessionHeaders(send, SESSION, () => undefined)(config, options);

    expect(calls[0].config).toEqual({ ...config, headers: { "X-Config": "c", [SESSION_HEADER]: SESSION } });
    expect(calls[0].options).toBe(options);
    expect(config.headers).toEqual({ "X-Config": "c" });
    expect(options.headers).toEqual({ "Content-Type": "multipart/form-data" });
  });

  it("leaves the client header out until the name is known", async () => {
    const { calls, send } = recorder();
    let name: string | undefined;
    const transport = withSessionHeaders(send, SESSION, () => name);

    await transport({ url: "/x", method: "GET" });
    name = "Claude\nCode";
    await transport({ url: "/x", method: "GET" });

    expect(calls[0].config.headers).toEqual({ [SESSION_HEADER]: SESSION });
    expect(calls[1].config.headers).toEqual({ [SESSION_HEADER]: SESSION, [CLIENT_HEADER]: "ClaudeCode" });
  });

  it("never sends a caller's own header next to ours in another spelling", async () => {
    const { calls, send } = recorder();
    const config = { url: "/x", method: "GET", headers: { "x-umbrella-session": "theirs", "X-Config": "c" } };
    const options = { headers: { "X-UMBRELLA-CLIENT": "theirs", "X-Option": "o" }, returnFullResponse: true };

    await withSessionHeaders(send, SESSION, () => "Ours")(config, options);

    expect(calls[0].config.headers).toEqual({ "X-Config": "c", [SESSION_HEADER]: SESSION, [CLIENT_HEADER]: "Ours" });
    expect(calls[0].options).toEqual({ headers: { "X-Option": "o" }, returnFullResponse: true });
    expect(options.headers).toEqual({ "X-UMBRELLA-CLIENT": "theirs", "X-Option": "o" });
  });
});

describe("the tool header", () => {
  it("names the tool a request is made for, also after an await", async () => {
    const { calls, send } = recorder();
    const transport = withSessionHeaders(send, SESSION, () => undefined);
    const call = (name: string) => bindTool(name, async () => {
      await new Promise((done) => setTimeout(done, name === "forms--create-form" ? 10 : 1));
      await transport({ url: `/${name}`, method: "POST" });
    });

    await Promise.all([call("forms--create-form")(), call("engage--post-persona")()]);

    expect(calls.map(({ config }) => [config.url, config.headers?.[TOOL_HEADER]]).sort()).toEqual([
      ["/engage--post-persona", "engage--post-persona"],
      ["/forms--create-form", "forms--create-form"],
    ]);
  });

  it("is left out of a request made outside a tool, and a caller can't set it", async () => {
    const { calls, send } = recorder();

    await withSessionHeaders(send, SESSION, () => undefined)({ url: "/x", method: "POST", headers: { "x-umbrella-tool": "theirs" } });

    expect(calls[0].config.headers).toEqual({ [SESSION_HEADER]: SESSION });
  });
});

it("keeps request polling, CMS work and the answer in one client session", async () => {
  const { calls, send } = recorder();
  setCustomTransport(withSessionHeaders(send, SESSION, () => "Editor"));
  try {
    await defaultAskRequest("GET", "/requests/next");
    await UmbracoManagementClient({ url: "/umbraco/management/api/v1/document/123", method: "GET" });
    await defaultAskRequest("POST", "/requests/abc/answer", { status: "done", message: "Updated" });
  } finally {
    setCustomTransport(null);
  }

  expect(calls.map(({ config }) => config.url)).toEqual([
    `${POINT_AND_ASK_PATH}/requests/next`,
    "/umbraco/management/api/v1/document/123",
    `${POINT_AND_ASK_PATH}/requests/abc/answer`,
  ]);
  for (const { config } of calls) {
    expect(config.headers).toMatchObject({ [SESSION_HEADER]: SESSION, [CLIENT_HEADER]: "Editor" });
  }
  expect(calls[2].config.headers).toMatchObject({ "Content-Type": "application/json" });
  expect(calls[2].options).toEqual(CAPTURE_RAW_HTTP_RESPONSE);
});
