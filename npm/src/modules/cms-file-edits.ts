import { CAPTURE_RAW_HTTP_RESPONSE, createToolResultError } from "@umbraco-cms/mcp-server-sdk";
import { z, type ZodType } from "zod";
import type { ToolHandler, ToolPatch, ToolPatchContext } from "../core/tool-patches.js";

export interface FileEdit {
  find: string;
  replace: string;
}

/** Places that overlap count too: with `</li></li></li>`, `</li></li>` could mean either one. */
function count(text: string, part: string): number {
  let times = 0;
  for (let at = text.indexOf(part); at >= 0; at = text.indexOf(part, at + 1)) times++;
  return times;
}

/**
 * Replaces text in a file, all edits or none. Each `find` must be there exactly once when its turn comes. In a file with
 * only Windows line endings, line breaks in an edit count as those, as AI tools write `\n`.
 */
export function applyEdits(content: string, edits: readonly FileEdit[]): { content: string } | { problem: string } {
  const windows = content.includes("\r\n") && !/(^|[^\r])\n/.test(content);
  const fit = (text: string) => (windows ? text.replace(/\r?\n/g, "\r\n") : text);
  for (const [i, edit] of edits.entries()) {
    const find = fit(edit.find);
    const times = count(content, find);
    if (times !== 1) {
      return {
        problem: times === 0
          ? `Edit ${i + 1}: the text to find is not in the file. Nothing was saved. Read the file again and copy the text exactly.`
          : `Edit ${i + 1}: the text to find is in the file ${times} times. Nothing was saved. Add more of the text around it.`,
      };
    }
    const at = content.indexOf(find);
    content = content.slice(0, at) + fit(edit.replace) + content.slice(at + find.length);
  }
  return { content };
}

type FileClient = Record<string, (key: string, options: unknown) => Promise<{ status?: number; statusText?: string; data?: unknown }>>;
type SavedFile = { name?: string; alias?: string; content?: string | null };
type Args = Record<string, unknown>;

const EDITS = z
  .array(z.object({
    find: z.string().min(1).describe("Text copied exactly from the file, that is there once"),
    replace: z.string().describe("What comes in its place; empty to remove it"),
  }))
  .min(1)
  .max(50)
  .optional()
  .describe("Changes to part of the file, in order. Send this instead of the content.");

const HINT =
  " To change part of the file, send edits instead of the content: find is text copied exactly from the file that is there once," +
  " replace is what comes in its place. All edits are saved, or none. Put all changes to a file in one call. Saving changes the site at once, as files have no drafts.";

interface FileTool {
  /** The client method that reads the file. */
  read: string;
  /** The argument it is found by. */
  key: "id" | "path";
  /** The argument that holds the content, or that is it. */
  field: "data" | "content";
  /** That argument, for the new content. */
  write(content: string, saved: SavedFile, sent: unknown): unknown;
}

/** Lets an update tool that takes a whole file take only what changes. The package's own handler still does the saving. */
function editsPatch({ read, key, field, write }: FileTool): ToolPatch {
  return {
    description: (description) => description.replace(/\.?\s*$/, ".") + HINT,
    inputSchema: (shape) => ({ ...shape, [field]: optional(shape[field] as ZodType), edits: EDITS }),
    handler: (original, context) => {
      const save = saver(original, context);
      // An AI can send several calls at once. Each has to read what the one before it saved, so they go one by one.
      let last: Promise<unknown> = Promise.resolve();
      return (args, extra) => {
        const result = last.then(() => save(args, extra));
        last = result.catch(() => undefined);
        return result;
      };
    },
  };

  function saver(original: ToolHandler, { createApiClient }: ToolPatchContext): ToolHandler {
    return async (args, extra) => {
      const { edits, ...rest } = args as Args & { edits?: FileEdit[] };
      const whole = field === "content" ? rest.content : (rest.data as Args | undefined)?.content;
      if (!edits) return rest[field] === undefined ? createToolResultError("Send edits, or the whole content.") : original(rest, extra);
      if (whole !== undefined && whole !== null) return createToolResultError("Send either the whole content or edits, not both.");

      let saved: SavedFile;
      try {
        const response = await (createApiClient() as FileClient)[read](rest[key] as string, CAPTURE_RAW_HTTP_RESPONSE);
        if (response.status !== 200) {
          return createToolResultError(response.data || { status: response.status, detail: response.statusText });
        }
        saved = response.data as SavedFile;
      } catch (error) {
        return createToolResultError(`The file couldn't be read: ${error instanceof Error ? error.message : String(error)}`);
      }
      const result = applyEdits(saved.content ?? "", edits);
      if ("problem" in result) return createToolResultError(result.problem);
      return original({ ...rest, [field]: write(result.content, saved, rest[field]) }, extra);
    };
  }
}

/** `optional()` alone hides the description, which for a stylesheet holds the toolkit's "[raw]" mark. */
function optional(schema: ZodType): ZodType {
  return schema.description ? schema.optional().describe(schema.description) : schema.optional();
}

const inData = (read: string): ToolPatch => editsPatch({ read, key: "path", field: "data", write: (content) => ({ content }) });

/** For the CMS tools that replace a whole file. Templates can be thousands of characters, and most changes are a line or two. */
export const fileEditPatches = {
  "update-template": editsPatch({
    read: "getTemplateById",
    key: "id",
    field: "data",
    write: (content, { name, alias }, sent) => ({ name, alias, ...(sent as object | undefined), content }),
  }),
  "update-partial-view": inData("getPartialViewByPath"),
  "update-script": inData("getScriptByPath"),
  "update-stylesheet": editsPatch({ read: "getStylesheetByPath", key: "path", field: "content", write: (content) => content }),
} as const satisfies Readonly<Record<string, ToolPatch>>;
