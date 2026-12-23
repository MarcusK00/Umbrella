/**
 * Shows an answer on the page: replaces the sections it changed, loads a changed stylesheet again, or loads the whole
 * page again at the same place when nothing less will do.
 */
import { contentOf, readSections } from "./umbrella-mark-logic.js";
import { changedSections, replaceSection, sameSection } from "./umbrella-mark-changes.js";
import { thisTab } from "./umbrella-mark-store.js";

const RETURN = "return";

/** The page as the site sends it now, or null when it isn't there any more. */
async function fetchPage() {
  try {
    const response = await fetch(location.pathname + location.search, {
      headers: { Accept: "text/html" },
      credentials: "same-origin",
      cache: "no-store",
      signal: AbortSignal.timeout(30_000),
    });
    if (!response.ok || response.redirected) return null;
    return new DOMParser().parseFromString(await response.text(), "text/html");
  } catch {
    return null;
  }
}

const ownSheets = () =>
  [...document.querySelectorAll("link[rel~=stylesheet][href]")].filter((link) => new URL(link.href).origin === location.origin);

/** The text of each stylesheet of the site's own, by address without the query. A change in a file has no new address. */
async function readSheets() {
  const texts = await Promise.all(ownSheets().map(async (link) => {
    const text = await fetch(link.href, { cache: "no-cache" }).then((r) => (r.ok ? r.text() : null)).catch(() => null);
    return [new URL(link.href).pathname, text];
  }));
  return new Map(texts);
}

/** Loads a stylesheet again next to the old one, which goes when the new one works, so the page never stands bare. */
function reloadSheet(link, href) {
  const fresh = link.cloneNode();
  const url = new URL(href, location.href);
  url.searchParams.set("umbrella", Date.now());
  fresh.href = url;
  fresh.addEventListener("load", () => link.remove(), { once: true });
  fresh.addEventListener("error", () => fresh.remove(), { once: true });
  link.after(fresh);
}

export class PageRefresh {
  #before = null;

  /** Keeps the page as it is now, to compare with after an answer. Once per page is enough. */
  remember() {
    this.#before ??= Promise.all([fetchPage(), readSheets()]).then(([page, sheets]) => {
      if (!page) this.#before = null;
      return page && { page, sheets };
    });
    return this.#before;
  }

  /** What changed since then: null when nothing did, else something for `show`. */
  async check() {
    const before = await this.remember();
    const [page, sheets] = await Promise.all([fetchPage(), readSheets()]);
    if (!before || !page) return null;
    const change = changedSections(before.page, page);
    // An @import is only seen by loading the sheet that has it.
    const changedSheets = [...sheets].filter(([path, text]) => text !== null && (text !== before.sheets.get(path) || text.includes("@import")));
    const reload = change.reload || !this.#untouched(before.page, change.sections);
    if (!reload && !change.styles && !change.sections.length && !changedSheets.length) return null;
    return { reload, sections: change.sections, page, sheets, changedSheets: changedSheets.map(([path]) => path) };
  }

  /** Shows a change. Gives the sections that are new on the page, unless it loads the page again. */
  show({ reload, sections, page, sheets, changedSheets }) {
    const next = readSections(page);
    if (reload) {
      const keys = sections.map((i) => next[i].key);
      thisTab.set(RETURN, { url: location.pathname + location.search, y: window.scrollY, keys });
      location.reload();
      return [];
    }
    const addresses = new Map([...page.querySelectorAll("link[rel~=stylesheet][href]")].map((link) => {
      const href = link.getAttribute("href");
      return [new URL(href, location.href).pathname, href];
    }));
    for (const link of ownSheets()) {
      const { pathname } = new URL(link.href);
      if (changedSheets.includes(pathname) && addresses.has(pathname)) reloadSheet(link, addresses.get(pathname));
    }
    const live = readSections(document);
    for (const i of sections) replaceSection(live[i], next[i]);
    this.#before = Promise.resolve({ page, sheets });
    return sections.map((i) => live[i]);
  }

  /** Goes back to where the page was before it was loaded again. Gives the keys of the sections that changed. */
  static back() {
    const saved = thisTab.get(RETURN, null);
    thisTab.set(RETURN, null);
    if (saved?.url !== location.pathname + location.search) return [];
    const scroll = () => window.scrollTo({ top: saved.y, behavior: "instant" });
    scroll();
    if (document.readyState !== "complete") window.addEventListener("load", scroll, { once: true });
    return saved.keys;
  }

  /** Whether the sections on the page, and those inside them, are as the site sent them. */
  #untouched(before, changed) {
    const live = readSections(document);
    const sent = readSections(before);
    if (live.length !== sent.length || live.some((s, i) => s.key !== sent[i].key)) return !changed.length;
    const inside = (section, outer) => {
      for (let up = section; up; up = up.parent) if (up === outer) return true;
      return false;
    };
    return changed.every((c) => sent.every((s, i) => !inside(s, sent[c]) || sameSection(live[i], s)));
  }
}

/** Whether somebody has filled in something on the page that would be lost by loading it again. */
export const typedOnPage = () =>
  [...document.querySelectorAll("input, textarea")].some((field) =>
    /^(checkbox|radio)$/.test(field.type) ? field.checked !== field.defaultChecked : field.type !== "hidden" && field.value !== field.defaultValue);

/** The visible part of a section, to bring in softly. */
export const softly = (section) =>
  contentOf(section).forEach((element) => element.animate([{ opacity: 0.25 }, { opacity: 1 }], { duration: 200 }));
