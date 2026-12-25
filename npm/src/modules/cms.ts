import { fileEditPatches } from "./cms-file-edits.js";
import { preservePartialViewLineBreaks } from "./cms-patches.js";
import { uploadPatches } from "./cms-upload-patches.js";
import type { LoadedModule, McpProductModule } from "../core/module-contract.js";

export const cmsModule: McpProductModule = {
  id: "cms",
  displayName: "Umbraco CMS",
  toolPrefix: "cms--",
  packageName: "@umbraco-cms/mcp-dev",
  expectedMajor: "18",
  required: true,
  toolPatches: { "create-partial-view": preservePartialViewLineBreaks, ...fileEditPatches, ...uploadPatches },
  description: "Umbraco CMS: the site's content, structure, media, members and settings.",
  useWhen: [
    "content/documents, elements, publishing, blueprints and the content, element and media recycle bins",
    "document types, data types, templates, partial views, stylesheets and scripts",
    "media and media types",
    "members, users and user groups",
    "dictionary items, languages, domains, redirects and CMS webhooks",
    "health checks, logs, search indexes and server information",
  ],
  load: async (): Promise<LoadedModule> => {
    const m = await import("@umbraco-cms/mcp-dev/collections");
    // Umbrella runs locally over stdio, like the package's own entry point, so media tools may read local files.
    m.setAllowFilePathUploads(true);
    return {
      collections: m.collections as LoadedModule["collections"],
      allModes: m.allModes as LoadedModule["allModes"],
      allModeNames: m.allModeNames,
      allSliceNames: m.allSliceNames,
      createApiClient: () => m.UmbracoManagementClient.getClient(),
      setUmbracoVersion: m.setUmbracoVersion,
    };
  },
};
