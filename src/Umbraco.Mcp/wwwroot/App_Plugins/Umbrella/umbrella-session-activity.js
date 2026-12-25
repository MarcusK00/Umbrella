import { css, html, nothing, repeat } from "@umbraco-cms/backoffice/external/lit";
import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { UmbTextStyles } from "@umbraco-cms/backoffice/style";
import { KINDS, activityDays, dayName } from "./umbrella-sessions-filters.js";

/**
 * A colour per kind of change, the same in the panel, on the rows' badges and on the timeline, in UUI's own meanings:
 * created is positive, moved or deleted danger, the rest neutral and told apart by their icons. The products' colours
 * mean products, so none is used here.
 */
export const KIND_COLORS = {
  created: "var(--uui-color-positive-standalone)",
  edited: "var(--uui-color-text)",
  published: "var(--uui-color-text)",
  moved: "var(--uui-color-danger-standalone)",
};

/** `style` for an element that shows a kind: its colour, for `kindStyles`. */
export const kindColor = (kind) => `--kind: ${KIND_COLORS[kind] ?? "var(--uui-color-border-emphasis)"}`;

/** A kind's icon and tint. Mixed with the text colour, the icon stands out in both themes. */
export const kindStyles = css`
  .kind-icon {
    color: color-mix(in srgb, var(--kind) 75%, var(--uui-color-text));
  }
  .kind-tint {
    background: color-mix(in srgb, var(--kind) 12%, var(--uui-color-surface));
  }
`;

/**
 * Sessions' "What AI changed": one panel with a part per kind of change, and a bar per day, each also a filter. A change
 * can be of several kinds, so the parts are never added up.
 *
 * Properties: `summary` (the answer of `GET mcp/sessions/summary`), `kind` and `day` (the filters in use, "" for none).
 * Events: `pick` with `{ kind }` or `{ day }`, "" to take the filter off.
 */
export class UmbrellaSessionActivityElement extends UmbLitElement {
  static properties = {
    summary: { attribute: false },
    kind: { attribute: false },
    day: { attribute: false },
    _grown: { state: true },
  };

