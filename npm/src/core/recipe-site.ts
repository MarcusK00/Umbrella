import { z } from "zod";
import type { ToolHandler } from "./tool-patches.js";

const roots = z.object({
  items: z.array(z.object({
    id: z.guid(),
    documentType: z.object({ id: z.guid() }),
    noAccess: z.boolean(),
    isTrashed: z.boolean(),
  })),
});
const languages = z.object({ items: z.array(z.object({ isoCode: z.string().max(40) })) });
const blockValue = z.object({ contentData: z.array(z.object({ contentTypeKey: z.guid() })) });
const types = z.object({ items: z.array(z.object({ id: z.guid(), name: z.string() })) });
const page = z.object({
  template: z.object({ id: z.guid() }).nullish(),
  values: z.array(z.object({ alias: z.string(), editorAlias: z.string(), value: z.unknown().optional() })),
});

export const siteReads = ["cms--get-document-root", "cms--get-language", "cms--get-document-by-id", "cms--get-document-types-by-id-array"];

/** Only the bound, registered read handlers are supplied. Discard page values, free text and errors. */
export async function siteOverview(reads: ReadonlyMap<string, ToolHandler>, products: string[]) {
  async function read(name: string, args: Record<string, unknown>) {
    try {
      const result = await reads.get(name)?.(args) as { structuredContent?: unknown; isError?: boolean } | undefined;
      return result?.isError ? undefined : result?.structuredContent;
    } catch {
      return undefined;
    }
  }

  const [tree, locales] = await Promise.all([
    read("cms--get-document-root", { skip: 0, take: 3 }),
    read("cms--get-language", { skip: 0, take: 8 }),
  ]);
  const sample = roots.safeParse(tree).data?.items.filter((item) => !item.noAccess && !item.isTrashed).slice(0, 3);
  const first = sample?.[0];
  const example = first ? page.safeParse(await read("cms--get-document-by-id", { id: first.id })).data : undefined;
  const blockIds = new Set<string>();
  for (const field of example?.values ?? []) {
    if (!["Umbraco.BlockList", "Umbraco.BlockGrid"].includes(field.editorAlias)) continue;
    for (const block of blockValue.safeParse(field.value).data?.contentData ?? []) {
      blockIds.add(block.contentTypeKey);
      if (blockIds.size === 8) break;
    }
    if (blockIds.size === 8) break;
  }
  const blocks = blockIds.size
    ? types.safeParse(await read("cms--get-document-types-by-id-array", { id: [...blockIds] })).data
    : undefined;
  return JSON.stringify({
    products,
    languages: languages.safeParse(locales).data?.items.slice(0, 8).map((item) => item.isoCode) ?? null,
    roots: sample?.map(({ id, documentType }) => ({ id, type: documentType.id })) ?? null,
    example: example && first ? {
      id: first.id,
      template: example.template?.id,
      observedBlocks: blocks?.items.filter(({ id }) => blockIds.has(id)).slice(0, 8)
        .map(({ id, name }) => ({ id, name: name.slice(0, 80) })) ?? [],
      fields: example.values.slice(0, 24).map(({ alias, editorAlias }) => [alias.slice(0, 80), editorAlias.slice(0, 80)]),
    } : null,
  });
}
