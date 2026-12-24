import type { CustomTransport } from "@umbraco-cms/mcp-server-sdk";
import { currentTool } from "./tool-context.js";

// The add-on's Rewind reads these to group changes by session. They never decide who the caller is.
export const SESSION_HEADER = "X-Umbrella-Session";
export const CLIENT_HEADER = "X-Umbrella-Client";
/** The tool a request is made for, when it can change something, so Sessions can say what was done. */
export const TOOL_HEADER = "X-Umbrella-Tool";

const CLIENT_NAME_LENGTH = 50;
const OWN_HEADERS = new Set([SESSION_HEADER, CLIENT_HEADER, TOOL_HEADER].map((name) => name.toLowerCase()));

/** Printable ASCII only, trimmed, at most 50 characters; undefined when nothing is left. */
export function cleanClientName(name: string | undefined): string | undefined {
  // The name comes from the AI tool, and fetch refuses a header value with a line break or an emoji in it.
  const cleaned = name?.replace(/[^\x20-\x7E]/g, "").trim().slice(0, CLIENT_NAME_LENGTH).trimEnd();
  return cleaned || undefined;
}

// fetch joins two spellings of a header into one value, so only ours may stay.
const isOwnHeader = (name: string): boolean => OWN_HEADERS.has(name.toLowerCase());

function withoutOwnHeaders(headers: Record<string, string> = {}): Record<string, string> {
  return Object.fromEntries(Object.entries(headers).filter(([name]) => !isOwnHeader(name)));
}

/** Wraps a transport so every request carries the headers. The caller's own headers are kept. */
export function withSessionHeaders(send: CustomTransport, sessionId: string, clientName: () => string | undefined): CustomTransport {
  return <T>(config: Parameters<CustomTransport>[0], options?: Parameters<CustomTransport>[1]) => {
    const headers: Record<string, string> = { ...withoutOwnHeaders(config.headers), [SESSION_HEADER]: sessionId };
    const name = cleanClientName(clientName());
    if (name) headers[CLIENT_HEADER] = name;
    const tool = currentTool();
    if (tool) headers[TOOL_HEADER] = tool;
    // options.headers are added after config.headers, so ours must not be in there either.
    const clash = Object.keys(options?.headers ?? {}).some(isOwnHeader);
    return send<T>({ ...config, headers }, clash ? { ...options, headers: withoutOwnHeaders(options?.headers) } : options);
  };
}
