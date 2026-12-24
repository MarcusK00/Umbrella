/**
 * The words and rules of the Sessions tab. No imports, so plain `node` can load and check it.
 *
 * A session is an item of `GET mcp/sessions`, a change an entry of `GET mcp/sessions/{id}`, a result the answer of
 * `POST mcp/sessions/{id}/undo`, a difference one of `GET mcp/sessions/{id}/changes/{changeId}`.
 * `by` can name the session's own API user (`byIsSession`, on changes and on outcomes), which is never presented as a
 * person. `laterBy` (with `laterByIsSession`) is who wrote the item last, where `by` only says who edited it during the
 * session: null when it wasn't written since, empty for a writer without a name. An older server sends none of the
 * `later` fields, and `live` as one word instead of a list.
 * A "tool" change is what a product's tools did to an item (`product`, `tools`), and an "ask" a request from the page that the
 * AI says it finished (`page`, `answer`). Both are only listed.
 */

const TYPE_LABELS = {
  document: "",
  element: "element",
  media: "media",
  documentType: "document type",
  mediaType: "media type",
  dataType: "data type",
  template: "template",
  dictionaryItem: "dictionary item",
  elementFolder: "folder",
  tool: "",
};

/** Kinds without content of their own: "edited" says "changed" there. */
const SCHEMA_TYPES = ["documentType", "mediaType", "dataType", "template", "dictionaryItem"];

const WHAT_WORDS = {
  created: "created",
  edited: "edited",
  published: "published",
  unpublished: "unpublished",
  moved: "moved",
  trashed: "moved to recycle bin",
  deleted: "deleted permanently",
};

const BLOCK_TEXTS = {
  parentGone: "Its old parent is gone",
  notSupported: "Can't be undone here",
  tooLarge: "Too large to undo",
  deleted: "Deleted permanently",
  noPermission: "You don't have permission",
};

/** The name to show for a change or an undo outcome. */
export const itemName = (item) => item.name || "(no name)";

/** Whether the change is of a kind that is there to be read, never to be undone; nothing is wrong with it then. */
export const isListedOnly = (change) => change.itemType === "tool" || change.itemType === "ask";

/** What the AI says it did about a request, "" for anything else. The site can't check it, so it says whose words they are. */
export const answerText = (change) => (change.itemType === "ask" && change.answer ? `The AI says: ${change.answer}` : "");

/**
 * What the session did to the item, for example "edited, published", "document type changed", "Umbraco Forms: create form"
 * or "asked on /about".
 */
export function whatText(change) {
  if (change.itemType === "ask") return `asked on ${change.page || "the site"}`;
  if (change.itemType === "tool" && change.tools?.length) {
    return `${change.product}: ${change.tools.map((tool) => tool.replaceAll("-", " ")).join(", ")}`;
  }
  const what = change.what ?? [];
  const words = what
    // Moving into the bin is a move too; once is enough.
    .filter((w) => w !== "moved" || !what.includes("trashed"))
    .map((w) => (w === "edited" && SCHEMA_TYPES.includes(change.itemType) ? "changed" : (WHAT_WORDS[w] ?? w)));
  const type = TYPE_LABELS[change.itemType] ?? change.itemType;
  return [type, words.join(", ") || "changed"].filter(Boolean).join(" ");
}

/** The name, when it is a person's to show: not the session's own API user, and not empty. */
const person = (name, isSession) => (name && !isSession ? name : null);

// Somebody else edited during the session, and maybe the item was written again after it.
function inBetweenText(change) {
  const during = person(change.by, change.byIsSession);
  const start = during ? `Also edited by ${during}` : "Changed by something else";
  if (change.laterBy == null) return `${start} during the session`;
  const later = person(change.laterBy, change.laterByIsSession);
  if (!later) return during ? `${start} during the session, and changed again since` : `${start} during and since the session`;
  return later === during ? `${start}, during the session and since` : `${start} during the session, and since by ${later}`;
}

/**
 * Why the change can't be undone as it is, or "" when it can. An `error` (the item couldn't be looked at) wins.
 * Also takes an outcome of an undo.
 */
export function blockText(change) {
  if (change.error) return change.error;
  const by = person(change.by, change.byIsSession);
  switch (change.block) {
    case undefined:
    case null:
    case "none":
      return "";
    case "editedSince":
      return by ? `Edited since by ${by}` : "Changed since this session";
    case "editedInBetween":
      return inBetweenText(change);
    case "holdsOthersItems":
      return `Contains items from others${by ? ` (${by})` : ""}. Move them first.`;
    case "alreadyUndone": {
      const undoneBy = change.undoneBy ?? change.by;
      return undoneBy ? `Already undone by ${undoneBy}` : "Already undone";
    }
    default:
      return BLOCK_TEXTS[change.block] ?? "Can't be undone";
  }
}

