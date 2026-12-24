import { request } from "./umbrella-api.js";
import { managementRequest } from "./umbrella-management-api.js";

/**
 * What the dashboard knows about Point & Ask (marking, in code): who uses it with which connection. People connect
 * themselves, from the chat on the site with a one-time code, so nothing here links anybody.
 * No backoffice imports, so it can be checked with plain node. All of its words for people are in `TEXT`.
 */

export const TEXT = {
  name: "Point & Ask",
  explain: "Whoever uses this connection can point at anything on the site and write what they want. The AI tool makes the change.",
  connect: "To connect, they open the site while signed in to Umbraco, and give the AI tool the sentence from the chat there. Somebody who is connected already chooses Disconnect in that chat first.",
  setting: "Umbraco:Mcp:Marking:Enabled",
  settingHelp: "It is off on this site. Set this to true in appsettings.Development.json, then restart the site:",
};

/**
 * `{ status, me, people }`, or null when it can't be read, which hides it and breaks nothing else. `status` is "on",
 * "off" (only the setting is missing) or "live" (never here). An add-on from before `liveSite` counts as live.
 */
export async function loadMarking(auth) {
  try {
    const [setup, user] = await Promise.all([request(auth, "GET", "marking"), managementRequest(auth, "GET", "user/current")]);
    const status = setup.allowed ? "on" : setup.liveSite === false ? "off" : "live";
    return { status, me: user.id, people: setup.people ?? [] };
  } catch {
    return null;
  }
}

/** Who uses it with this API user: `{ key, name, apiUserKey, apiUserName, enabled, extraRights }`, or null. */
export const markerOf = (marking, apiUserKey) => marking?.people.find((p) => p.apiUserKey === apiUserKey) ?? null;
