/**
 * What an answer changed on the page. The page is compared with itself as the site sends it, section by section, so only
 * a changed section has to be replaced.
 */
import { readSections } from "./umbrella-mark-logic.js";

/** Ids that are new on every load: Umbraco Forms gives each form and field one. */
const IDS = /[0-9a-f]{8}-?(?:[0-9a-f]{4}-?){3}[0-9a-f]{12}/gi;

/** Nothing here loads a picture or starts a component, as it would in a copy made in the page itself. */
const still = document.implementation.createHTMLDocument("");

/** The HTML of some nodes without what differs on every load, and with only the start of the sections inside. */
function htmlOf(nodes) {
  const box = still.createElement("div");
  for (const node of nodes) box.append(still.importNode(node, true));
  for (const section of readSections(box)) {
    if (section.parent) continue;
    while (section.start.nextSibling !== section.end) section.start.nextSibling.remove();
  }
  box.querySelectorAll("script[data-umbrella-page]").forEach((script) => script.remove());
  box.querySelectorAll("input[type=hidden]").forEach((input) => input.removeAttribute("value"));
  box.querySelectorAll("[nonce]").forEach((element) => element.removeAttribute("nonce"));
  // The comments of the sections hold ids too, and those do count.
  return box.innerHTML.split(/(<!--umb [^>]*-->)/).map((part, i) => (i % 2 ? part : part.replace(IDS, "#"))).join("").replace(/\s+/g, " ");
}

function nodesOf(section) {
  const nodes = [];
  for (let node = section.start.nextSibling; node !== section.end; node = node.nextSibling) nodes.push(node);
  return nodes;
}

const sectionHtml = (section) => htmlOf(nodesOf(section));

const SHEET = "link[rel~=stylesheet]";

function restOf(page) {
  const sheets = [...page.querySelectorAll(SHEET)].map((link) => link.getAttribute("href"));
  const head = htmlOf([...page.head.childNodes].filter((node) => !node.matches?.(SHEET)));
  return { sheets: sheets.join("\n"), html: head + htmlOf(page.body.childNodes) };
}

/**
 * Compares two fetched pages. `sections` holds the indexes, in `after`, of what changed or is new; `styles` says that a
 * stylesheet has a new address; and with `reload` only loading the page again shows it as it is: something changed
 * outside the sections, a section was added, moved or removed, or a changed one has a script or a form in it. Without
 * `reload` the indexes are the same in both pages, and replacing those sections is enough.
 */
export function changedSections(before, after) {
  const was = readSections(before);
  const is = readSections(after);
  const oldHtml = was.map(sectionHtml);
  const newHtml = is.map(sectionHtml);
  const [oldRest, newRest] = [restOf(before), restOf(after)];
  const styles = oldRest.sheets !== newRest.sheets;
  const same = was.length === is.length && was.every((s, i) => s.key === is[i].key && s.alias === is[i].alias);

  const changed = is.map((section, i) => {
    const at = same ? i : was.findIndex((s) => s.key === section.key);
    return at < 0 || oldHtml[at] !== newHtml[i];
  });
  const sections = is.flatMap((section, i) => {
    if (!changed[i]) return [];
    for (let up = section.parent; up; up = up.parent) if (changed[is.indexOf(up)]) return [];
    return [i];
  });
  const alive = (section) => nodesOf(section).some((node) => node.matches?.("script, form") || node.querySelector?.("script, form"));
  const reload = !same || oldRest.html !== newRest.html || sections.some((i) => alive(was[i]) || alive(is[i]));
  return { sections, styles, reload };
}

/** Whether a section on the page is still as the site sent it, so that no script of the site's has worked on it. */
export function sameSection(section, sent) {
  return sectionHtml(section) === sectionHtml(sent);
}

/** Puts the content of `next`, from a fetched page, in the place of `section`'s. */
export function replaceSection(section, next) {
  const fresh = nodesOf(next).map((node) => document.importNode(node, true));
  nodesOf(section).forEach((node) => node.remove());
  section.end.before(...fresh);
}
