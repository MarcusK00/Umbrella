/** What lies around a marked area, and the words and the HTML of a marked spot, for the AI. No imports and no state, so it can be tested alone. */

const CONTENT = "h1, h2, h3, h4, h5, h6, p, li, a, button, img, picture, video, table, blockquote, input:not([type=hidden]), textarea, select";
const CHAT = "umbrella-chat";
const MAX_ELEMENTS = 3000;
const MAX_INSIDE = 4;
const MAX_DISTANCE = 1_000_000;
const MAX_HTML = 4000;

const NOT_FOR_AI = `script, style, template, noscript, meta, link, input[type=hidden i], svg *, ${CHAT}`;
const TYPED = "textarea, [contenteditable]:not([contenteditable=false i])";
const SECRET = "nonce|token|[cx]srf|anti-?forgery|ufprt|secret|password|api[-_]?key";
/** What somebody typed or chose, tokens, scripts, and what repeats `src`. */
const PRIVATE = new RegExp(`^(on.*|checked|selected|srcset|srcdoc|.*(value|${SECRET}).*)$`, "i");
const SECRET_IN_ADDRESS = new RegExp(`([?&][^=&#]*(?:${SECRET})[^=&#]*=)[^&#]*`, "gi");
const SECRET_IN_JSON = new RegExp(`("[^"]*(?:${SECRET})[^"]*"\\s*:\\s*")[^"]*`, "gi");

/** The box of an element on the page, whatever is scrolled into view. */
function boxOf(element, view) {
  const { left, top, right, bottom } = element.getBoundingClientRect();
  return { left: left + view.scrollX, top: top + view.scrollY, right: right + view.scrollX, bottom: bottom + view.scrollY };
}

const isEmpty = (box) => box.right <= box.left || box.bottom <= box.top;
const holds = (box, area) => box.left <= area.left && box.top <= area.top && box.right >= area.right && box.bottom >= area.bottom;
const sharedWidth = (a, b) => Math.min(a.right, b.right) - Math.max(a.left, b.left);
const sharedHeight = (a, b) => Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top);
const isSeen = (element) => element.checkVisibility({ opacityProperty: true, visibilityProperty: true });

/** Finds the menu or other box that stays in view while the page scrolls, which an element is in or is. Null when there is none. */
function pinFinder(view) {
  const known = new Map([[null, null]]);
  return function pinOf(element) {
    if (!known.has(element)) {
      known.set(element, /^(fixed|sticky)$/.test(view.getComputedStyle(element).position) ? element : pinOf(element.parentElement));
    }
    return known.get(element);
  };
}

/** The smallest element that holds the whole area. Of two of the same size it is the inner one. */
function around(area, body, view) {
  let found = body;
  let smallest = Infinity;
  for (const element of body.querySelectorAll(`:not(svg *, ${CHAT}, br, script, style)`)) {
    const box = boxOf(element, view);
    const size = (box.right - box.left) * (box.bottom - box.top);
    if (size > smallest || isEmpty(box) || !holds(box, area) || !isSeen(element)) continue;
    found = element;
    smallest = size;
  }
  return found;
}

/**
 * What lies around an area, given in page coordinates: the element that holds it, at most four inside it, and the nearest on
 * each side. Beside it means at the same height; above and below, something straight above or below comes first.
 */
