import { jest } from "@jest/globals";
import { z } from "zod";
import { preservePartialViewLineBreaks } from "../cms-patches.js";

it("sends intact Razor to the create endpoint and returns the created path", async () => {
  const postPartialView = jest.fn(async () => ({
    status: 201,
    headers: { location: "/partial-view/blocklist/formRow.cshtml" },
  }));
  const handler = preservePartialViewLineBreaks.handler!(jest.fn(), {
    createApiClient: () => ({ postPartialView }),
    inputKeys: ["name", "path", "content"],
    inputSchema: { name: z.string(), path: z.string(), content: z.string().describe("[raw]") },
  });
  const content = "@inherits UmbracoViewPage\r\n\r\n<p>Hello</p>\n";
  const result = await handler({ name: "formRow", path: "blocklist", content });
  expect(postPartialView).toHaveBeenCalledWith(
    { name: "formRow.cshtml", parent: { path: "/blocklist" }, content },
    expect.objectContaining({ returnFullResponse: true }),
  );
  expect(result).toHaveProperty("structuredContent.path", "blocklist/formRow.cshtml");
});