export const isUndone = (change) => Boolean(change.undoneAt);

/** Whether a plain "Undo" is offered. */
export const canUndo = (change) => !isUndone(change) && !change.error && change.block === "none";

/** Whether "Undo anyway" is offered. */
export const canForceUndo = (change) => !isUndone(change) && !change.error && change.canForce === true;

/** What undoing does to the live site: "goesLive", "goesOffline" and "changesPublished". */
const effects = (change) => [].concat(change.live ?? []);

// The same as words, for example "takes it offline"; "" when nothing. With languages it can be several things at once.
function effectText(change, makes) {
  const live = effects(change);
  const on = live.includes("goesLive");
  const off = live.includes("goesOffline");
  const changes = live.includes("changesPublished");
  const parts = [];
  if (on && off) parts.push(`${makes} some languages live again`, "takes others offline");
  else if (on) parts.push(`${makes} ${changes ? "a language" : "it"} live again`);
  else if (off) parts.push(`takes ${changes ? "a language" : "it"} offline`);
  if (changes) parts.push(`changes the published ${change.itemType === "element" ? "element" : "page"}`);
  return parts.length > 1 ? `${parts.slice(0, -1).join(", ")} and ${parts.at(-1)}` : (parts[0] ?? "");
}

/** What undoing the item does to the live site, for its row; "" when nothing, or when it can't be undone at all. */
export function liveText(change) {
  if (!canUndo(change) && !canForceUndo(change)) return "";
  const effect = effectText(change, "puts");
  return effect && `Undo ${effect}`;
}

/** What "Undo anyway" does to the live site, as a sentence for its question; "" when nothing. */
export function forceLiveText(change) {
  const effect = effectText(change, "makes");
  return effect && `This ${effect}.`;
}

/** Whether there can be anything to compare: there is no snapshot of a created or a deleted item. */
export const canCompare = (change) =>
  ["document", "element", "media"].includes(change.itemType) &&
  !(change.what ?? []).some((w) => w === "created" || w === "deleted") &&
  change.block !== "deleted" &&
  change.block !== "tooLarge";

/**
 * What "Undo session" would do: the names it undoes and skips (with why), and the names that go live, go offline or get
 * an earlier published version back. A name can be in more than one of the last three.
 * `ids` are the changes to send, only the ones listed as undone, and `left` the skipped changes themselves, for the
 * result. Changes that are undone already are left out.
 */
export function undoSummary(changes) {
  const summary = { ids: [], left: [], undo: [], skip: [], goesLive: [], goesOffline: [], changesPublished: [] };
  for (const change of changes) {
    if (isUndone(change)) continue;
    const name = itemName(change);
    if (!canUndo(change)) {
      summary.skip.push({ name, reason: blockText(change) });
      summary.left.push(change);
      continue;
    }
    summary.ids.push(change.id);
    summary.undo.push(name);
    for (const effect of ["goesLive", "goesOffline", "changesPublished"]) {
      if (effects(change).includes(effect)) summary[effect].push(name);
    }
  }
  return summary;
}

// Whose work the undo overwrites. Only the last writer is known, so more may have been written since the session.
function lostText(change) {
  const name = itemName(change);
  const by = person(change.by, change.byIsSession);
  const others = "Any other changes since this session are lost too.";
  if (change.block === "editedSince" && by) return `${by}'s changes to ${name} will be lost. ${others}`;

  const later = change.block === "editedInBetween" ? person(change.laterBy, change.laterByIsSession) : null;
  if (later && by) {
    const whose = later === by ? `${by}'s` : `${by}'s and ${later}'s`;
    return `${whose} changes to ${name} will be lost. ${others}`;
  }
  if (later) return `${later}'s changes to ${name} will be lost, and so will other changes made to it during and since the session.`;
  if (!by) return `${name} has changed since this session, and those changes will be lost.`;
  const again = change.laterBy == null ? "." : ", and it has changed again since.";
  return `${by}'s changes to ${name} will be lost${again}`;
}

/** The question before "Undo anyway". */
export function forceText(change) {
  return `${lostText(change)} Undo anyway?`;
}