  #timer;
  #days = null;
  // Today is at the end of a chart that scrolls, also after it was laid out while the tab was hidden.
  #resizeObserver = new ResizeObserver(([entry]) => {
    if (entry.contentRect.width) entry.target.scrollLeft = entry.target.scrollWidth;
  });

  constructor() {
    super();
    this.summary = null;
    this.kind = "";
    this.day = "";
    // The bars grow once; without this they would again each time the tab is shown.
    this._grown = false;
  }

  updated() {
    const days = this.shadowRoot.querySelector(".days");
    if (days !== this.#days) {
      this.#resizeObserver.disconnect();
      if (days) this.#resizeObserver.observe(days);
      this.#days = days;
    }
    if (this._grown || this.#timer || !this.summary) return;
    this.#timer = setTimeout(() => (this._grown = true), 800);
  }

  connectedCallback() {
    super.connectedCallback();
    this.requestUpdate();
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    this.#resizeObserver.disconnect();
    this.#days = null;
    clearTimeout(this.#timer);
    this.#timer = undefined;
  }

  #pick(detail) {
    this.dispatchEvent(new CustomEvent("pick", { detail }));
  }

  #renderKind(k) {
    const count = this.summary.kinds[k.id];
    const pressed = this.kind === k.id;
    return html`<button
      type="button"
      class="kind"
      style=${kindColor(k.id)}
      aria-pressed=${pressed ? "true" : "false"}
      ?disabled=${!count && !pressed}
      @click=${() => this.#pick({ kind: pressed ? "" : k.id })}
    >
      <span class="kind-circle kind-tint"><umb-icon class="kind-icon" name=${k.icon} aria-hidden="true"></umb-icon></span>
      <strong class="number">${count}</strong>
      <span class="kind-name">${k.label}</span>
    </button>`;
  }

  #renderDays() {
    const days = activityDays(this.summary.hours, new Date(), this.summary.retentionDays);
    return html`<div class="activity">
      <div class="activity-head">
        <h3>Changes by day</h3>
        <span class="muted small">${dayName(days[0].key)} – ${dayName(days.at(-1).key)}</span>
      </div>
      <div class="days" role="group" aria-label="Changes by day">
        ${repeat(
          days,
          (d) => d.key,
          (d, i) => {
            const pressed = this.day === d.key;
            return html`<button
              type="button"
              class="day ${pressed ? "is-pressed" : ""} ${(days.length - 1 - i) % 2 ? "is-odd" : ""}"
              aria-pressed=${pressed ? "true" : "false"}
              aria-label=${d.label}
              title=${d.label}
              ?disabled=${!d.changes && !pressed}
              @click=${() => this.#pick({ day: pressed ? "" : d.key })}
            >
              <span class="track"><span class="bar" style="height: ${d.changes ? Math.max(8, Math.round(d.share * 100)) : 0}%"></span></span>
              <span class="tick">${d.tick}</span>
            </button>`;
          },
        )}
      </div>
    </div>`;
  }

  render() {
    if (!this.summary) return nothing;
    const days = this.summary.retentionDays;
    return html`<uui-box headline="What AI changed" headline-variant="h2" class=${this._grown ? "" : "grow"}>
      <span slot="header-actions" class="muted small">${days === 1 ? "Last day" : `Last ${days} days`}</span>
      <div class="kinds" role="group" aria-label="Changes by kind">${KINDS.map((k) => this.#renderKind(k))}</div>
      ${this.#renderDays()}
    </uui-box>`;
  }

  static styles = [
    UmbTextStyles,
    kindStyles,
    css`
      :host {
        display: block;
        container-type: inline-size;
      }
      .muted {
        color: var(--uui-color-text-alt);
      }
      .small {
        font-size: var(--uui-type-small-size);
      }
      /* One panel: the gaps let the border colour through as dividers, also when the parts are two by two. */
      .kinds {
        display: grid;
        grid-template-columns: repeat(4, minmax(0, 1fr));
        gap: 1px;
        border: 1px solid var(--uui-color-border);
        border-radius: calc(var(--uui-border-radius) * 3);
        background: var(--uui-color-border);
        overflow: hidden;
      }
      @container (max-width: 40rem) {
        .kinds {
          grid-template-columns: repeat(2, minmax(0, 1fr));
        }
      }
      .kind {
        display: flex;
        flex-direction: column;
        align-items: center;
        gap: var(--uui-size-space-2);
        min-width: 0;
        padding: var(--uui-size-space-5) var(--uui-size-space-3) var(--uui-size-space-4);
        border: 0;
        background: var(--uui-color-surface);
        font: inherit;
        color: var(--uui-color-text);
        text-align: center;
        cursor: pointer;
        transition: background-color 120ms ease, color 120ms ease;
      }
      .kind:hover:not(:disabled) {
        background: var(--uui-color-surface-alt);
      }
      /* Inside the part: the panel clips what sticks out. */
      .kind:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: -3px;
      }
      /*
       * As the view switcher shows what is chosen, a tenth of the way to the surface: in the dark theme white text on
       * the current colour alone is just under 4.5:1.
       */
      .kind[aria-pressed="true"],
      .kind[aria-pressed="true"]:hover {
        background: color-mix(in srgb, var(--uui-color-current) 90%, var(--uui-color-surface));
        color: var(--uui-color-current-contrast);
      }
      .kind[aria-pressed="true"] .kind-circle {
        background: var(--uui-color-surface);
      }
      .kind:disabled {
        cursor: default;
        color: color-mix(in srgb, var(--uui-color-text) 65%, var(--uui-color-surface));
      }
      .kind:disabled .kind-circle {
        opacity: 0.45;
      }
      .kind-circle {
        display: inline-grid;
        place-items: center;
        width: 3rem;
        height: 3rem;
        margin-bottom: var(--uui-size-space-1);
        border-radius: 50%;
        font-size: 1.25rem;
      }
      .number {
        font-size: var(--uui-type-h3-size);
        line-height: 1;
        font-variant-numeric: tabular-nums;
      }
      .kind-name {
        line-height: 1.3;
      }

      .activity {
        margin-top: var(--uui-size-space-5);
      }
      .activity-head {
        display: flex;
        flex-wrap: wrap;
        align-items: baseline;
        justify-content: space-between;
        gap: var(--uui-size-space-3);
      }
      h3 {
        margin: 0;
        font-size: var(--uui-type-small-size);
        font-weight: 700;
      }
      /* Each bar's button is at least 24px wide; more days than fit scroll. */
      .days {
        display: flex;
        gap: 2px;
        overflow-x: auto;
        padding: 3px 3px 0;
      }
      .day {
        flex: 1 0 24px;
        display: flex;
        flex-direction: column;
        align-items: center;
        gap: 4px;
        min-width: 0;
        padding: 4px 2px 2px;
        border: 0;
        border-radius: var(--uui-border-radius);
        background: transparent;
        font: inherit;
        color: var(--uui-color-text);
        cursor: pointer;
      }
      .day:hover:not(:disabled) {
        background: var(--uui-color-surface-alt);
      }
      .day:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: 1px;
      }
      .day:disabled {
        cursor: default;
      }
      .track {
        display: flex;
        align-items: flex-end;
        justify-content: center;
        width: 100%;
        height: 3rem;
        border-bottom: 1px solid var(--uui-color-border);
      }
      .bar {
        display: block;
        width: min(100%, 1.5rem);
        border-radius: 3px 3px 0 0;
        background: var(--uui-color-default);
        transform-origin: bottom;
        transition: height 200ms ease;
      }
      /* A day without changes: a flat stub. */
      .day:disabled .bar {
        height: 2px !important;
        background: var(--uui-color-border-emphasis);
      }
      .day.is-pressed,
      .day.is-pressed:hover:not(:disabled) {
        background: color-mix(in srgb, var(--uui-color-current) 90%, var(--uui-color-surface));
        color: var(--uui-color-current-contrast);
      }
      .day.is-pressed .bar {
        background: currentColor;
      }
      .tick {
        font-size: var(--uui-type-small-size);
        line-height: 1.2;
        font-variant-numeric: tabular-nums;
      }
      .day.is-pressed .tick {
        font-weight: 700;
      }
      .day:disabled .tick {
        color: color-mix(in srgb, var(--uui-color-text) 65%, var(--uui-color-surface));
      }
      @container (max-width: 36rem) {
        .day.is-odd .tick {
          visibility: hidden;
        }
      }

      @media (prefers-reduced-motion: no-preference) {
        .grow .bar {
          animation: grow-y 500ms ease both;
        }
      }
      @keyframes grow-y {
        from {
          transform: scaleY(0);
        }
      }
      @media (prefers-reduced-motion: reduce) {
        .bar,
        .kind {
          transition: none;
        }
      }
    `,
  ];
}

customElements.define("umbrella-session-activity", UmbrellaSessionActivityElement);
export default UmbrellaSessionActivityElement;
