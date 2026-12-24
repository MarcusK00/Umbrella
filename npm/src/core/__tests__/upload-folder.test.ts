import { existsSync } from "node:fs";
import { createUploadFolder } from "../upload-folder.js";

it("allows its own folder when nothing is set", () => {
  const env: NodeJS.ProcessEnv = {};
  const folder = createUploadFolder(env);
  expect(env.UMBRACO_ALLOWED_MEDIA_PATHS).toBe(folder.path);
  expect(existsSync(folder.path)).toBe(true);
  folder.clear();
  expect(existsSync(folder.path)).toBe(false);
});

it("keeps the folders somebody set", () => {
  const env: NodeJS.ProcessEnv = { UMBRACO_ALLOWED_MEDIA_PATHS: "/srv/media, /srv/more" };
  const folder = createUploadFolder(env);
  expect(env.UMBRACO_ALLOWED_MEDIA_PATHS).toBe(`/srv/media, /srv/more,${folder.path}`);
  folder.clear();
});

it("treats an empty setting as none", () => {
  const env: NodeJS.ProcessEnv = { UMBRACO_ALLOWED_MEDIA_PATHS: "  " };
  const folder = createUploadFolder(env);
  expect(env.UMBRACO_ALLOWED_MEDIA_PATHS).toBe(folder.path);
  folder.clear();
});
