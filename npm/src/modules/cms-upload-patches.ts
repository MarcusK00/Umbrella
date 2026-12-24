import type { ToolPatch } from "../core/tool-patches.js";
import { ALLOWED_MEDIA_PATHS } from "../core/upload-folder.js";

/** The package only says that a setting is needed, so an AI tries a path, fails, and falls back to base64 for a photo. */
const namesFolders: ToolPatch = {
  description: (description) => {
    const folders = (process.env[ALLOWED_MEDIA_PATHS] ?? "").split(",").map((path) => path.trim()).filter(Boolean);
    return folders.length === 0
      ? description
      : `${description}\n\n  Local files (sourceType "filePath") must be in one of these folders: ${folders.join(", ")}. ` +
          "Copy the file there first. Use this instead of base64, which only takes files up to 10 KB.";
  },
};

export const uploadPatches = {
  "create-media": namesFolders,
  "create-media-multiple": namesFolders,
} as const satisfies Readonly<Record<string, ToolPatch>>;