/** "22 undone, 1 skipped". */
export function resultText(result) {
  const undone = result?.undone?.length ?? 0;
  const skipped = result?.skipped?.length ?? 0;
  const failed = result?.failed?.length ?? 0;
  if (undone + skipped + failed === 0) return "Nothing was undone";
  return [`${undone} undone`, skipped && `${skipped} skipped`, failed && `${failed} failed`].filter(Boolean).join(", ");
}

/**
 * What an undo result has to say beyond the count: each item that was skipped or failed with why, and each undone item
 * that was not put back in full or had an error afterwards.
 */
export function resultDetails(result) {
  const line = (outcome, reason) => ({ name: itemName(outcome), reason });
  return {
    skipped: (result?.skipped ?? []).map((o) => line(o, blockText(o) || "Skipped")),
    failed: (result?.failed ?? []).map((o) => line(o, o.error || "Failed")),
    notes: (result?.undone ?? [])
      .filter((o) => o.error || o.skippedProperties?.length)
      .map((o) =>
        line(
          o,
          [o.error, o.skippedProperties?.length ? `Not restored: ${o.skippedProperties.join(", ")}` : null]
            .filter(Boolean)
            .join(" "),
        ),
      ),
  };
}

/** A session's time span from two formatted dates ("DD-MM-YYYY HH:mm"), without repeating the day. */
export function rangeText(first, last) {
  if (first === last) return first;
  const [firstDay] = first.split(" ");
  const [lastDay, lastTime] = last.split(" ");
  return firstDay === lastDay ? `${first}–${lastTime}` : `${first} – ${last}`;
}

export const countText = (n) => `${n} ${n === 1 ? "change" : "changes"}`;

/** "4 changes, 2 can be undone", above an open session's changes. */
export function summaryText(changes) {
  const undoable = undoSummary(changes).ids.length;
  return undoable
    ? `${countText(changes.length)}, ${undoable} can be undone`
    : `${countText(changes.length)}. Nothing here can be undone.`;
}

/** The given names of what a session changed, all of them; "" when it has none. */
export const namesText = (session) => (session.names ?? []).join(", ");

/** A row's title: what was changed, "Home, News + 2 more"; without any name, the number of changes. */
export function titleText(session) {
  const names = session.names ?? [];
  if (!names.length) return countText(session.changes);
  const more = (session.items ?? names.length) - names.length;
  return more > 0 ? `${namesText(session)} + ${more} more` : namesText(session);
}

const pad = (n) => String(n).padStart(2, "0");
const sameDay = (a, b) => a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();

/** The heading over a day's sessions: "Today", "Yesterday", else DD-MM-YYYY, in the browser's time zone. */
export function dayHeading(date, now) {
  if (sameDay(date, now)) return "Today";
  if (sameDay(date, new Date(now.getFullYear(), now.getMonth(), now.getDate() - 1))) return "Yesterday";
  return `${pad(date.getDate())}-${pad(date.getMonth() + 1)}-${date.getFullYear()}`;
}

/** The list's sessions, newest first as they come, under the day of their last change. */
export function groupByDay(sessions, now) {
  const groups = [];
  for (const session of sessions) {
    const day = dayHeading(new Date(session.lastChange), now);
    if (groups.at(-1)?.day !== day) groups.push({ day, sessions: [] });
    groups.at(-1).sessions.push(session);
  }
  return groups;
}

/** A row's time from two formatted dates; the day is in the heading, except for a session over midnight. */
export function timeText(first, last) {
  const [firstDay, firstTime] = first.split(" ");
  const [lastDay, lastTime] = last.split(" ");
  if (firstDay !== lastDay) return rangeText(first, last);
  return firstTime === lastTime ? firstTime : `${firstTime}–${lastTime}`;
}

// Everything that tells two differences apart. A shortened value can differ past the cut, so it matches nothing.
const differenceKey = (d) =>
  d.truncated ? null : JSON.stringify([d.field, d.isProperty, d.culture, d.segment, d.before, d.now]);

/**
 * A comparison's differences under their headlines: the draft's and the published version's apart, or once when both
 * differ in exactly the same way.
 */
export function comparisonGroups(differences) {
  const draft = differences.filter((d) => d.part === "draft");
  const published = differences.filter((d) => d.part === "published");
  const keys = new Set(published.map(differenceKey));
  const same =
    draft.length > 0 &&
    draft.length === published.length &&
    draft.every((d) => differenceKey(d) !== null && keys.has(differenceKey(d)));
  if (same) return [{ headline: "Draft and published version", differences: draft }];
  return [
    { headline: "Draft", differences: draft },
    { headline: "Published version", differences: published },
  ].filter((g) => g.differences.length);
}
