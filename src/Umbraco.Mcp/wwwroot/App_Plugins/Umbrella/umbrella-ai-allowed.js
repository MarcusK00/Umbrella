import { request } from "./umbrella-api.js";

/**
 * Whether the signed-in person gets the Umbrella AI chat on this site. The site answers it as it does for the chat itself:
 * never on a live site, and not when somebody switched the person off. No backoffice imports, so plain `node` can check it.
 */

const ask = async (auth) => {
  const { state } = await request(auth, "GET", "umbrella-ai/requests");
  return state === "ready" || state === "notLinked";
};

/** Asks now. No when it can't be read. */
export const chatAllowed = (auth) => ask(auth).catch(() => false);

let kept = null;

/** Asks once per page load. A check that fails says no for now, and the next caller asks again. */
export function chatAllowedOnce(auth) {
  kept ??= ask(auth).catch(() => {
    kept = null;
    return false;
  });
  return kept;
}
