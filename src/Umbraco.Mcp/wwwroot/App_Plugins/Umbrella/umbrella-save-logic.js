// What Tool Permissions saves. No backoffice imports, so it can be checked with plain node.
// A new module rather than new exports in umbrella-tool-logic.js: a browser can keep an old cached copy of a released
// module, and an import of a name it lacks leaves the dashboard blank (CLAUDE.md, "Dashboard caching").

/**
 * The switched-off group names to save: the groups the shown catalogue lists, in its order, then the ones it doesn't
 * list, sorted. A catalogue lacks a group when the server that reported it is older or never loaded it; dropping the
 * name would switch the group back on once a server reports it.
 * @param {string[] | null | undefined} listed The group names of the shown catalogue, or nothing when there is none.
 * @param {Iterable<string>} disabled The switched-off group names being edited.
 * @returns {string[]}
 */
export function disabledGroupNames(listed, disabled) {
  const off = new Set(disabled);
  const known = (listed ?? []).filter((name) => off.has(name));
  const shown = new Set(known);
  return [...known, ...[...off].filter((name) => !shown.has(name)).sort()];
}

/**
 * The switched-off tool names to save, sorted, all of them. A report lists only the tools its API user may use (the CMS
 * delete tools need the Delete permission), so a name no report lists may still be a tool another user gets.
 * @param {Iterable<string> | null | undefined} disabled
 * @returns {string[]}
 */
export function disabledToolNames(disabled) {
  return [...new Set(disabled ?? [])].sort();
}
