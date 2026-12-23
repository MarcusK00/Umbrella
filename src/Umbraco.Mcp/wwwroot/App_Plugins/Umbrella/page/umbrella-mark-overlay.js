/** What is drawn on top of the page: outlines, the line of an empty spot, pins, and the light on a place being worked on. */
import { html, nothing } from "./lit-html.js";
import { rectOf } from "./umbrella-mark-logic.js";
import { labelOfTarget } from "./umbrella-mark-page.js";

const SIGNS = { done: "✓", failed: "!", noAnswer: "!", question: "?", options: "◧" };
const WORDS = { failed: "It didn't work", noAnswer: "No answer", question: "A question", options: "Ready to try" };

/** `spot` is a function that gives where something is right now, or null. */
export function overlayView({ card, pins, glows, openPin }) {
  const spots = card?.reply ? [] : card?.places ?? [];
  return html`
    <div class="layer">
      <div class="ring hover"><span class="tag"></span></div>
      <div class="gap"><span><i>+</i>Put something here</span></div>
      ${spots.map((place, i) => html`
        <div class="ring ${i ? "" : "set"} ${place.place.kind === "area" ? "area" : ""} show" data-put="4" .spot=${place.spot}>
          ${spots.length > 1 ? html`<span class="no">${i + 1}</span>` : nothing}
        </div>`)}
      ${pins.filter((pin) => pin.mark.status === "working").map((pin) => html`<div class="run" data-put="5" .spot=${pin.spot}></div>`)}
      ${glows.map((glow) => html`<div class="glow" data-put="0" .spot=${glow}></div>`)}
      ${pins.map((pin) => {
        const { status, message } = pin.mark;
        const words = status === "working" ? message ?? "Working on it" : WORDS[status];
        return html`
          <button class="pin ${status} ${pin.leaving ? "leaving" : ""}" data-pin .spot=${pin.spot}
            aria-label="Mark ${pin.number}: ${words ?? status}" @click=${() => openPin(pin.mark)}>
            <em>${SIGNS[status] ?? pin.number}</em>${words ? html`<small>${words}</small>` : nothing}
          </button>`;
      })}
    </div>`;
}

/** Moves an element, and only when it has to move. */
function put(element, x, y, width, height) {
  const at = [x, y, width, height].map((n) => n?.toFixed(1)).join();
  if (element.at === at) return;
  element.at = at;
  const { style } = element;
  style.left = `${x}px`;
  style.top = `${y}px`;
  if (width !== undefined) style.width = `${width}px`;
  if (height !== undefined) style.height = `${height}px`;
}

function around(element, rect, space) {
  put(element, rect.left - space, rect.top - space, rect.width + space * 2, rect.height + space * 2);
  element.classList.toggle("low", rect.top < 30);
}

/** Puts everything where it belongs. Runs once per frame for as long as there is something to show. */
export function placeOverlay(root, page, glideUntil) {
  const hover = root.querySelector(".hover");
  if (!hover) return;
  const { aimed, drag } = page;
  const aimedRect = drag ?? (aimed?.kind === "element" ? rectOf(aimed) : null);
  hover.classList.toggle("glide", performance.now() < glideUntil);
  hover.classList.toggle("show", !!aimedRect);
  hover.classList.toggle("area", !!drag);
  if (aimedRect) {
    around(hover, aimedRect, 4);
    if (hover.for !== (drag ? "area" : aimed.element)) {
      hover.for = drag ? "area" : aimed.element;
      hover.firstElementChild.textContent = drag ? "Area" : labelOfTarget(aimed);
    }
  }
  const line = root.querySelector(".gap");
  const gap = aimed?.kind === "gap" ? rectOf(aimed) : null;
  line.classList.toggle("show", !!gap);
  if (gap) put(line, gap.left, gap.top, gap.width, 0);

  for (const element of root.querySelectorAll("[data-put]")) {
    const rect = element.spot();
    element.classList.toggle("nowhere", !rect);
    if (rect) around(element, rect, +element.dataset.put);
  }
  for (const pin of root.querySelectorAll("[data-pin]")) {
    const rect = pin.spot();
    pin.classList.toggle("nowhere", !rect);
    if (!rect) continue;
    // A pin on a place that is scrolled away waits at the edge.
    put(pin, Math.max(26, Math.min(rect.left, innerWidth - 170)), Math.max(18, Math.min(rect.top, innerHeight - 20)));
  }
}

/** Puts the card beside the place, on the side with room, and in the corner when the place isn't on this page. */
export function placeCard(card, rect, side) {
  if (innerWidth < 560) {
    card.classList.add("sheet");
    return;
  }
  card.classList.remove("sheet");
  const width = card.offsetWidth;
  const height = card.offsetHeight;
  const bottom = innerHeight - 10 - height;
  const corner = side === "left" ? 16 : innerWidth - width - 16;
  if (!rect) return put(card, corner, bottom);
  const beside = Math.max(10, Math.min(rect.top, bottom));
  let from = 6;
  if (rect.right + 18 + width < innerWidth - 8) put(card, rect.right + 18, beside);
  else if (rect.left - 18 - width > 8) {
    from = -6;
    put(card, rect.left - 18 - width, beside);
  } else {
    const x = Math.max(10, Math.min(rect.left, innerWidth - width - 10));
    if (rect.bottom + 14 < bottom) put(card, x, rect.bottom + 14);
    else if (rect.top - 14 - height > 8) put(card, x, rect.top - 14 - height);
    else put(card, corner, bottom);
  }
  card.style.setProperty("--um-from", `${from}px`);
}
