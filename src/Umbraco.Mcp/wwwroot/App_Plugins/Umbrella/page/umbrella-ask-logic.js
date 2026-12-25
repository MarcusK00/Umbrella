/**
 * Finding, naming and describing places on a page of the site. It has no state, so it can be tested alone.
 *
 * A section is a block the site drew between two comments, `<!--umb <key> <type alias>-->` and `<!--/umb-->`, which the
 * add-on writes for a person who may use Umbrella AI: `{ key, alias, start, end, parent }`.
 *
 * A target is what somebody points at:
 * - `{ kind: "element", element, section }`, where `section` is set when the whole section is meant,
 * - `{ kind: "gap", before, after }`, the empty spot below the section `before` and above the section `after`,
 * - `{ kind: "area", element, sections, rect }`, with `rect` in page coordinates,
 * - `{ kind: "page" }`.
 */

import { htmlOf, nearby, wordsOf } from "./umbrella-ask-nearby.js";

const START = /^umb ([0-9a-f-]{36}) (\S+)$/i;
const END = "/umb";
const UNSEEN = /^(SCRIPT|STYLE|LINK|META|TEMPLATE|NOSCRIPT)$/;

const MAX_TEXT = 200;
const MAX_ATTRIBUTE = 500;
const MAX_CONTAINS = 20;
const MAX_STEPS = 5;

const FIELD = ".umbraco-forms-field, .form-group, .form-field";
const CONTROL = "input:not([type=hidden]), textarea, select";

/** Elements that are part of a text or a drawing: a click on one means what it is in. */
const INLINE = /^(B|I|EM|STRONG|SPAN|SMALL|SUP|SUB|BR|MARK|ABBR|LABEL|TIME)$/;

const NAMES = {
  H1: "Heading", H2: "Heading", H3: "Heading", H4: "Heading", H5: "Heading", H6: "Heading", P: "Text", LI: "List item",
  UL: "List", OL: "List", IMG: "Picture", PICTURE: "Picture", FIGURE: "Picture", VIDEO: "Video", IFRAME: "Frame",
  FORM: "Form", NAV: "Menu", HEADER: "Header", FOOTER: "Footer", BUTTON: "Button", A: "Link", INPUT: "Field",
  TEXTAREA: "Field", SELECT: "Field", PRE: "Code", CODE: "Code", TABLE: "Table", BLOCKQUOTE: "Quote", SVG: "Icon",
};

/** The ones an AI needs to suggest sensible sliders. */
const STYLES = [
  "font-family", "font-size", "font-weight", "line-height", "letter-spacing", "text-align", "color", "background-color",
  "padding", "margin", "border-radius", "display", "width",
];

// ---- Sections

/** The sections under `root`, in page order. A start without an end is left out, as are its and other stray comments. */
export function readSections(root) {
  const walker = (root.ownerDocument ?? root).createTreeWalker(root, NodeFilter.SHOW_COMMENT);
  const all = [];
  const open = [];
  while (walker.nextNode()) {
    const comment = walker.currentNode;
    const start = START.exec(comment.data);
    if (start) {
      const section = { key: start[1].toLowerCase(), alias: start[2], start: comment, end: null, outer: open.at(-1) ?? null };
      open.push(section);
      all.push(section);
    } else if (comment.data === END) {
      // A view with unbalanced HTML can put its end somewhere else. Then there is no telling what belongs to it.
      const at = open.findLastIndex((s) => s.start.parentNode === comment.parentNode);
      if (at >= 0) {
        open[at].end = comment;
        open.length = at;
      }
    }
  }
  const whole = all.filter((s) => s.end);
  for (const section of whole) {
    let parent = section.outer;
    while (parent && !parent.end) parent = parent.outer;
    section.parent = parent;
  }
  for (const section of whole) delete section.outer;
  return whole;
}

