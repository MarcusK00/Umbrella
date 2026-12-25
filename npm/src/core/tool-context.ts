import { AsyncLocalStorage } from "node:async_hooks";

/** The registered name of the tool a request is made for. It follows each call across awaits, as `client-context.ts` does. */
const toolContext = new AsyncLocalStorage<string>();

/** The tool that is running and can change something, or undefined: outside a tool, and in a read-only one. */
export const currentTool = (): string | undefined => toolContext.getStore();

export function bindTool<A extends unknown[], R>(name: string, handler: (...args: A) => R): (...args: A) => R {
  return (...args: A) => toolContext.run(name, () => handler(...args));
}
