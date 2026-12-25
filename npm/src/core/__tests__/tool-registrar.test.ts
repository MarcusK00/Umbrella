import { z } from "zod";
import {
  configureDryRunMode,
  createCollectionConfigLoader,
  getApiClient,
  withDryRun,
  type CollectionConfiguration,
} from "@umbraco-cms/mcp-server-sdk";
import { installClientContext } from "../client-context.js";
import type { LoadedModule, McpProductModule } from "../module-contract.js";
import { currentTool } from "../tool-context.js";
import { DuplicateToolNameError, offeredToolNames, registerModuleTools, type RegistrationContext } from "../tool-registrar.js";

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

const tool = (name: string, extra: Record<string, unknown> = {}) => ({
  name,
  description: `${name} tool`,
  slices: ["read"],
  annotations: { readOnlyHint: true },
  handler: async () => {
    await sleep(name.includes("slow") ? 20 : 1);
    return { content: [{ type: "text", text: String(getApiClient()) }] };
  },
  ...extra,
});

const loaded = (client: string, tools: ReturnType<typeof tool>[]): LoadedModule => ({
  collections: [{ metadata: { name: "things", displayName: "Things", description: "" }, tools: () => tools as never }],
  allModes: [],
  allModeNames: [],
  allSliceNames: ["read", "create"],
  createApiClient: () => client,
});

const mod = (id: string): McpProductModule => ({
  id, displayName: id, toolPrefix: `${id}--`, packageName: `@x/${id}`, expectedMajor: "17", description: `${id} description`, useWhen: [`${id} requests`],
  load: async () => { throw new Error("unused"); },
});

const noFilter = (l: LoadedModule): CollectionConfiguration =>
  createCollectionConfigLoader({ modeRegistry: l.allModes, allModeNames: l.allModeNames, allSliceNames: l.allSliceNames }).loadFromConfig({});

const ctx = (): RegistrationContext & {
  calls: Map<string, (...a: unknown[]) => Promise<any>>;
  configs: Map<string, { description?: string; outputSchema?: unknown }>;
} => {
  const calls = new Map<string, (...a: unknown[]) => Promise<any>>();
  const configs = new Map<string, { description?: string; outputSchema?: unknown }>();
  return {
    calls,
    configs,
    user: { id: "u" },
    registered: new Map(),
    server: { registerTool: ((name: string, cfg: { description?: string }, cb: any) => { calls.set(name, cb); configs.set(name, cfg); }) as never },
  };
};

beforeEach(() => installClientContext(() => "default-client"));