/** The elements directly in a section that can be seen. */
export function contentOf(section) {
  const found = [];
  for (let node = section.start.nextSibling; node && node !== section.end; node = node.nextSibling) {
    if (node.nodeType === Node.ELEMENT_NODE && !UNSEEN.test(node.tagName)) found.push(node);
  }
  return found;
}

/** The innermost section that holds `node`, or null. */
export function sectionOf(node, sections) {
  return sections.findLast((s) =>
    s.start.compareDocumentPosition(node) & Node.DOCUMENT_POSITION_FOLLOWING
    && s.end.compareDocumentPosition(node) & Node.DOCUMENT_POSITION_PRECEDING) ?? null;
}

/** Where a section is in the window. */
export function sectionRect(section) {
  const range = section.start.ownerDocument.createRange();
  range.setStartAfter(section.start);
  range.setEndBefore(section.end);
  return range.getBoundingClientRect();
}

/** The document and language this page shows, from the script tag the add-on added, or null. */
export function pageOf(root) {
  const script = root.querySelector("script[data-umbrella-page]");
  return script ? { documentKey: script.dataset.umbrellaPage, culture: script.dataset.umbrellaCulture ?? null } : null;
}

// ---- Requests

/** Whether the AI is doing a request, or has one to start on. One that waits while nobody listens isn't being done. */
export const isWorking = (asks, listening) =>
  asks.some(({ status }) => status === "working" || (status === "waiting" && listening));

// ---- Pointing

/** What somebody means by pointing at `element`: a word is its paragraph, an input is its field. Null for the page itself. */
export function meant(element) {
  const { body, documentElement } = element?.ownerDocument ?? {};
  if (!element || element === body || element === documentElement || !body.contains(element)) return null;
  const drawing = element.closest("svg");
  let found = drawing ? drawing.parentElement.closest("svg") ?? drawing : element;
  const field = fieldOf(found);
  if (field) return field;
  while (INLINE.test(found.tagName) && found.parentElement !== body) found = found.parentElement;
  return found;
}

function fieldOf(element) {
  const known = element.closest(FIELD);
  if (known?.querySelector(CONTROL)) return known;
  if (!element.matches(CONTROL) && element.tagName !== "LABEL") return null;
  // Without a class to go by: the nearest box, at most two steps out, that has one control and its label.
  let box = element;
  for (let i = 0; i < 2 && box.parentElement && box.parentElement !== element.ownerDocument.body; i++) {
    box = box.parentElement;
    const controls = box.querySelectorAll(CONTROL).length;
    if (controls > 1) break;
    if (controls === 1 && box.querySelector("label")) return box;
  }
  return element.matches(CONTROL) ? element : null;
}

function labelOf(element) {
  const text = element.getAttribute("aria-label") || element.getAttribute("alt")
    || (element.matches(FIELD) || element.querySelectorAll(CONTROL).length === 1 ? element.querySelector("label, legend")?.textContent : "")
    || element.labels?.[0]?.textContent;
  return text ? cut(text.replace("*", ""), MAX_TEXT) : null;
}

/** "richTextRow" is "Rich text section". */
export function sectionName(alias) {
  const words = alias
    .replace(/(.)(Row|Block|Section)$/, "$1")
    .replace(/[_-]+/g, " ")
    .replace(/([a-z0-9])([A-Z])/g, "$1 $2")
    .replace(/([A-Z])([A-Z][a-z])/g, "$1 $2")
    .split(" ")
    .map((word) => (/^[A-Z]{2,}$/.test(word) ? word : word.toLowerCase()))
    .join(" ");
  return cut(words.charAt(0).toUpperCase() + words.slice(1), 60) + " section";
}

