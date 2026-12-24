import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

/** Where the CMS tools look up which folders they may upload files from, separated by commas. */
export const ALLOWED_MEDIA_PATHS = "UMBRACO_ALLOWED_MEDIA_PATHS";

export interface UploadFolder {
  /** Null when it couldn't be made, for example on a machine with no folder to write in. */
  path: string | null;
  problem?: string;
  clear(): void;
}

/**
 * Makes a temporary folder and allows uploads from it, next to the folders somebody set. The CMS tools refuse every local
 * file otherwise. Not the folder the AI tool works in: that can hold secrets, and media is public.
 */
export function createUploadFolder(env: NodeJS.ProcessEnv, parent = tmpdir()): UploadFolder {
  let path: string;
  try {
    // The random ending also matters because the CMS tools only compare how a path starts.
    path = mkdtempSync(join(parent, "umbrella-files-"));
  } catch (error) {
    // Everything else works without it.
    return { path: null, problem: error instanceof Error ? error.message : String(error), clear: () => undefined };
  }
  const set = env[ALLOWED_MEDIA_PATHS]?.trim();
  env[ALLOWED_MEDIA_PATHS] = set ? `${set},${path}` : path;
  return { path, clear: () => rmSync(path, { recursive: true, force: true }) };
}

/** Removes the folder when the server ends. At a signal Node ends without "exit", and most AI tools stop a server that way. */
export function clearOnExit(folder: UploadFolder, target: Pick<NodeJS.Process, "on" | "once" | "exit"> = process): void {
  target.on("exit", () => folder.clear());
  for (const [signal, code] of [["SIGINT", 130], ["SIGTERM", 143], ["SIGHUP", 129]] as const) {
    target.once(signal, () => target.exit(code));
  }
}
