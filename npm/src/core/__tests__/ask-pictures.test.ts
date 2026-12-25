import { mkdtempSync, readdirSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { createPictureStore } from "../ask-pictures.js";

const folder = mkdtempSync(join(tmpdir(), "umbrella-test-"));
afterAll(() => rmSync(folder, { recursive: true, force: true }));

// This folder is the one uploads are allowed from, so the AI can put a picture from a request on the site.
it("saves a picture in the given folder, whatever its name", () => {
  const path = createPictureStore(folder).save("../x", "image/png", Buffer.from("png"))!;
  expect(dirname(path)).toBe(folder);
  expect(readdirSync(folder)).toEqual(["x.png"]);
  expect(readFileSync(path, "utf8")).toBe("png");
});

it.each([null, join(folder, "gone")])("saves nothing without a usable folder (%s)", (missing) => {
  expect(createPictureStore(missing).save("x", "image/png", Buffer.from("png"))).toBeNull();
});