/** A short name for an element, as a person would say it. */
export function nameOf(element) {
  const tag = element.tagName.toUpperCase();
  if (!element.matches(CONTROL) && tag !== "FORM" && (element.matches(FIELD) || element.querySelector(":scope > label"))
    && element.querySelector(CONTROL)) {
    const label = labelOf(element);
    return label ? `${cut(label, 30)} field` : "Field";
  }
  if (tag === "A" && /\b(btn|button)\b/i.test(element.getAttribute("class") ?? "")) return "Button";
  if (NAMES[tag]) return NAMES[tag];
  const background = element.ownerDocument.defaultView?.getComputedStyle(element).backgroundImage ?? "";
  return background.includes("url(") ? "Background picture" : "Box";
}

/**
 * The steps from an element out to the sections it is in, as `{ element, section, label }`, without steps that look the
 * same or have nothing to call them. `section` is set on a step that means the whole section.
 */
export function pathOf(element, sections) {
  const { body } = element.ownerDocument;
  const inner = sectionOf(element, sections);
  const steps = [];
  let last = null;
  for (let at = element; at && at !== body; at = at.parentElement) {
    const rect = at.getBoundingClientRect();
    const label = nameOf(at);
    if (!last || (label !== "Box" && !sameSize(rect, last))) {
      steps.push({ element: at, section: null, label });
      last = rect;
    }
    if (inner && at.parentNode === inner.start.parentNode) break;
  }
  const outer = [];
  for (let section = inner; section; section = section.parent) {
    outer.push({ element: contentOf(section)[0] ?? element, section, label: sectionName(section.alias) });
  }
  if (outer.length && steps.length > 1 && sameSize(sectionRect(outer[0].section), last)) steps.pop();
  const sectionSteps = outer.slice(0, 2);
  return [...steps.slice(0, MAX_STEPS - sectionSteps.length), ...sectionSteps];
}

const sameSize = (a, b) => Math.abs(a.width - b.width) < 6 && Math.abs(a.height - b.height) < 6;

/** The empty spots around the sections of the page's content: above, between and below, never between two side by side. */
export function gapsOf(sections) {
  const shown = sections
    .map((section) => ({ section, rect: sectionRect(section) }))
    .filter(({ section, rect }) => rect.height && rect.width && !section.start.parentElement.closest("header, footer, nav"));
  const lists = new Map();
  for (const item of shown) {
    const list = listOf(item.section, shown);
    lists.set(list, [...(lists.get(list) ?? []), item]);
  }
  const gaps = [];
  for (const items of lists.values()) {
    gaps.push({ before: null, after: items[0].section });
    for (let i = 1; i < items.length; i++) {
      if (items[i].rect.top >= items[i - 1].rect.bottom - 6) gaps.push({ before: items[i - 1].section, after: items[i].section });
    }
    gaps.push({ before: items.at(-1).section, after: null });
  }
  return gaps;
}

/**
 * The element that holds a section and the ones next to it. Many templates give each section boxes of its own, as a block
 * grid does, so it is the nearest one, at most three boxes out, where another section stands just as deep.
 */
function listOf(section, shown) {
  const outwards = (node, steps) => (steps && node ? outwards(node.parentElement, steps - 1) : node);
  const others = shown.filter((other) => other.section !== section && other.section.parent === section.parent);
  for (let steps = 1; steps <= 4; steps++) {
    const box = outwards(section.start, steps);
    if (box && others.some((other) => outwards(other.section.start, steps) === box)) return box;
  }
  return section.start.parentElement;
}

/** The line of a gap in the window: it has a width and no height. */
export function gapRect(gap) {
  const above = gap.before && sectionRect(gap.before);
  const below = gap.after && sectionRect(gap.after);
  const { left, width } = below ?? above;
  const top = above && below ? (above.bottom + below.top) / 2 : below ? below.top - 8 : above.bottom + 8;
  return new DOMRect(left, top, width, 0);
}

/** Whether a point is on the line of a gap. It takes the space between the sections, and very little of what is in them. */
export function isNearGap(gap, x, y) {
  const line = gapRect(gap);
  const space = gap.before && gap.after ? sectionRect(gap.after).top - sectionRect(gap.before).bottom : 12;
  return x > line.left && x < line.right && Math.abs(y - line.top) < Math.min(13, Math.max(0, space / 2) + 5);
}

