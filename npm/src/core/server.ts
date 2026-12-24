import { randomUUID } from "node:crypto";
import type { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import {
  CAPTURE_RAW_HTTP_RESPONSE,
  SERVER_INFORMATION_PATH,
  UmbracoManagementClient,
  checkUmbracoVersion,
  configureVersionCheckHook,
  createCollectionConfigLoader,
  createUmbracoFetchClient,
  getVersionCheckMessage,
  initializeUmbracoFetch,
  setCustomTransport,
  useDraft202012ToolSchemas,
  type CollectionConfiguration,
  type HttpResponse,
} from "@umbraco-cms/mcp-server-sdk";
import { fetchCapabilities, siteDisabledCollections, siteDisabledTools, siteNoDestructive, siteReadOnly, siteSettingsScope } from "./capabilities.js";
import { buildCatalogue, reportCatalogue, type CatalogueReportResult } from "./catalogue.js";
import { installClientContext } from "./client-context.js";
import { buildEffectiveFilterInput, envNoDestructive, envReadOnly, removedCollectionEnvVars } from "./filter-config.js";
import { HEALTH_TOOL_NAME, registerHealthTool, type HealthState, type ModuleRuntimeState } from "./health.js";
import { createPictureStore } from "./ask-pictures.js";
import { POINT_AND_ASK_INSTRUCTIONS, POINT_AND_ASK_TOOL_NAMES, defaultAskRequest, registerPointAndAskTools, sitePointAndAsk } from "./point-and-ask.js";
import type { LoadedModule, McpProductModule } from "./module-contract.js";
import { parseForcedModules, selectModules } from "./module-selection.js";
import { RecipeServer } from "./recipe-server.js";
import { siteReads } from "./recipe-site.js";
import type { ToolHandler } from "./tool-patches.js";
import { RECIPE_TOOL_NAME, registerRecipeTool } from "./recipes.js";
import { buildRoutingInstructions, buildToolNameIndex } from "./routing.js";
import { checkPackageInstalled, checkPackageMajor, checkSingleSdk } from "./sdk-instance.js";
import { withSessionHeaders } from "./session-headers.js";
import { describeStartupError } from "./startup-error.js";
import {
  DuplicateToolNameError,
  listToolNames,
  measureToolListSizes,
  offeredToolNames,
  registerModuleTools,
  type PreparedTool,
  type RegistrationContext,
  type ToolSelectionOptions,
} from "./tool-registrar.js";
import { createUploadFolder } from "./upload-folder.js";

const EXPECTED_UMBRACO_MAJOR = "19";

function requireEnv(env: NodeJS.ProcessEnv, name: string): string {
  const value = env[name]?.trim();
  if (!value) {
    console.error(`Error: ${name} is required.`);
    process.exit(1);
  }
  return value;
}

export async function startServer(options: {
  modules: McpProductModule[];
  env: NodeJS.ProcessEnv;
  version: string;
}): Promise<{ server: McpServer; toolNames: string[] }> {
  const { env, version } = options;
  const baseUrl = requireEnv(env, "UMBRACO_BASE_URL");
  const auth = {
    baseUrl,
    clientId: requireEnv(env, "UMBRACO_CLIENT_ID"),
    clientSecret: requireEnv(env, "UMBRACO_CLIENT_SECRET"),
  };
  initializeUmbracoFetch(auth);

  // API calls, CMS file uploads included, go through a second client, so each one can name this session and the AI tool.
  // The one above stays: it holds the site's address, which the CMS's media type lookup uses as its cache key.
  const apiClient = createUmbracoFetchClient({ enableLogging: env.UMBRACO_MCP_LOG_ERROR_BODIES === "true" });
  apiClient.initialize(auth);
  // The first requests are sent before the server exists, and the AI tool names itself later still.
  let connected: McpServer | undefined;
  setCustomTransport(withSessionHeaders(apiClient.mutator, randomUUID(), () => connected?.server.getClientVersion()?.name));

  const cms = options.modules.find((m) => m.required);
  if (!cms) throw new Error("No required (CMS) module configured.");
  const cmsLoaded = await cms.load();
  installClientContext(cmsLoaded.createApiClient);

  // First call doubles as the credentials check and supplies the user for collection.tools(user).
  let user: unknown;
  try {
    user = await (cmsLoaded.createApiClient() as { getUserCurrent(): Promise<unknown> }).getUserCurrent();
  } catch (error) {
    const { message, showDetails } = describeStartupError(error, baseUrl);
    if (showDetails) console.error(message, error);
    else console.error(message);
    process.exit(1);
  }

  const info = (await UmbracoManagementClient<unknown>(
    { url: SERVER_INFORMATION_PATH, method: "GET" },
    CAPTURE_RAW_HTTP_RESPONSE,
  )) as unknown as HttpResponse<{ version?: string }>;
  const umbracoVersion = info.data?.version ?? null;
  // Before any collection.tools(user) call: CMS only lists version-gated tools once it knows the site's version.
  cmsLoaded.setUmbracoVersion?.(umbracoVersion);
  await checkUmbracoVersion({
    mcpVersion: version,
    expectedUmbracoMajor: EXPECTED_UMBRACO_MAJOR,
    client: {
      getServerInformation: async () => {
        if (!umbracoVersion) throw new Error("Server information returned no version.");
        return { version: umbracoVersion };
      },
    },
  });
  configureVersionCheckHook();
  const versionCheckMessage = getVersionCheckMessage();

  const capabilities = await fetchCapabilities();
  const forcedModules = parseForcedModules(env.UMBRACO_MCP_MODULES);
  const decisions = selectModules(options.modules, capabilities, forcedModules);

  // Before the tools are registered: the upload tools name this folder in their description.
  const uploads = createUploadFolder(env);
  process.on("exit", () => uploads.clear());

  // Phase 1: load the selected modules. Server instructions are fixed at construction,
  // so we need to know which modules loaded before creating the server.
  const states: ModuleRuntimeState[] = [];
  const ready: Array<{ state: ModuleRuntimeState; loaded: LoadedModule }> = [];
  for (const decision of decisions) {
    const state: ModuleRuntimeState = { decision, loaded: false, toolCount: 0, issues: [] };
    states.push(state);
    if (!decision.load) continue;
    if (decision.module.required) {
      // CMS has to load, so a package for another major only gets an issue.
      const majorIssue = checkPackageMajor(decision.module.packageName, decision.module.displayName, decision.module.expectedMajor);
      if (majorIssue) state.issues.push(majorIssue);
      ready.push({ state, loaded: cmsLoaded });
      continue;
    }
    try {
      const missing = checkPackageInstalled(decision.module.packageName, decision.module.displayName);
      if (missing) {
        state.issues.push(missing);
        continue;
      }
      const sdkIssue = checkSingleSdk(decision.module.packageName);
      if (sdkIssue) {
        state.issues.push(sdkIssue);
        continue;
      }
      const majorIssue = checkPackageMajor(decision.module.packageName, decision.module.displayName, decision.module.expectedMajor);
      if (majorIssue) {
        state.issues.push(`${majorIssue} Module skipped.`);
        continue;
      }
      ready.push({ state, loaded: await decision.module.load() });
    } catch (error) {
      state.issues.push(`Failed to load: ${error instanceof Error ? error.message : String(error)}`);
    }
  }

  const pointAndAsk = sitePointAndAsk(capabilities);
  const server = new RecipeServer(
    { name: "Umbrella MCP", version },
    { instructions: buildRoutingInstructions(ready.map((r) => r.state.decision.module), [versionCheckMessage, ...(pointAndAsk ? [POINT_AND_ASK_INSTRUCTIONS] : [])]) },
  );
  connected = server;

  // Phase 2: work out which tools each loaded module offers, for all modules before any is registered:
  // a description may only point at tools, also other products', that this API user gets.
  const selected: Array<{
    state: ModuleRuntimeState;
    loaded: LoadedModule;
    filter: CollectionConfiguration;
    options: ToolSelectionOptions;
  }> = [];
  const offered = new Set<string>();
  const failRegistration = (state: ModuleRuntimeState, error: unknown) => {
    if (error instanceof DuplicateToolNameError || state.decision.module.required) throw error;
    state.issues.push(`Failed to register tools: ${error instanceof Error ? error.message : String(error)}`);
  };
  for (const { state, loaded } of ready) {
    const { module } = state.decision;
    try {
      const siteDisabled = siteDisabledCollections(capabilities, module.id);
      state.siteDisabledCollections = siteDisabled ?? undefined;
      state.siteReadOnly = siteReadOnly(capabilities, module.id);
      state.siteNoDestructive = siteNoDestructive(capabilities, module.id);
      state.siteSettingsScope = siteSettingsScope(capabilities, module.id);
      const { config, defaultsApplied, excludeDestructive } = buildEffectiveFilterInput(
        env, module.id, module.required === true, siteDisabled, state.siteReadOnly, module.defaultDisabledCollections, state.siteNoDestructive,
      );
      state.defaultDisabledCollections = defaultsApplied;
      const filter = createCollectionConfigLoader({
        modeRegistry: loaded.allModes,
        allModeNames: loaded.allModeNames,
        allSliceNames: loaded.allSliceNames,
      }).loadFromConfig(config);
      const options = { excludeDestructive, disabledTools: new Set(siteDisabledTools(capabilities, module.id)) };
      for (const name of offeredToolNames(module, loaded, user, filter, options)) offered.add(name);
      selected.push({ state, loaded, filter, options });
    } catch (error) {
      failRegistration(state, error);
    }
  }

  // Phase 3: register them.
  const ctx: RegistrationContext = {
    server,
    user,
    // The core's own names are taken before the products register, so none of them can use one.
    registered: new Map([HEALTH_TOOL_NAME, ...(pointAndAsk ? POINT_AND_ASK_TOOL_NAMES : [])].map((name) => [name, "core"])),
    toolNames: buildToolNameIndex(ready.flatMap(({ state, loaded }) => {
      // A module whose tools can't be listed already reported that above.
      try {
        return [{ module: state.decision.module, toolNames: listToolNames(loaded, user) }];
      } catch {
        return [];
      }
    })),
    offered,
  };
  ctx.registered.set(RECIPE_TOOL_NAME, "core");
  const reads = new Map<string, ToolHandler>();
  const registeredTools: Array<{ moduleId: string; collectionName: string; name: string; config: PreparedTool["config"] }> = [];
  for (const { state, loaded, filter, options } of selected) {
    const { module } = state.decision;
    try {
      const result = registerModuleTools(ctx, module, loaded, filter, {
        ...options,
        onRegister: ({ handler, ...entry }) => {
          registeredTools.push({ moduleId: module.id, ...entry });
          if (siteReads.includes(entry.name) && entry.config.annotations.readOnlyHint) reads.set(entry.name, handler);
        },
      });
      state.toolCount = result.registered;
      state.destructiveRemoved = result.destructiveRemoved;
      state.disabledToolsRemoved = result.disabledRemoved;
      state.loaded = true;
    } catch (error) {
      failRegistration(state, error);
    }
  }

  const registeredSizes = measureToolListSizes(registeredTools);
  for (const { state } of ready) {
    if (!state.loaded) continue;
    const byGroup = new Map<string, number>();
    let total = 0;
    for (const entry of registeredTools) {
      if (entry.moduleId !== state.decision.module.id) continue;
      const bytes = registeredSizes.get(entry.name) ?? 0;
      total += bytes;
      byGroup.set(entry.collectionName, (byGroup.get(entry.collectionName) ?? 0) + bytes);
    }
    state.sizeBytes = total;
    state.groupSizes = [...byGroup.entries()].map(([name, sizeBytes]) => ({ name, sizeBytes }));
  }

  // Tell the site which tool groups exist, for the backoffice "Umbrella" dashboard. Without the add-on there is nowhere to send it.
  let catalogueReport: CatalogueReportResult | undefined;
  if (capabilities.kind === "ok") {
    catalogueReport = await reportCatalogue(buildCatalogue(
      version,
      ready.map(({ state, loaded }) => ({ module: state.decision.module, loaded })),
      user,
      ctx.toolNames,
    ));
  }

  const apiUserName = (user as { name?: unknown } | undefined)?.name;
  const healthState: HealthState = {
    capabilities, serverVersion: version, umbracoVersion, versionCheckMessage, forcedModules, modules: states, catalogueReport,
    noDestructiveFromEnv: envNoDestructive(env),
    readOnlyFromEnv: envReadOnly(env),
    removedEnvVars: removedCollectionEnvVars(env),
    apiUserName: typeof apiUserName === "string" && apiUserName.length > 0 ? apiUserName : null,
  };
  server.preparePointAndAsk = registerRecipeTool(server, ctx.registered, reads);
  registerHealthTool(server, () => healthState);
  if (pointAndAsk) {
    const pictures = createPictureStore();
    process.on("exit", () => pictures.clear());
    registerPointAndAskTools(server, {
      request: defaultAskRequest,
      pictures,
      now: Date.now,
      sleep: (ms) => new Promise((done) => setTimeout(done, ms)),
    });
  }

  // Must run after every registerTool call.
  useDraft202012ToolSchemas(server);

  return { server, toolNames: [...ctx.registered.keys()].sort() };
}
