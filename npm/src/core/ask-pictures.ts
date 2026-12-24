import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

export interface PictureStore {
  /** Writes the picture to a temporary folder and returns its full path. */
  save(name: string, contentType: string, data: Uint8Array): string;
  clear(): void;
}

const EXTENSIONS: Record<string, string> = {
  "image/png": ".png",
  "image/jpeg": ".jpg",
  "image/gif": ".gif",
  "image/webp": ".webp",
};

export function createPictureStore(): PictureStore {
  let folder: string | undefined;
  return {
    save(name, contentType, data) {
      folder ??= mkdtempSync(join(tmpdir(), "umbrella-requests-"));
      // Only letters, digits and dashes, so a name can't lead outside the folder.
      const path = join(folder, name.replace(/[^a-zA-Z0-9-]/g, "") + (EXTENSIONS[contentType] ?? ".bin"));
      writeFileSync(path, data);
      return path;
    },
    clear() {
      if (folder) rmSync(folder, { recursive: true, force: true });
      folder = undefined;
    },
  };
}