/** Where a target is in the window, or null when it is nowhere: the whole page, or something that is gone or hidden. */
export function rectOf(target, view = window) {
  let rect = null;
  if (target.kind === "gap") rect = [target.before, target.after].some((s) => s && !s.start.isConnected) ? null : gapRect(target);
  else if (target.kind === "area") rect = new DOMRect(target.rect.x - view.scrollX, target.rect.y - view.scrollY, target.rect.width, target.rect.height);
  else if (target.section) rect = target.section.start.isConnected ? sectionRect(target.section) : null;
  else if (target.element?.isConnected) rect = target.element.getBoundingClientRect();
  return rect && (rect.width || rect.height) ? rect : null;
}

// ---- What is sent

const block = (section) => (section ? { key: section.key, typeAlias: section.alias } : null);

/** Collapses white space and cuts, never in the middle of a sign: the server refuses text with half a sign in it. */
function cut(text, length) {
  const short = text.replace(/\s+/g, " ").trim().slice(0, length).replace(/[\ud800-\udbff]$/, "");
  return short.toWellFormed?.() ?? short;
}

function describe(element, styles = STYLES) {
  const style = element.ownerDocument.defaultView.getComputedStyle(element);
  return {
    tag: element.tagName.toLowerCase().slice(0, 50),
    id: element.id ? cut(element.id, MAX_ATTRIBUTE) : null,
    classes: cut(element.getAttribute("class") ?? "", MAX_ATTRIBUTE) || null,
    label: labelOf(element),
    // What can be read on the page. The values somebody typed in fields are not part of it.
    text: cut(wordsOf(element), MAX_TEXT) || null,
    styles: Object.fromEntries(styles.map((name) => [name, cut(style.getPropertyValue(name), MAX_TEXT)])),
  };
}

export function titleOf(target) {
  if (target.kind === "page") return cut(document.title, MAX_TEXT) || "The page";
  if (target.kind === "gap") return "Empty spot";
  if (target.kind === "area") return target.sections.length > 1 ? `Area with ${target.sections.length} sections` : "Area";
  return target.section ? sectionName(target.section.alias) : nameOf(target.element);
}

/** Where a dragged area is on the page, in numbers the site takes. */
const areaOf = ({ x, y, width, height }) => ({
  x: Math.max(0, Math.round(x)),
  y: Math.max(0, Math.round(y)),
  width: Math.max(1, Math.round(width)),
  height: Math.max(1, Math.round(height)),
  pageWidth: document.documentElement.clientWidth,
});

/** One place of a request, as `POST umbrella-ai/requests` takes it. `page` is what `pageOf` gave, and `url` the path of the page. */
export function placeFor(number, target, sections, page, url) {
  const { kind } = target;
  const section = kind === "element" ? target.section ?? sectionOf(target.element, sections) : null;
  return {
    number,
    kind,
    title: titleOf(target),
    pageUrl: "/" + url.replace(/^[/\\]+/, ""),
    documentKey: page?.documentKey ?? null,
    culture: page?.culture ?? null,
    block: block(section),
    before: kind === "gap" ? block(target.before) : null,
    after: kind === "gap" ? block(target.after) : null,
    contains: kind === "area" ? target.sections.slice(0, MAX_CONTAINS).map(block) : [],
    element: (kind === "element" || kind === "area") && target.element ? describe(target.element) : null,
    area: kind === "area" ? areaOf(target.rect) : null,
    near: kind === "area" ? nearby(target.rect).map((n) => ({ ...n, element: describe(n.element, []) })) : null,
    html: kind === "element" ? htmlOf(target.section ? contentOf(target.section) : [target.element]) : null,
  };
}

