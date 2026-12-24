import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { UMB_DOCUMENT_WORKSPACE_CONTEXT } from "@umbraco-cms/backoffice/document";
import { UMB_NOTIFICATION_CONTEXT } from "@umbraco-cms/backoffice/notification";
import { UmbWorkspaceActionMenuItemBase } from "@umbraco-cms/backoffice/workspace";
import { openInChat } from "./umbrella-ai-open.js";

/**
 * "Open in Umbrella AI", in the menu of Save and preview in the content editor. Umbraco makes the heaviest item of that menu
 * the button itself, and its own has weight 100, so the weight in `umbraco-package.json` stays below that.
 */
export class UmbrellaAiMenuItem extends UmbWorkspaceActionMenuItemBase {
  async execute() {
    const problem = await openInChat(async () => {
      const [auth, workspace] = await Promise.all([
        this.getContext(UMB_AUTH_CONTEXT),
        this.getContext(UMB_DOCUMENT_WORKSPACE_CONTEXT),
      ]);
      return {
        auth,
        documentKey: workspace.getUnique(),
        culture: workspace.splitView.getActiveVariants()[0]?.culture ?? null,
      };
    });
    if (!problem) return;
    const notifications = await this.getContext(UMB_NOTIFICATION_CONTEXT);
    notifications?.peek("warning", { data: { message: problem } });
  }
}

export { UmbrellaAiMenuItem as api };
