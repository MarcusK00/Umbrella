import { writeFileSync } from "node:fs";
import { join } from "node:path";

export interface PictureStore {
  /** Writes the picture to the folder and returns its full path, or null when it couldn't. */
  save(name: string, contentType: string, data: Uint8Array): string | null;
}

const EXTENSIONS: Record<string, string> = {
  "image/png": ".png",
  "image/jpeg": ".jpg",
  "image/gif": ".gif",
  "image/webp": ".webp",
};

/** Saves in the upload folder, so a picture from a request can go straight to Media. That folder is removed on exit. */
export function createPictureStore(folder: string | null): PictureStore {
  return {
    save(name, contentType, data) {
      if (!folder) return null;
      // Only letters, digits and dashes, so a name can't lead outside the folder.
      const path = join(folder, name.replace(/[^a-zA-Z0-9-]/g, "") + (EXTENSIONS[contentType] ?? ".bin"));
      try {
        writeFileSync(path, data);
      } catch {
        return null;
      }
      return path;
    },
  };
}
