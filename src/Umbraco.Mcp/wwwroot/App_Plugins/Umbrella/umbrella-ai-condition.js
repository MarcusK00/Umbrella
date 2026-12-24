import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { UmbConditionBase } from "@umbraco-cms/backoffice/extension-registry";
import { chatAllowedOnce } from "./umbrella-ai-allowed.js";

/** Whether the signed-in person gets the chat on this site: never on a live one, and not when somebody switched them off. */
export class UmbrellaAiAllowedCondition extends UmbConditionBase {
  constructor(host, args) {
    super(host, args);
    this.consumeContext(UMB_AUTH_CONTEXT, async (auth) => {
      if (!auth) return;
      this.permitted = await chatAllowedOnce(auth);
    });
  }
}

export { UmbrellaAiAllowedCondition as api };
