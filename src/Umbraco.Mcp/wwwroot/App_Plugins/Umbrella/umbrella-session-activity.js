import { css, html, nothing, repeat } from "@umbraco-cms/backoffice/external/lit";
import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { UmbTextStyles } from "@umbraco-cms/backoffice/style";
import { PRODUCT_COLORS } from "./umbrella-tool-share.js";
import { KINDS, activityDays, dayName } from "./umbrella-sessions-filters.js";

/** One colour per kind of change, the same on the cards, the rows' badges and the timeline. */
export const KIND_COLORS = {
  created: "var(--uui-color-positive-standalone)",
  edited: "var(--uui-color-default)",
  published: PRODUCT_COLORS.automate,
  moved: PRODUCT_COLORS.forms,
};

/** `style` for an element that shows a kind: its colour, for `kindStyles`. */
export const kindColor = (kind) => `--kind: ${KIND_COLORS[kind] ?? "var(--uui-color-border-emphasis)"}`;

/** A kind's icon and tint. Mixed with the text colour, the icon stands out in both themes. */
export const kindStyles = css`
  .kind-icon {
    color: color-mix(in srgb, var(--kind) 75%, var(--uui-color-text));
  }
  .kind-tint {
    background: color-mix(in srgb, var(--kind) 16%, var(--uui-color-surface));
  }
`;

/**
 * Sessions' "What AI changed": a card per kind of change and a bar per day, each also a filter. A change can be of several
 * kinds, so the cards are never added up.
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
    // The strips and bars grow once; without this they would again each time the tab is shown.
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

  #renderCard(k) {
    const count = this.summary.kinds[k.id];
    const pressed = this.kind === k.id;
    return html`<button
      type="button"
      class="card ${pressed ? "is-pressed" : ""}"
      style=${kindColor(k.id)}
      aria-pressed=${pressed ? "true" : "false"}
      ?disabled=${!count && !pressed}
      @click=${() => this.#pick({ kind: pressed ? "" : k.id })}
    >
      <span class="strip-clip" aria-hidden="true"><span class="strip"></span></span>
      <span class="card-head">
        <span class="card-icon kind-tint"><umb-icon class="kind-icon" name=${k.icon} aria-hidden="true"></umb-icon></span>
        <span class="card-name">${k.label}</span>
        ${pressed ? html`<umb-icon class="check" name="icon-check" aria-hidden="true"></umb-icon>` : nothing}
      </span>
      <span class="card-foot">
        <strong class="number">${count}</strong>
        <span class="muted small">${count === 1 ? "change" : "changes"}</span>
      </span>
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
      <div class="cards">${KINDS.map((k) => this.#renderCard(k))}</div>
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
      .cards {
        display: grid;
        grid-template-columns: repeat(4, minmax(0, 1fr));
        gap: var(--uui-size-space-3);
      }
      @container (max-width: 52rem) {
        .cards {
          grid-template-columns: repeat(2, minmax(0, 1fr));
        }
      }
      /* As the Overview's product tiles: a coloured strip on top, the name, and what it holds. */
      .card {
        position: relative;
        display: flex;
        flex-direction: column;
        align-items: stretch;
        gap: var(--uui-size-space-3);
        min-width: 0;
        padding: calc(var(--uui-size-space-3) + 2px) var(--uui-size-space-4) var(--uui-size-space-3);
        border: 1px solid var(--uui-color-border);
        border-radius: var(--uui-border-radius);
        background: var(--uui-color-surface-alt);
        font: inherit;
        color: var(--uui-color-text);
        text-align: left;
        cursor: pointer;
        transition: background-color 120ms ease, border-color 120ms ease;
      }
      .card:hover:not(:disabled) {
        border-color: var(--kind);
      }
      .card:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: 2px;
      }
      .card.is-pressed {
        border-color: var(--kind);
        box-shadow: inset 0 0 0 1px var(--kind);
        background: color-mix(in srgb, var(--kind) 14%, var(--uui-color-surface));
      }
      .card:disabled {
        cursor: default;
      }
      /* Quiet, and still readable. */
      .card:disabled .card-name,
      .card:disabled .number {
        color: color-mix(in srgb, var(--uui-color-text) 65%, var(--uui-color-surface));
      }
      .card:disabled .strip,
      .card:disabled .card-icon {
        opacity: 0.45;
      }
      .strip-clip {
        position: absolute;
        inset: -1px;
        border-radius: inherit;
        overflow: hidden;
        pointer-events: none;
      }
      .strip {
        position: absolute;
        inset: 0 0 auto;
        height: 3px;
        background: var(--kind);
        transform-origin: left;
      }
      .card-head {
        display: flex;
        align-items: center;
        gap: var(--uui-size-space-3);
        min-width: 0;
      }
      .card-icon {
        display: inline-grid;
        place-items: center;
        flex: none;
        width: 1.75rem;
        height: 1.75rem;
        border-radius: 50%;
      }
      .card-name {
        flex: 1;
        min-width: 0;
        font-weight: 700;
        line-height: 1.2;
      }
      .check {
        flex: none;
      }
      /* At the bottom, so the numbers stay in line when a name takes two lines. */
      .card-foot {
        margin-top: auto;
        display: flex;
        align-items: baseline;
        gap: var(--uui-size-space-2);
      }
      .number {
        font-size: var(--uui-type-h4-size);
        line-height: 1;
        font-variant-numeric: tabular-nums;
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
        background: var(--uui-color-current);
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
        .grow .strip {
          animation: grow-x 500ms ease both;
        }
        .grow .bar {
          animation: grow-y 500ms ease both;
        }
      }
      @keyframes grow-x {
        from {
          transform: scaleX(0);
        }
      }
      @keyframes grow-y {
        from {
          transform: scaleY(0);
        }
      }
      @media (prefers-reduced-motion: reduce) {
        .bar,
        .card {
          transition: none;
        }
      }
    `,
  ];
}

customElements.define("umbrella-session-activity", UmbrellaSessionActivityElement);
export default UmbrellaSessionActivityElement;