export function nearby(rect, root = document) {
  const view = root.defaultView;
  const area = { left: rect.x, top: rect.y, right: rect.x + rect.width, bottom: rect.y + rect.height };
  const holder = around(area, root.body, view);
  const pinOf = pinFinder(view);
  const inside = [];
  const sides = { above: null, right: null, below: null, left: null };
  const offer = (side, element, distance, straight) => {
    const best = sides[side];
    if (!best || (straight && !best.straight) || (straight === best.straight && distance < best.distance)) {
      sides[side] = { element, distance, straight };
    }
  };

  const taken = new Set();
  for (const element of [...root.body.querySelectorAll(CONTENT)].slice(0, MAX_ELEMENTS)) {
    // A link in a paragraph is part of that paragraph.
    const outer = element.parentElement.closest(CONTENT);
    if (outer && taken.has(outer)) {
      taken.add(element);
      continue;
    }
    const box = boxOf(element, view);
    // Left of the page or above it is where links for screen readers are.
    if (isEmpty(box) || box.right <= 0 || box.bottom <= 0 || holds(box, area) || !isSeen(element)) continue;
    // Where a menu that stays in view is now says nothing about the area, unless the area is in that menu.
    const pin = pinOf(element);
    if (pin && !pin.contains(holder)) continue;
    taken.add(element);
    const width = sharedWidth(box, area);
    const height = sharedHeight(box, area);
    if (width > 0 && height > 0) inside.push({ element, size: width * height });
    else if (box.bottom <= area.top) offer("above", element, area.top - box.bottom, width > 0);
    else if (box.top >= area.bottom) offer("below", element, box.top - area.bottom, width > 0);
    else if (box.right <= area.left) offer("left", element, area.left - box.right, true);
    else offer("right", element, box.left - area.right, true);
  }

  const most = new Set([...inside].sort((a, b) => b.size - a.size).slice(0, MAX_INSIDE));
  return [
    { side: "around", distance: 0, element: holder },
    ...inside.filter((found) => most.has(found)).map(({ element }) => ({ side: "inside", distance: 0, element })),
    ...Object.entries(sides).filter(([, found]) => found)
      .map(([side, { element, distance }]) => ({ side, distance: Math.min(MAX_DISTANCE, Math.round(distance)), element })),
  ];
}

/** What can be read in an element, without what somebody typed in it. */
export function wordsOf(element) {
  if (element.isContentEditable || element.matches(TYPED)) return "";
  if (!element.querySelector(TYPED)) return element.innerText ?? element.textContent ?? "";
  const view = element.ownerDocument.defaultView;
  const range = element.ownerDocument.createRange();
  const texts = element.ownerDocument.createTreeWalker(element, NodeFilter.SHOW_TEXT);
  let words = "";
  while (texts.nextNode() && words.length < 1000) {
    const { currentNode: text } = texts;
    const parent = text.parentElement;
    if (!text.data.trim() || parent.isContentEditable || parent.matches(TYPED)) continue;
    range.selectNodeContents(text);
    if (range.getClientRects().length && view.getComputedStyle(parent).visibility === "visible") words += ` ${text.data}`;
  }
  return words;
}

/** Takes out of the copy of an element what can't be seen on the page, and what somebody typed. */
function clear(element, copy) {
  const { display, visibility } = element.ownerDocument.defaultView.getComputedStyle(element);
  if (display === "none") copy.remove();
  else if (element.isContentEditable || element.matches(TYPED)) copy.textContent = "";
  else if (visibility !== "visible") {
    // What is in it can be visible all the same.
    for (const node of [...copy.childNodes]) if (node.nodeType === Node.TEXT_NODE) node.remove();
  }
}

/** The HTML of elements as they are seen, without what isn't for the AI, at most 4,000 characters. Null when nothing is left. */
export function htmlOf(elements) {
  // A document of its own, so nothing in the copy loads or runs.
  const copy = document.implementation.createHTMLDocument("");
  const box = copy.createElement("div");
  for (const element of elements) {
    const twin = copy.importNode(element, true);
    box.append(twin);
    const twins = [twin, ...twin.querySelectorAll("*")];
    [element, ...element.querySelectorAll("*")].forEach((original, i) => clear(original, twins[i]));
  }
  for (const element of box.querySelectorAll(NOT_FOR_AI)) element.remove();
  const comments = copy.createTreeWalker(box, NodeFilter.SHOW_COMMENT);
  const found = [];
  while (comments.nextNode()) found.push(comments.currentNode);
  for (const comment of found) comment.remove();
  for (const element of box.querySelectorAll("*")) {
    for (const { name, value } of [...element.attributes]) {
      if (PRIVATE.test(name)) element.removeAttribute(name);
      else {
        const safe = value.replace(/data:[a-z]+\/[^\s"')]*/gi, "data:…").replace(SECRET_IN_ADDRESS, "$1…").replace(SECRET_IN_JSON, "$1…");
        if (safe !== value) element.setAttribute(name, safe);
      }
    }
  }
  const html = box.innerHTML.replace(/\s+/g, " ").trim();
  if (!html) return null;
  // Never cut in the middle of a sign: the site refuses text with half a sign in it.
  const short = html.length > MAX_HTML ? html.slice(0, MAX_HTML - 1).replace(/[\ud800-\udbff]$/, "") + "…" : html;
  return short.toWellFormed?.() ?? short;
}
