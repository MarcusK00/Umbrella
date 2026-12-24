import { McpServer, type ToolCallback } from "@modelcontextprotocol/sdk/server/mcp.js";
import type { TextContent } from "@modelcontextprotocol/sdk/types.js";

type Preparation = () => Promise<TextContent[]>;

// Point & ask is optional. Hook its public, empty-input tool at registration so neither
// ordinary MCP startup nor other tools trigger CMS reads.
export class RecipeServer extends McpServer {
  preparePointAndAsk?: Preparation;

  override registerTool: McpServer["registerTool"] = (name, config, handler) => {
    if (name !== "wait-for-request") return super.registerTool(name, config, handler);
    const wait = this.firstWait(handler as ToolCallback<{}>);
    return super.registerTool(name, {
      ...config,
      description: (config.description ?? "") + "\nThe first wait automatically includes site preparation when available.",
    }, wait as typeof handler);
  };

  private firstWait(wait: ToolCallback<{}>): ToolCallback<{}> {
    let pending: Promise<TextContent[]> | undefined;
    let delivered = false;
    return async (args, extra) => {
      if (delivered || !this.preparePointAndAsk) return wait(args, extra);
      // Start before polling, even for an already queued request. A successful empty
      // poll can give the client context before the user has submitted anything.
      pending ??= boundedPreparation(this.preparePointAndAsk);
      const [result, context] = await Promise.all([wait(args, extra), pending]);
      if (delivered || result.isError || extra.signal.aborted) return result;
      delivered = true;
      pending = undefined;
      return { ...result, content: [...context, ...result.content] };
    };
  }
}

async function boundedPreparation(prepare: Preparation): Promise<TextContent[]> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  try {
    return await Promise.race([
      prepare(),
      new Promise<TextContent[]>((resolve) => { timer = setTimeout(() => resolve([]), 2000); }),
    ]);
  } catch {
    return [];
  } finally {
    clearTimeout(timer);
  }
}
