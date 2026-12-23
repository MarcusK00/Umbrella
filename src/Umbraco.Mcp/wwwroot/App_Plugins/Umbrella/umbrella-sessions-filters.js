/**
 * What the Sessions tab counts, filters and links to. No imports, so plain `node` can load and check it.
 *
 * A session is an item of `GET mcp/sessions`, a change an entry of `GET mcp/sessions/{id}`, `hours` the activity of
 * `GET mcp/sessions/summary`. A day is "YYYY-MM-DD" in the browser's time zone.
 */

/** The kinds of change, in the order they are shown; `id` is what the list's `kind` parameter takes. */
export const KINDS = [
  { id: "created", label: "Created", icon: "icon-add" },
  { id: "edited", label: "Edited", icon: "icon-edit" },
  { id: "published", label: "Published or unpublished", icon: "icon-globe" },
  { id: "moved", label: "Moved or deleted", icon: "icon-trash" },
];

/** What the list's `status` parameter takes, from what is stored. */
export const STATUSES = [
  { value: "", name: "All" },
  { value: "notUndone", name: "Not undone" },
  { value: "partlyUndone", name: "Partly undone" },
  { value: "undone", name: "Undone" },
];

export const NO_FILTERS = Object.freeze({ userKey: "", client: "", kind: "", status: "", search: "", day: "" });

export const isFiltered = (filters) => Object.values(filters).some((value) => value !== "");

/** The kinds a session has changes of, each with how many. */
export const kindsIn = (kinds) => KINDS.map((k) => ({ ...k, count: kinds?.[k.id] ?? 0 })).filter((k) => k.count > 0);

/** "1 created, 2 edited". */
export const kindsText = (kinds) =>
  kindsIn(kinds)
    .map((k) => `${k.count} ${k.label.toLowerCase()}`)
    .join(", ");

/** "Undone", "2 of 4 undone" or "". */
export function undoneText(session) {
  if (!session.undone) return "";
  return session.undone >= session.changes ? "Undone" : `${session.undone} of ${session.changes} undone`;
}

/** The kind that stands for a change where one colour and icon are shown; "" when it is of none of them. */
export function changeKind(change) {
  const what = change.what ?? [];
  if (what.includes("created")) return "created";
  if (["moved", "trashed", "deleted"].some((w) => what.includes(w))) return "moved";
  if (what.includes("edited")) return "edited";
  return what.includes("published") || what.includes("unpublished") ? "published" : "";
}

const WORKSPACES = {
  document: "section/content/workspace/document/edit/",
  element: "section/library/workspace/element/edit/",
  media: "section/media/workspace/media/edit/",
};

/** The item's page in the backoffice, relative to its base; null when it has none or is gone for good. */
export function openPath(change) {
  const workspace = WORKSPACES[change.itemType];
  const gone = change.error || change.block === "deleted" || (change.what ?? []).includes("deleted");
  return workspace && !gone ? workspace + encodeURIComponent(change.itemKey) : null;
}

const pad = (n) => String(n).padStart(2, "0");
const dayKey = (date) => `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;

/** "DD-MM-YYYY" of a day. */
export const dayName = (key) => key.split("-").reverse().join("-");

/** The query of one page of the list; a day becomes the instants it starts and ends here. */
export function listQuery(filters, skip, take) {
  const query = new URLSearchParams({ skip, take });
  for (const key of ["userKey", "client", "kind", "status"]) {
    if (filters[key]) query.set(key, filters[key]);
  }
  if (filters.search.trim()) query.set("search", filters.search.trim());
  if (filters.day) {
    const [year, month, day] = filters.day.split("-").map(Number);
    query.set("from", new Date(year, month - 1, day).toISOString());
    query.set("to", new Date(year, month - 1, day + 1).toISOString());
  }
  return query.toString();
}

/** The filters in use, to show and take off again: `{ key, name, label }`, `name` what the filter is about. */
export function activeFilters(filters, userName) {
  return [
    ["kind", "Change", KINDS.find((k) => k.id === filters.kind)?.label],
    ["day", "Day", filters.day && dayName(filters.day)],
    ["search", "Search", filters.search.trim() && `“${filters.search.trim()}”`],
    ["userKey", "API user", filters.userKey && (userName || "Selected API user")],
    ["client", "AI tool", filters.client],
    ["status", "Status", filters.status && STATUSES.find((s) => s.value === filters.status)?.name],
  ]
    .filter(([, , label]) => label)
    .map(([key, name, label]) => ({ key, name, label }));
}

const plural = (n, word) => `${n} ${word}${n === 1 ? "" : "s"}`;

export const matchText = (n) => plural(n, "session");

/**
 * One entry per day of the kept period, at most the last 30, oldest first: its changes and sessions, its share of the
 * busiest day, what it is called and the number under its bar.
 */
export function activityDays(hours, now, retentionDays) {
  const count = Math.max(1, Math.min(30, retentionDays));
  const days = Array.from({ length: count }, (_, i) => {
    const date = new Date(now.getFullYear(), now.getMonth(), now.getDate() - (count - 1 - i));
    return { key: dayKey(date), changes: 0, sessions: new Set(), tick: String(date.getDate()) };
  });
  const byKey = new Map(days.map((day) => [day.key, day]));
  for (const hour of hours) {
    const day = byKey.get(dayKey(new Date(hour.hour)));
    if (!day) continue;
    day.changes += hour.changes;
    for (const session of hour.sessions) day.sessions.add(session);
  }
  const most = Math.max(1, ...days.map((day) => day.changes));
  return days.map(({ key, changes, sessions, tick }) => ({
    key,
    changes,
    sessions: sessions.size,
    share: changes / most,
    label: changes
      ? `${dayName(key)}: ${plural(sessions.size, "session")}, ${plural(changes, "change")}`
      : `${dayName(key)}: no changes`,
    tick,
  }));
}

/** "12 AI sessions in the last 14 days". */
export const sessionsHeadline = ({ sessions, retentionDays }) =>
  `${plural(sessions, "AI session")} in the last ${retentionDays === 1 ? "day" : `${retentionDays} days`}`;
