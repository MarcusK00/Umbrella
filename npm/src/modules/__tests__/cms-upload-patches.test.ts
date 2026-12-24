import { uploadPatches } from "../cms-upload-patches.js";

const before = process.env.UMBRACO_ALLOWED_MEDIA_PATHS;
afterEach(() => {
  if (before === undefined) delete process.env.UMBRACO_ALLOWED_MEDIA_PATHS;
  else process.env.UMBRACO_ALLOWED_MEDIA_PATHS = before;
});

describe.each(["create-media", "create-media-multiple"] as const)("%s", (name) => {
  const describeIt = (text: string) => uploadPatches[name].description!(text);

  it("names the folders that work when the tool is registered", () => {
    process.env.UMBRACO_ALLOWED_MEDIA_PATHS = "/a, /b";
    expect(describeIt("Uploads media.")).toBe(
      'Uploads media.\n\n  Local files (sourceType "filePath") must be in one of these folders: /a, /b. ' +
        "Copy the file there first. Use this instead of base64, which only takes files up to 10 KB.",
    );
  });

  it("says nothing when no folder works", () => {
    delete process.env.UMBRACO_ALLOWED_MEDIA_PATHS;
    expect(describeIt("Uploads media.")).toBe("Uploads media.");
  });

  // The catalogue report sends the first 200 characters to the site, which has no use for a path on this machine.
  it("leaves the part that is reported to the site alone", async () => {
    process.env.UMBRACO_ALLOWED_MEDIA_PATHS = "/a";
    const { collections } = await import("@umbraco-cms/mcp-dev/collections");
    const user = { allowedSections: ["Umb.Section.Media"], fallbackPermissions: [], isAdmin: true, userGroupIds: [] };
    const tool = (collections as Array<{ tools(user: unknown): Array<{ name: string; description: string }> }>)
      .flatMap((c) => c.tools(user)).find((t) => t.name === name)!;
    expect(describeIt(tool.description).slice(0, 200)).toBe(tool.description.slice(0, 200));
  });
});