const TEXT = /^(h[1-6]|p|li|a|button|blockquote|dt|dd|figcaption|td|th)$/;
const PICTURE = /^(img|picture|figure|svg|video)$/;
const FORM = /^(form|input|textarea|select|fieldset)$/;

/** The shortcuts that fit a place, best first: made for its section type, then for what it is, then for anything. */
export function fittingShortcuts(shortcuts, place) {
  const tag = place.element?.tag ?? "";
  const field = /\bfield$/i.test(place.title ?? "");
  const own = TEXT.test(tag) ? "text" : PICTURE.test(tag) ? "picture" : FORM.test(tag) || field ? "form" : null;
  const type = place.block?.typeAlias ?? null;
  const rank = ({ fits, sectionTypes }) => {
    if (sectionTypes?.length) {
      if (!type || !sectionTypes.includes(type)) return 0;
      if (fits === "any" || fits === "section" || fits === own) return 4;
      return 0;
    }
    if (place.kind === "gap") return fits === "gap" ? 3 : fits === "any" ? 1 : 0;
    if (place.kind === "page") return fits === "any" ? 1 : 0;
    return fits === own ? 3 : fits === "section" ? 2 : fits === "any" ? 1 : 0;
  };
  return shortcuts.filter((s) => rank(s) > 0).sort((a, b) => rank(b) - rank(a));
}

/** Fills in `{section}` and `{page}` in a shortcut's text. */
export function fillText(text, place, page) {
  const words = { section: place.block ? sectionName(place.block.typeAlias) : place.title, page };
  return text.replace(/\{(section|page)\}/g, (_, word) => words[word]);
}

// ---- Finding a place again, after a change or on another visit

const refTo = (section, sections) =>
  section ? { key: section.key, nth: sections.filter((s) => s.key === section.key).indexOf(section) } : null;

const findRef = (ref, sections) => (ref ? sections.filter((s) => s.key === ref.key)[ref.nth] ?? null : null);

/** Where a target is, as plain data that can be kept: a section, and the way from there to the element. */
export function anchorOf(target, sections) {
  if (target.kind === "page") return { kind: "page" };
  if (target.kind === "gap") return { kind: "gap", before: refTo(target.before, sections), after: refTo(target.after, sections) };
  if (target.kind === "area") return { kind: "area", rect: { x: target.rect.x, y: target.rect.y, width: target.rect.width, height: target.rect.height } };
  if (target.section) return { kind: "element", section: refTo(target.section, sections), whole: true, steps: [] };
  const section = sectionOf(target.element, sections);
  const top = section ? contentOf(section) : [...document.body.children];
  const steps = [];
  let element = target.element;
  while (!top.includes(element)) {
    steps.unshift([...element.parentElement.children].indexOf(element));
    element = element.parentElement;
  }
  steps.unshift(top.indexOf(element));
  return { kind: "element", section: refTo(section, sections), whole: false, steps, tag: target.element.tagName };
}

/** The target an anchor points at now. When the element is gone it is the whole section, and null when that is gone too. */
export function findAnchor(anchor, sections, root) {
  if (anchor.kind === "page") return { kind: "page" };
  if (anchor.kind === "area") return { kind: "area", rect: anchor.rect, element: null, sections: [] };
  if (anchor.kind === "gap") {
    const before = findRef(anchor.before, sections);
    const after = findRef(anchor.after, sections);
    return before || after ? { kind: "gap", before, after } : null;
  }
  const section = findRef(anchor.section, sections);
  if (anchor.section && !section) return null;
  const whole = section && { kind: "element", element: contentOf(section)[0] ?? null, section };
  if (anchor.whole) return whole;
  let list = section ? contentOf(section) : [...root.body.children];
  let element = null;
  for (const step of anchor.steps) {
    element = list[step];
    if (!element) return whole;
    list = [...element.children];
  }
  return element?.tagName === anchor.tag ? { kind: "element", element, section: null } : whole;
}
