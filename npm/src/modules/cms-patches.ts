import { CAPTURE_RAW_HTTP_RESPONSE, createToolResult, createToolResultError, withStandardDecorators, type HttpResponse } from "@umbraco-cms/mcp-server-sdk";
import type { ToolHandler, ToolPatch } from "../core/tool-patches.js";

interface PartialViewClient {
  postPartialView(
    body: { name: string; content: string; parent?: { path: string } },
    options: typeof CAPTURE_RAW_HTTP_RESPONSE,
  ): Promise<HttpResponse>;
}

/** CMS MCP 19.0.0 strips Razor line endings before posting. Keep the upstream result and toolkit guards. */
export const preservePartialViewLineBreaks: ToolPatch = {
  handler: (_original, { createApiClient, inputSchema }) => withStandardDecorators({
    name: "create-partial-view",
    description: "Creates a new partial view",
    inputSchema,
    slices: ["create"],
    handler: async (args) => {
      const { name, content, path } = args as { name: string; content: string; path?: string };
      const client = createApiClient() as PartialViewClient;
      const response = await client.postPartialView({
        name: name.endsWith(".cshtml") ? name : `${name}.cshtml`,
        content,
        parent: path ? { path: path.startsWith("/") ? path : `/${path}` } : undefined,
      }, CAPTURE_RAW_HTTP_RESPONSE);
      if (response.status !== 201) {
        return createToolResultError(response.data || { status: response.status, detail: response.statusText });
      }
      const location = response.headers?.location ?? response.headers?.Location;
      const createdPath = location?.match(/partial-view\/(.+)$/)?.[1];
      return createToolResult({
        message: "Partial view created successfully",
        path: createdPath ? decodeURIComponent(createdPath) : "",
      });
    },
  }).handler as ToolHandler,
};
