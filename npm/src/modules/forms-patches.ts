import { CAPTURE_RAW_HTTP_RESPONSE } from "@umbraco-cms/mcp-server-sdk";
import type { ToolPatch } from "../core/tool-patches.js";

/** Top-level form keys never copied from the saved form: the caller's own values, or ones the server sets on save. */
const NOT_KEPT = new Set(["id", "pages", "concurrencyToken", "updated", "updatedBy", "updatedByName"]);

/** Copies every input key the caller left out (undefined) from the saved form, apart from `NOT_KEPT`. */
export function keepSavedFormValues(
  args: Record<string, unknown>,
  saved: Record<string, unknown>,
  inputKeys: readonly string[],
): Record<string, unknown> {
  const merged = { ...args };
  for (const key of inputKeys) {
    if (NOT_KEPT.has(key) || merged[key] !== undefined || saved[key] === undefined) continue;
    merged[key] = saved[key];
  }
  return merged;
}

interface FormsFormClient {
  getFormById(id: string, params: Record<string, unknown>, options: unknown): Promise<{ status?: number; data?: unknown }>;
}

/**
 * update-form fills every top-level setting the caller leaves out with a default before it replaces the form, so
 * leaving out `created`, `createdBy` or a setting such as the retention days resets it, although the tool description
 * says such keys are optional. Read the saved form first and keep its values for the keys the caller left out.
 * If the form can't be read, the call goes through unchanged and the API reports any problem.
 */
export const updateFormKeepsSavedValuesPatch: ToolPatch = {
  description: (description) =>
    `${description} Top-level settings you leave out keep the form's current values.`,
  handler: (original, ctx) => async (args, extra) => {
    if (typeof args.id !== "string") return original(args, extra);
    let saved: unknown;
    try {
      const response = await (ctx.createApiClient() as FormsFormClient).getFormById(args.id, {}, CAPTURE_RAW_HTTP_RESPONSE);
      const ok = response.status === undefined || (response.status >= 200 && response.status < 300);
      saved = ok ? response.data : undefined;
    } catch {
      saved = undefined;
    }
    if (!saved || typeof saved !== "object") return original(args, extra);
    return original(keepSavedFormValues(args, saved as Record<string, unknown>, ctx.inputKeys), extra);
  },
};

export const formsToolPatches: Readonly<Record<string, ToolPatch>> = {
  "update-form": updateFormKeepsSavedValuesPatch,
};
