/** The card where somebody writes what they want with the places they pointed at. */
import { html, nothing } from "./lit-html.js";
import { fillText, fittingShortcuts, pathOf } from "./umbrella-ask-logic.js";
import { icon } from "./umbrella-ask-icons.js";

export const MAX_PLACES = 5;
const MAX_PICTURES = 3;
const MAX_TEXT = 2000;
const WIDEST = 1600;
const MAX_BYTES = 3 * 1024 * 1024;

/** The shortcuts to show: the four best before anything is written, and the ones that match after a slash. */
export function shortcutsFor(card, shortcuts) {
  if (card.reply || !card.places.length) return { list: [], searching: false };
  const fits = fittingShortcuts(shortcuts, card.places[0].place);
  const search = /^\/(.*)$/.exec(card.text)?.[1].trim().toLowerCase();
  if (search !== undefined) return { list: fits.filter((s) => s.name.toLowerCase().includes(search)).slice(0, 8), searching: true };
  return { list: card.text || card.places.length > 1 ? [] : fits.slice(0, 4), searching: false };
}

export const textOf = (shortcut, card) => fillText(shortcut.text, card.places[0].place, document.title.trim());

export function cardView({ card, shortcuts, sections, here, on }) {
  const { places, pictures, text, reply } = card;
  const many = places.length > 1;
  const { list, searching } = shortcutsFor(card, shortcuts);
  const canSend = !!text.trim() && !searching && !card.sending;

  const input = (e) => {
    card.text = e.target.value;
    card.at = 0;
    on.changed();
  };
  const key = (e) => {
    if (e.isComposing) return;
    const arrow = { ArrowUp: -1, ArrowDown: 1 }[e.key];
    if (e.key === "Enter" && !e.shiftKey) {
      e.preventDefault();
      if (searching) list[card.at] && on.send(textOf(list[card.at], card));
      else on.send(text);
    } else if (arrow && searching && list.length) {
      e.preventDefault();
      card.at = (card.at + arrow + list.length) % list.length;
      on.changed();
    } else if (arrow && !text && !many && !reply) {
      e.preventDefault();
      on.resize(-arrow);
    }
  };
  const addFiles = (e, files) => {
    if (!files.length || reply) return;
    e.preventDefault();
    on.addPictures([...files]);
  };

  return html`
    <div class="card" role="dialog" aria-label=${reply ? "Answer the question" : "Write what you want"}
      @paste=${(e) => addFiles(e, e.clipboardData.files)}
      @dragover=${(e) => e.preventDefault()}
      @drop=${(e) => { e.preventDefault(); addFiles(e, e.dataTransfer.files); }}>
      ${reply ? html`<p class="asks">${reply.message}</p>` : many ? placesView(card, here, on) : stepsView(places[0], sections, on)}
      <textarea aria-label=${reply ? "Your answer" : "What do you want here?"} maxlength=${MAX_TEXT}
        placeholder=${reply ? "Your answer" : many ? "“Make 2 look like 1”" : "What do you want here?"}
        .value=${text} ?readonly=${card.sending} @input=${input} @keydown=${key}></textarea>
      ${pictures.length ? html`<div class="pics">${pictures.map((picture) => html`
        <div>${picture.preview}<button class="x" aria-label="Remove ${picture.name}" @click=${() => on.removePicture(picture)}>×</button></div>`)}</div>` : nothing}
      ${searching && !list.length ? html`<span class="muted">No shortcut with that name.</span>` : nothing}
      ${list.length ? html`<div class="chips">${list.map((s, i) => html`
        <button class="chip ${searching && i === card.at ? "at" : ""}" title=${s.text} ?disabled=${card.sending}
          @click=${() => on.send(textOf(s, card))}>${s.name}</button>`)}</div>` : nothing}
      ${card.error ? html`<p class="error" role="alert">${card.error}</p>` : nothing}
      <div class="row">
        ${reply ? nothing : html`
          <label class="icon" title="Add a picture, or paste one">
            <input type="file" accept="image/png,image/jpeg,image/webp" multiple class="hidden" aria-label="Add a picture"
              ?disabled=${pictures.length >= MAX_PICTURES}
              @change=${(e) => { addFiles(e, e.target.files); e.target.value = ""; }}>${icon("picture")}
          </label>
          ${text.trim() && !searching
            ? html`<button class="link" ?disabled=${card.saved} @click=${on.saveShortcut}>${card.saved ? "Saved as shortcut" : "Save as shortcut"}</button>`
            : html`<span class="muted keys">${places.length < MAX_PLACES ? "Shift+click for more" : ""}</span>`}`}
        <button class="btn end" @click=${on.close}>Cancel</button>
        <button class="btn main" ?disabled=${!canSend} @click=${() => on.send(text)}>${card.sending ? "Sending" : "Send"}</button>
      </div>
    </div>`;
}

