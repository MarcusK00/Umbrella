/**
 * How recently an API user's MCP server connected, for the Overview's Connections table. No imports, so plain `node`
 * can load and check it. A new file rather than new exports in `umbrella-access.js`, so a browser holding a cached older
 * module never misses an export.
 */

/** An API user that connected within this many days counts as active; older connections are idle. */
export const ACTIVE_WITHIN_DAYS = 7;

const DAY_MS = 24 * 3600 * 1000;

/**
 * `"active"` (connected within `ACTIVE_WITHIN_DAYS`), `"idle"` (connected before that, or a disabled or locked-out user,
 * which can't connect now however recent its last connection) or `"waiting"` (never connected: a user the New
 * connection flow created, or one without a valid `lastConnected`).
 */
export function activityStatus(user, now = Date.now()) {
  if (user?.connected === false || !user?.lastConnected) return "waiting";
  const at = new Date(user.lastConnected).getTime();
  if (Number.isNaN(at)) return "waiting";
  if (user.state === "disabled" || user.state === "lockedOut") return "idle";
  return now - at <= ACTIVE_WITHIN_DAYS * DAY_MS ? "active" : "idle";
}
