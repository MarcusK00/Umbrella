import { EventEmitter } from "node:events";
import { existsSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { jest } from "@jest/globals";
import { clearOnExit, createUploadFolder } from "../upload-folder.js";

it("allows its own folder when nothing is set", () => {
  const env: NodeJS.ProcessEnv = {};
  const folder = createUploadFolder(env);
  expect(env.UMBRACO_ALLOWED_MEDIA_PATHS).toBe(folder.path);
  expect(existsSync(folder.path!)).toBe(true);
  folder.clear();
  expect(existsSync(folder.path!)).toBe(false);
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

// Somebody without a usable temporary folder still gets every tool.
it("goes on without a folder when it can't make one", () => {
  const env: NodeJS.ProcessEnv = { UMBRACO_ALLOWED_MEDIA_PATHS: "/srv/media" };
  const folder = createUploadFolder(env, join(tmpdir(), "umbrella-not-there"));
  expect(folder.path).toBeNull();
  expect(folder.problem).toContain("ENOENT");
  expect(env.UMBRACO_ALLOWED_MEDIA_PATHS).toBe("/srv/media");
  expect(() => folder.clear()).not.toThrow();
});

// Node ends at a signal without an "exit" event, and AI tools stop a server that way.
it.each([["SIGINT", 130], ["SIGTERM", 143], ["SIGHUP", 129]])("removes the folder when it is stopped with %s", (signal, code) => {
  const folder = createUploadFolder({});
  const target = Object.assign(new EventEmitter(), { exit: jest.fn(() => target.emit("exit")) });
  clearOnExit(folder, target as never);
  expect(existsSync(folder.path!)).toBe(true);
  target.emit(signal);
  expect(existsSync(folder.path!)).toBe(false);
  expect(target.exit).toHaveBeenCalledWith(code);
});
