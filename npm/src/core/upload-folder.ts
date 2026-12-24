import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

/** Where the CMS tools look up which folders they may upload files from, separated by commas. */
export const ALLOWED_MEDIA_PATHS = "UMBRACO_ALLOWED_MEDIA_PATHS";

export interface UploadFolder {
  path: string;
  clear(): void;
}

/**
 * Makes a temporary folder and allows uploads from it, next to the folders somebody set. The CMS tools refuse every local
 * file otherwise. Not the folder the AI tool works in: that can hold secrets, and media is public.
 */
export function createUploadFolder(env: NodeJS.ProcessEnv): UploadFolder {
  // The random ending also matters because the CMS tools only compare how a path starts.
  const path = mkdtempSync(join(tmpdir(), "umbrella-files-"));
  const set = env[ALLOWED_MEDIA_PATHS]?.trim();
  env[ALLOWED_MEDIA_PATHS] = set ? `${set},${path}` : path;
  return { path, clear: () => rmSync(path, { recursive: true, force: true }) };
}
