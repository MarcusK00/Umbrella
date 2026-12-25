/**
 * Pointing at the page: the mouse, touch and keys while pointing is on. When it is off, or for as long as Alt is held,
 * the page gets every click and key as if the chat wasn't there.
 */
import { anchorOf, findAnchor, gapsOf, isNearGap, meant, nameOf, readSections, rectOf, sectionRect } from "./umbrella-ask-logic.js";

/** A drag shorter than this is a click. */
const DRAG = 8;
const SMALLEST_AREA = 12;

/** These keep the mouse to themselves, so pointing lets it through and finds them by where they are. */
const KEEPS_MOUSE = "iframe, embed, object, :disabled";
const STOPS = "h1, h2, h3, h4, h5, h6, p, li, a, button, img, svg, video, iframe, form, input, textarea, select, table, blockquote";

const isTyping = (element) => element?.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(element?.tagName);

export class AskPage {
  sections = [];
  gaps = [];
  /** The target under the mouse, or the one chosen with the keys. */
  aimed = null;
  /** The area being dragged, in the window. */
  drag = null;
  /** True while pointing is done with the keys. */
  byKeys = false;
  pointing = false;
  #held = false;
  #from = null;
  #dragged = false;
  #cursor = new CSSStyleSheet();

  /**
   * `on.pick(target, add)`: a place was chosen, with Shift for one more.
   * `on.aim()`: `aimed` changed. `on.key(event)`: a key was pressed that isn't typed in something.
   */
  constructor(host, on) {
    this.host = host;
    this.on = on;
    document.adoptedStyleSheets = [...document.adoptedStyleSheets, this.#cursor];
    this.read();
    const listen = (type, handler) => window.addEventListener(type, handler, { capture: true, passive: false });
    listen("mousemove", this.#move);
    listen("mousedown", this.#down);
    listen("mouseup", this.#up);
    listen("click", this.#click);
    for (const type of ["dblclick", "auxclick", "submit", "dragstart"]) listen(type, this.#stop);
    // Not cancelled: without a pointerdown there is no mousedown either, and so no drag.
    for (const type of ["pointerdown", "pointerup"]) listen(type, (e) => this.#ours(e) && e.stopImmediatePropagation());
    listen("keydown", this.#keyDown);
    listen("keyup", (e) => e.key === "Alt" && this.#hold(false));
    window.addEventListener("blur", () => this.#hold(false));
    document.documentElement.addEventListener("mouseleave", () => this.aim(null));
    window.addEventListener("keydown", (e) => e.isTrusted && !e.defaultPrevented && e.target !== host && !isTyping(e.target) && on.key(e));
  }

  /** Pointing is on, and not held back with Alt. */
  get active() {
    return this.pointing && !this.#held;
  }

  /** Reads the sections again, after the page changed. */
  read() {
    this.sections = readSections(document);
    this.gaps = gapsOf(this.sections);
  }

  setPointing(pointing, byKeys = false) {
    this.pointing = pointing;
    this.byKeys = pointing && byKeys;
    if (pointing) this.read();
    this.#apply();
  }

  /** `quiet` when nothing should be told: the mouse left, or a place was chosen. */
  aim(target) {
    const was = this.aimed;
    if (!target && !was) return;
    if (target && was?.kind === target.kind && was.element === target.element && was.before === target.before && was.after === target.after) return;
    this.aimed = target;
    this.on.aim(was);
  }

  /** Something that knows where a place is from now on, also after the place has been replaced. */
  follow(anchor, target = null) {
    let known = target;
    let triedWith = null;
    return () => {
      const rect = known && rectOf(known);
      if (rect || triedWith === this.sections) return rect;
      triedWith = this.sections;
      known = findAnchor(anchor, this.sections, document);
      return known && rectOf(known);
    };
  }

  anchor = (target) => anchorOf(target, this.sections);

  #apply() {
    this.#from = null;
    this.drag = null;
    this.aim(null);
    this.#cursor.replaceSync(this.active
      ? `*{cursor:crosshair!important}:is(${KEEPS_MOUSE}){pointer-events:none!important}`
      : "");
  }

  #hold(held) {
    if (!this.pointing || held === this.#held) return;
    this.#held = held;
    this.#apply();
  }

  /** Only what a person does counts. A script's click on the page is the page's own business. */
  #ours = (e) => e.isTrusted && this.active && e.target !== this.host;

  #stop = (e) => {
    if (!this.#ours(e)) return;
    e.preventDefault();
    e.stopImmediatePropagation();
  };

  #at(x, y, under) {
    const gap = this.gaps.find((g) => [g.before, g.after].every((s) => !s || s.start.isConnected) && isNearGap(g, x, y));
    if (gap) return { kind: "gap", ...gap };
    const quiet = under.querySelectorAll?.(KEEPS_MOUSE) ?? [];
    const hit = [...quiet].findLast((element) => {
      const r = element.getBoundingClientRect();
      return x >= r.left && x <= r.right && y >= r.top && y <= r.bottom;
    });
    const element = meant(hit ?? under);
    return element && { kind: "element", element, section: null };
  }

  #move = (e) => {
    if (!e.isTrusted || !this.active) return;
    this.byKeys = false;
    if (this.#from) {
      const { x, y } = this.#from;
      if (this.drag || Math.hypot(e.clientX - x, e.clientY - y) > DRAG) {
        this.drag = new DOMRect(Math.min(e.clientX, x), Math.min(e.clientY, y), Math.abs(e.clientX - x), Math.abs(e.clientY - y));
        this.aim(null);
        this.on.aim(null);
      }
      return;
    }
    this.aim(e.target === this.host || !(e.target instanceof Element) ? null : this.#at(e.clientX, e.clientY, e.target));
  };

  #down = (e) => {
    this.#dragged = false;
    if (!this.#ours(e)) return;
    this.#stop(e);
    if (e.button === 0) this.#from = { x: e.clientX, y: e.clientY };
  };

  #up = (e) => {
    const { drag } = this;
    this.#from = null;
    this.drag = null;
    if (!drag) return this.#stop(e);
    // A click comes with the end of a drag, sometimes a moment later. It isn't one.
    this.#dragged = true;
    this.#stop(e);
    this.on.aim(null);
    if (!e.isTrusted || !this.active || drag.width < SMALLEST_AREA || drag.height < SMALLEST_AREA) return;
    const inside = this.sections.filter((section) => {
      const r = sectionRect(section);
      return r.height && r.bottom > drag.top && r.top < drag.bottom && r.right > drag.left && r.left < drag.right;
    });
    const middle = document.elementFromPoint(drag.left + drag.width / 2, drag.top + drag.height / 2);
    this.on.pick({
      kind: "area",
      sections: inside,
      element: inside.length > 1 ? null : middle && meant(middle),
      rect: new DOMRect(drag.x + window.scrollX, drag.y + window.scrollY, drag.width, drag.height),
    }, e.shiftKey);
  };

  #click = (e) => {
    if (e.isTrusted && this.#held && e.altKey && e.button === 0) return this.#follow(e);
    if (!this.#ours(e)) return;
    this.#stop(e);
    if (this.#dragged || !(e.target instanceof Element)) return;
    const target = this.#at(e.clientX, e.clientY, e.target);
    if (target) this.on.pick(target, e.shiftKey);
  };

  /** With Alt a browser downloads what a link points to. Here Alt means "use the page", so the link is followed. */
  #follow(e) {
    const link = e.target.closest?.("a[href]");
    if (!link || link.hasAttribute("download") || !/^(_self)?$/.test(link.target) || !/^https?:$/.test(link.protocol)) return;
    e.preventDefault();
    location.assign(link.href);
  }

  #keyDown = (e) => {
    if (!e.isTrusted || e.target === this.host) return;
    if (e.key === "Alt") return this.#hold(true);
    if (!this.active || !this.byKeys || e.metaKey || e.ctrlKey || isTyping(e.target)) return;
    const step = { ArrowDown: 1, ArrowRight: 1, ArrowUp: -1, ArrowLeft: -1 }[e.key];
    if (step) this.#go(step);
    else if (e.key === "Enter" && this.aimed) this.on.pick(this.aimed, e.shiftKey);
    else return;
    this.#stop(e);
  };

  /** Goes to the next thing on the page that can be pointed at, from top to bottom. */
  #go(step) {
    const elements = new Set([...document.querySelectorAll(STOPS)].map(meant).filter((e) => e && e.checkVisibility()));
    const stops = [
      ...[...elements].map((element) => ({ kind: "element", element, section: null })),
      ...this.gaps.map((gap) => ({ kind: "gap", ...gap })),
    ]
      .map((target) => ({ target, rect: rectOf(target) }))
      .filter((stop) => stop.rect)
      .sort((a, b) => a.rect.top - b.rect.top || a.rect.left - b.rect.left);
    if (!stops.length) return;
    const now = stops.findIndex(({ target: t }) => this.aimed
      && t.kind === this.aimed.kind && t.element === this.aimed.element && t.before === this.aimed.before && t.after === this.aimed.after);
    const next = now >= 0
      ? stops[(now + step + stops.length) % stops.length]
      : stops.find((stop) => stop.rect.top >= 0) ?? stops[0];
    const { top, bottom } = next.rect;
    if (top < 60 || bottom > innerHeight - 60) window.scrollBy({ top: top - innerHeight / 3, behavior: "instant" });
    this.aim(next.target);
  }
}

/** What to call a target in the label on the page. */
export const labelOfTarget = (target) => (target.kind === "gap" ? "Put something here" : target.section ? "" : nameOf(target.element));