function placesView(card, here, on) {
  return html`<div class="places">${card.places.map((p, i) => html`
    <span class="place"><b>${i + 1}</b>${p.place.title}
      ${p.place.pageUrl === here ? nothing : html`<span class="muted">on ${p.place.pageUrl}</span>`}
      <button class="x" aria-label="Remove place ${i + 1}" @click=${() => on.removePlace(p)}>×</button>
    </span>`)}</div>`;
}

function stepsView(place, sections, on) {
  const steps = stepsOf(place, sections);
  if (steps.length < 2) return html`<b>${place.place.title}</b>`;
  return html`<div class="path" role="group" aria-label="How much is picked">${steps.map((step, i) => html`
    ${i ? html`<span aria-hidden="true">›</span>` : nothing}
    <button aria-pressed=${isStep(step, place.target)} @click=${() => on.resizeTo(step)}>${step.label}</button>`)}</div>`;
}

const isStep = (step, target) => (step.section ? step.section === target.section : !target.section && step.element === target.element);

/** The steps from what was clicked out to its section. They stay the same when a larger step is chosen. */
function stepsOf(place, sections) {
  if (place.target?.kind !== "element" || !place.clicked?.isConnected) return [];
  return pathOf(place.clicked, sections);
}

/** The step next to the one that is picked now: 1 for larger, -1 for smaller. Null at the end. */
export function nextStep(place, sections, by) {
  const steps = stepsOf(place, sections);
  return steps[steps.findIndex((step) => isStep(step, place.target)) + by] ?? null;
}

// ---- Pictures

/** Draws a picture in the size it is sent in, as `{ name, data, preview }`. Throws with a sentence when it can't be used. */
export async function readPicture(file) {
  let bitmap;
  try {
    bitmap = await createImageBitmap(file);
  } catch {
    throw new Error("That file isn't a picture that can be used. Use a PNG, JPG or WebP.");
  }
  const scale = Math.min(1, WIDEST / bitmap.width, (WIDEST * 3) / bitmap.height);
  const large = draw(bitmap, Math.max(1, Math.round(bitmap.width * scale)), Math.max(1, Math.round(bitmap.height * scale)));
  let blob = null;
  for (const [type, quality] of [["image/webp", 0.85], ["image/jpeg", 0.85], ["image/jpeg", 0.6]]) {
    blob = await new Promise((done) => large.toBlob(done, type, quality));
    // A browser that can't write WebP gives a PNG, which is much larger.
    if (blob?.type === type && blob.size <= MAX_BYTES) break;
    blob = null;
  }
  if (!blob) throw new Error("That picture is too large, even when made smaller.");
  return { name: (file.name || "picture").slice(0, 100), data: await toBase64(blob), preview: previewOf(bitmap) };
}

/** A picture that was kept while the page changed. */
export async function restorePicture({ name, data }) {
  const bytes = Uint8Array.from(atob(data), (c) => c.charCodeAt(0));
  return { name, data, preview: previewOf(await createImageBitmap(new Blob([bytes]))) };
}

export const takesMore = (card) => MAX_PICTURES - card.pictures.length;

function draw(bitmap, width, height) {
  const canvas = document.createElement("canvas");
  canvas.width = width;
  canvas.height = height;
  canvas.getContext("2d").drawImage(bitmap, 0, 0, width, height);
  return canvas;
}

/** A canvas and not an `img`, as the site's content security policy may refuse a picture that doesn't come from the site. */
function previewOf(bitmap) {
  const size = 124;
  const scale = Math.max(size / bitmap.width, size / bitmap.height);
  const canvas = document.createElement("canvas");
  canvas.width = size;
  canvas.height = size;
  const [width, height] = [bitmap.width * scale, bitmap.height * scale];
  canvas.getContext("2d").drawImage(bitmap, (size - width) / 2, (size - height) / 2, width, height);
  return canvas;
}

const toBase64 = (blob) => new Promise((done, failed) => {
  const reader = new FileReader();
  reader.onload = () => done(reader.result.slice(reader.result.indexOf(",") + 1));
  reader.onerror = () => failed(reader.error);
  reader.readAsDataURL(blob);
});