describe("registerModuleTools", () => {
  it("prefixes every tool and returns the count", () => {
    const c = ctx();
    const l = loaded("forms-client", [tool("list-forms"), tool("get-form")]);
    expect(registerModuleTools(c, mod("forms"), l, noFilter(l)).registered).toBe(2);
    expect([...c.calls.keys()]).toEqual(["forms--list-forms", "forms--get-form"]);
    expect(c.registered.get("forms--list-forms")).toBe("forms");
  });

  it("prefixes every description with the product display name", () => {
    const c = ctx();
    const l = loaded("forms-client", [tool("list-forms")]);
    registerModuleTools(c, mod("forms"), l, noFilter(l));
    expect(c.configs.get("forms--list-forms")!.description).toBe("[forms] forms--list-forms tool");
  });

  it("points tool mentions in descriptions at the registered names", () => {
    const c = ctx();
    const l = loaded("forms-client", [
      tool("list-forms"),
      tool("get-form", {
        description: "Gets a form. Use list-forms to find its id.",
        inputSchema: { id: z.string().describe("Id from list-forms."), name: z.string() },
      }),
    ]);
    registerModuleTools(c, mod("forms"), l, noFilter(l));
    const cfg = c.configs.get("forms--get-form") as { description: string; inputSchema: Record<string, z.ZodType> };
    expect(cfg.description).toBe("[forms] Gets a form. Use forms--list-forms to find its id.");
    expect(cfg.inputSchema.id.description).toBe("Id from forms--list-forms.");
    expect(cfg.inputSchema.name.description).toBeUndefined();
  });

  it("uses the shared tool name index for mentions of other products' tools", () => {
    const c = {
      ...ctx(),
      toolNames: new Map([["create-document-type", ["cms--create-document-type"]]]),
      offered: new Set(["cms--create-document-type"]),
    };
    const l = loaded("engage-client", [tool("post-segment", { description: "Needs create-document-type first." })]);
    registerModuleTools(c, mod("engage"), l, noFilter(l));
    expect(c.configs.get("engage--post-segment")!.description).toBe("[engage] Needs cms--create-document-type first.");
  });

  describe("mentions of tools the API user is not offered", () => {
    const filterOf = (config: Parameters<ReturnType<typeof createCollectionConfigLoader>["loadFromConfig"]>[0]) =>
      createCollectionConfigLoader({ modeRegistry: [], allModeNames: [], allSliceNames: ["read"] }).loadFromConfig(config);
    const destructive = { annotations: { destructiveHint: true } };

    it.each([
      ["removed by a filter", {}, { excludeTools: ["delete-form"] }, {}],
      ["removed by the read-only level", destructive, { readonly: true }, {}],
      ["removed by the no-destructive level", destructive, {}, { excludeDestructive: true }],
      ["switched off one by one", {}, {}, { disabledTools: new Set(["delete-form"]) }],
      ["not allowed by the user's permissions", { enabled: () => false }, {}, {}],
    ])("leaves the product's own tool unprefixed when it is %s", (_why, extra, config, options) => {
      const c = ctx();
      const l = loaded("forms-client", [
        tool("get-form", { description: "Undo with delete-form.", inputSchema: { id: z.string().describe("Id for delete-form.") } }),
        tool("delete-form", extra),
      ]);
      registerModuleTools(c, mod("forms"), l, filterOf(config), options);
      const cfg = c.configs.get("forms--get-form") as { description: string; inputSchema: Record<string, z.ZodType> };
      expect([...c.calls.keys()]).toEqual(["forms--get-form"]);
      expect(cfg.description).toBe("[forms] Undo with delete-form.");
      expect(cfg.inputSchema.id.description).toBe("Id for delete-form.");
    });

    it("leaves another product's tool unprefixed", () => {
      const c = {
        ...ctx(),
        toolNames: new Map([["create-document-type", ["cms--create-document-type"]]]),
        offered: new Set(["cms--get-document-type"]),
      };
      const l = loaded("engage-client", [tool("post-segment", { description: "Needs create-document-type first." })]);
      registerModuleTools(c, mod("engage"), l, noFilter(l));
      expect(c.configs.get("engage--post-segment")!.description).toBe("[engage] Needs create-document-type first.");
    });

    it("does not point at another product's tool of the same name instead of the product's own", () => {
      const c = {
        ...ctx(),
        toolNames: new Map([["empty-recycle-bin", ["cms--empty-recycle-bin", "forms--empty-recycle-bin"]]]),
        offered: new Set(["cms--empty-recycle-bin"]),
      };
      const l = loaded("forms-client", [tool("list-forms", { description: "Not after empty-recycle-bin." }), tool("empty-recycle-bin")]);
      registerModuleTools(c, mod("forms"), l, noFilter(l), { disabledTools: new Set(["empty-recycle-bin"]) });
      expect(c.configs.get("forms--list-forms")!.description).toBe("[forms] Not after empty-recycle-bin.");
    });

    it("keeps a name two products share ambiguous when only one of them is offered", () => {
      const c = {
        ...ctx(),
        toolNames: new Map([["get-server-info", ["forms--get-server-info", "automate--get-server-info"]]]),
        offered: new Set(["forms--get-server-info"]),
      };
      const l = loaded("engage-client", [tool("post-segment", { description: "Check get-server-info." })]);
      registerModuleTools(c, mod("engage"), l, noFilter(l));
      expect(c.configs.get("engage--post-segment")!.description).toBe("[engage] Check get-server-info.");
    });
  });

  it("offeredToolNames lists the names that get registered", () => {
    const l = loaded("forms-client", [
      tool("list-forms"),
      tool("secret", { enabled: () => false }),
      tool("delete-form", { annotations: { destructiveHint: true } }),
      tool("get-form"),
    ]);
    const names = offeredToolNames(mod("forms"), l, { id: "u" }, noFilter(l), { excludeDestructive: true, disabledTools: new Set(["get-form"]) });
    expect(names).toEqual(["forms--list-forms"]);
  });

  it("skips tools whose enabled(user) is false", () => {
    const c = ctx();
    const l = loaded("forms-client", [tool("secret", { enabled: () => false }), tool("open")]);
    expect(registerModuleTools(c, mod("forms"), l, noFilter(l)).registered).toBe(1);
  });

  it("applies the filter config", () => {
    const c = ctx();
    const l = loaded("forms-client", [tool("a"), tool("b")]);
    const filter = createCollectionConfigLoader({ modeRegistry: [], allModeNames: [], allSliceNames: ["read"] })
      .loadFromConfig({ excludeTools: ["b"] });
    expect(registerModuleTools(c, mod("forms"), l, filter).registered).toBe(1);
  });

  it("excludes non-read-only tools in readonly mode", () => {
    const c = ctx();
    const l = loaded("forms-client", [tool("list-forms"), tool("delete-form", { annotations: { destructiveHint: true } })]);
    const filter = createCollectionConfigLoader({ modeRegistry: [], allModeNames: [], allSliceNames: ["read"] })
      .loadFromConfig({ readonly: true });
    expect(registerModuleTools(c, mod("forms"), l, filter).registered).toBe(1);
    expect([...c.calls.keys()]).toEqual(["forms--list-forms"]);
  });

  describe("excludeDestructive", () => {
    const tools = () => [tool("list-forms"), tool("delete-form", { annotations: { destructiveHint: true } })];

    it("drops exactly the flagged tools", () => {
      const c = ctx();
      const l = loaded("forms-client", tools());
      const r = registerModuleTools(c, mod("forms"), l, noFilter(l), { excludeDestructive: true });
      expect([...c.calls.keys()]).toEqual(["forms--list-forms"]);
      expect(r).toEqual({ registered: 1, destructiveRemoved: 1, disabledRemoved: [] });
    });

    it("without the option nothing is dropped", () => {
      const c = ctx();
      const l = loaded("forms-client", tools());
      expect(registerModuleTools(c, mod("forms"), l, noFilter(l))).toEqual({ registered: 2, destructiveRemoved: 0, disabledRemoved: [] });
    });

    it("read-only and no-destructive together equal read-only", () => {
      const l = loaded("forms-client", tools());
      const readonly = createCollectionConfigLoader({ modeRegistry: [], allModeNames: [], allSliceNames: ["read"] })
        .loadFromConfig({ readonly: true });
      const a = ctx();
      const b = ctx();
      registerModuleTools(a, mod("forms"), l, readonly);
      registerModuleTools(b, mod("forms"), l, readonly, { excludeDestructive: true });
      expect([...b.calls.keys()]).toEqual([...a.calls.keys()]);
    });

    it("a tool flagged both read-only and destructive is dropped when the no-destructive level is on", () => {
      const both = () => [tool("list-forms"), tool("odd-tool", { annotations: { readOnlyHint: true, destructiveHint: true } })];
      const readonly = createCollectionConfigLoader({ modeRegistry: [], allModeNames: [], allSliceNames: ["read"] })
        .loadFromConfig({ readonly: true });
      const l = loaded("forms-client", both());
      const a = ctx();
      registerModuleTools(a, mod("forms"), l, readonly);
      expect([...a.calls.keys()]).toEqual(["forms--list-forms", "forms--odd-tool"]);
      const b = ctx();
      registerModuleTools(b, mod("forms"), l, readonly, { excludeDestructive: true });
      expect([...b.calls.keys()]).toEqual(["forms--list-forms"]);
    });

    it("counts only the destructive tools the filter would otherwise have kept", () => {
      const c = ctx();
      const l = loaded("forms-client", tools());
      const filter = createCollectionConfigLoader({ modeRegistry: [], allModeNames: [], allSliceNames: ["read"] })
        .loadFromConfig({ excludeTools: ["delete-form"] });
      expect(registerModuleTools(c, mod("forms"), l, filter, { excludeDestructive: true })).toEqual({ registered: 1, destructiveRemoved: 0, disabledRemoved: [] });
    });
  });

  describe("disabledTools", () => {
    it("drops the named tools and reports them", () => {
      const c = ctx();
      const l = loaded("forms-client", [tool("a"), tool("b"), tool("c")]);
      const r = registerModuleTools(c, mod("forms"), l, noFilter(l), { disabledTools: new Set(["b", "zzz"]) });
      expect(r.registered).toBe(2);
      expect(r.disabledRemoved).toEqual(["b"]);
      expect([...c.calls.keys()]).toEqual(["forms--a", "forms--c"]);
    });

    it("counts only tools that would otherwise have been registered", () => {
      const c = ctx();
      const l = loaded("forms-client", [tool("a"), tool("b", { annotations: { destructiveHint: true } })]);
      const r = registerModuleTools(c, mod("forms"), l, noFilter(l), { excludeDestructive: true, disabledTools: new Set(["b"]) });
      expect(r.destructiveRemoved).toBe(1);
      expect(r.disabledRemoved).toEqual([]);
    });

    it("an include list cannot bring a switched-off tool back", () => {
      const c = ctx();
      const l = loaded("forms-client", [tool("a"), tool("b")]);
      const filter = createCollectionConfigLoader({ modeRegistry: [], allModeNames: [], allSliceNames: ["read"] })
        .loadFromConfig({ includeTools: ["b"] });
      registerModuleTools(c, mod("forms"), l, filter, { disabledTools: new Set(["b"]) });
      expect([...c.calls.keys()]).not.toContain("forms--b");
    });
  });

  describe("outputSchema", () => {
    const outputSchema = { id: z.string() };
    const dryRun = (t: ReturnType<typeof tool>) => withDryRun(t as never) as unknown as ReturnType<typeof tool>;
    afterEach(() => configureDryRunMode(false));

    it("passes the tool's outputSchema through", () => {
      const c = ctx();
      const l = loaded("forms-client", [dryRun(tool("create-form", { annotations: {}, outputSchema }))]);
      registerModuleTools(c, mod("forms"), l, noFilter(l));
      expect(c.configs.get("forms--create-form")!.outputSchema).toBe(outputSchema);
    });

    // A dry-run preview doesn't match a mutation tool's outputSchema, and the MCP SDK rejects such a result.
    it("leaves it out for a tool dry-run intercepts while dry-run is on", () => {
      configureDryRunMode(true);
      const c = ctx();
      const l = loaded("forms-client", [
        dryRun(tool("create-form", { annotations: {}, outputSchema })),
        dryRun(tool("get-form", { outputSchema })),
      ]);
      registerModuleTools(c, mod("forms"), l, noFilter(l));
      expect(c.configs.get("forms--create-form")!.outputSchema).toBeUndefined();
      expect(c.configs.get("forms--get-form")!.outputSchema).toBe(outputSchema);
    });
  });

  it("throws on a duplicate final name", () => {
    const c = ctx();
    c.registered.set("forms--a", "other");
    const l = loaded("forms-client", [tool("a")]);
    expect(() => registerModuleTools(c, mod("forms"), l, noFilter(l))).toThrow(DuplicateToolNameError);
  });

  // Review Focus 1 through the real registration path
  it("lets the requests of a tool that can change something name it, and not those of a read-only one", async () => {
    const seen = async () => { await sleep(1); return { content: [{ type: "text", text: String(currentTool()) }] }; };
    const c = ctx();
    const l = loaded("f", [tool("get-form", { handler: seen }), tool("create-form", { handler: seen, annotations: {} })]);
    registerModuleTools(c, mod("forms"), l, noFilter(l));

    expect((await c.calls.get("forms--get-form")!({}, {})).content[0].text).toBe("undefined");
    expect((await c.calls.get("forms--create-form")!({}, {})).content[0].text).toBe("forms--create-form");
  });

  it("binds each registered handler to its own product client under concurrency", async () => {
    const c = ctx();
    const f = loaded("forms-client", [tool("slow-list")]);
    const a = loaded("automate-client", [tool("list")]);
    registerModuleTools(c, mod("forms"), f, noFilter(f));
    registerModuleTools(c, mod("automate"), a, noFilter(a));

    const [formsResult, automateResult] = await Promise.all([
      c.calls.get("forms--slow-list")!({}, {}),
      c.calls.get("automate--list")!({}, {}),
    ]);

    expect(formsResult.content[0].text).toBe("forms-client");
    expect(automateResult.content[0].text).toBe("automate-client");
  });
});
