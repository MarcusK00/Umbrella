import { request } from "./umbrella-api.js";
import { managementRequest } from "./umbrella-management-api.js";

/**
 * What the dashboard knows about Umbrella AI: who uses it with which connection. People connect
 * themselves, from the chat on the site with a one-time code, so nothing here links anybody.
 * No backoffice imports, so it can be checked with plain node.
 */

export const TEXT = {
  name: "Umbrella AI",
};

/**
 * `{ status, me, people }`, or null when it can't be read, which hides it and breaks nothing else. `status` is "on",
 * "off" (only the setting is missing) or "live" (never here). An add-on from before `liveSite` counts as live.
 */
export async function loadUmbrellaAi(auth) {
  try {
    const [setup, user] = await Promise.all([request(auth, "GET", "umbrella-ai"), managementRequest(auth, "GET", "user/current")]);
    const status = setup.allowed ? "on" : setup.liveSite === false ? "off" : "live";
    return { status, me: user.id, people: setup.people ?? [] };
  } catch {
    return null;
  }
}

/** Who uses it with this API user: `{ key, name, apiUserKey, apiUserName, enabled, extraRights }`, or null. */
export const askerOf = (setup, apiUserKey) => setup?.people.find((p) => p.apiUserKey === apiUserKey) ?? null;
