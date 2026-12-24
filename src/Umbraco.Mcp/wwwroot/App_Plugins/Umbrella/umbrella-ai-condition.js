import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { UmbConditionBase } from "@umbraco-cms/backoffice/extension-registry";
import { request } from "./umbrella-api.js";

/** Asked once per page load, however many pages are opened in the content editor. */
let allowed;

const ask = (auth) =>
  request(auth, "GET", "umbrella-ai/requests").then(
    ({ state }) => state === "ready" || state === "notLinked",
    () => false,
  );

/** Whether the signed-in person gets the chat on this site: never on a live one, and not when somebody switched them off. */
export class UmbrellaAiAllowedCondition extends UmbConditionBase {
  constructor(host, args) {
    super(host, args);
    this.consumeContext(UMB_AUTH_CONTEXT, async (auth) => {
      if (!auth) return;
      allowed ??= ask(auth);
      this.permitted = await allowed;
    });
  }
}

export { UmbrellaAiAllowedCondition as api };
