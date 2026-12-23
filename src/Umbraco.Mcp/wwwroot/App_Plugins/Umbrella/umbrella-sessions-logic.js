/**
 * The words and rules of the Sessions tab. No imports, so plain `node` can load and check it.
 *
 * A change is an entry of `GET mcp/sessions/{id}`, a result the answer of `POST mcp/sessions/{id}/undo`.
 * `by` can name the session's own API user (`byIsSession`, on changes and on outcomes), which is never presented as a
 * person.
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

/** What the session did to the item, for example "edited, published" or "document type changed". */
export function whatText(change) {
  const what = change.what ?? [];
  const words = what
    // Moving into the bin is a move too; once is enough.
    .filter((w) => w !== "moved" || !what.includes("trashed"))
    .map((w) => (w === "edited" && SCHEMA_TYPES.includes(change.itemType) ? "changed" : (WHAT_WORDS[w] ?? w)));
  const type = TYPE_LABELS[change.itemType] ?? change.itemType;
  return [type, words.join(", ") || "changed"].filter(Boolean).join(" ");
}

/**
 * Why the change can't be undone as it is, or "" when it can. An `error` (the item couldn't be looked at) wins.
 * Also takes an outcome of an undo.
 */
export function blockText(change) {
  if (change.error) return change.error;
  const person = change.by && !change.byIsSession ? change.by : null;
  switch (change.block) {
    case undefined:
    case null:
    case "none":
      return "";
    case "editedSince":
      return person ? `Edited since by ${person}` : "Changed since this session";
    case "editedInBetween":
      return person ? `Also edited by ${person} during the session` : "Changed by something else during the session";
    case "holdsOthersItems":
      return `Contains items from others${person ? ` (${person})` : ""}. Move them first.`;
    case "alreadyUndone": {
      const by = change.undoneBy ?? change.by;
      return by ? `Already undone by ${by}` : "Already undone";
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

/** What undoing the item does to the live site, for its row; "" when nothing, or when it can't be undone at all. */
export function liveText(change) {
  if (!canUndo(change) && !canForceUndo(change)) return "";
  if (change.live === "goesOffline") return "Undo takes it offline";
  if (change.live === "goesLive") return "Undo puts it live again";
  return "";
}

/** Whether there can be anything to compare: there is no snapshot of a created or a deleted item. */
export const canCompare = (change) =>
  ["document", "element", "media"].includes(change.itemType) &&
  !(change.what ?? []).some((w) => w === "created" || w === "deleted") &&
  change.block !== "deleted" &&
  change.block !== "tooLarge";

/**
 * What "Undo session" would do: the names it undoes and skips (with why), and the names that go live or offline.
 * `ids` are the changes to send, only the ones listed as undone, and `left` the skipped changes themselves, for the
 * result. Changes that are undone already are left out.
 */
export function undoSummary(changes) {
  const summary = { ids: [], left: [], undo: [], skip: [], goesLive: [], goesOffline: [] };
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
    if (change.live === "goesLive") summary.goesLive.push(name);
    if (change.live === "goesOffline") summary.goesOffline.push(name);
  }
  return summary;
}

/** The question before "Undo anyway". */
export function forceText(change) {
  return change.by && !change.byIsSession
    ? `${change.by}'s changes to ${itemName(change)} will be lost. Undo anyway?`
    : `${itemName(change)} has changed since this session, and those changes will be lost. Undo anyway?`;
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
