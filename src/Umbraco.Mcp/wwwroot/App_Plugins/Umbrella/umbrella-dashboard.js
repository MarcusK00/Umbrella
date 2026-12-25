import { css, html } from "@umbraco-cms/backoffice/external/lit";
import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { UmbTextStyles } from "@umbraco-cms/backoffice/style";
import "./umbrella-overview.js";
import "./umbrella-tool-groups.js";
import "./umbrella-sessions.js";

// Set when a link in a view leads out of the dashboard, so that the browser's back button returns to that view.
let returnTo = null;

const VIEWS = [
  { id: "overview", label: "Overview", icon: "icon-grid" },
  { id: "tool-groups", label: "Permissions", icon: "icon-lock" },
  { id: "sessions", label: "Sessions", icon: "icon-history" },
];

/**
 * Settings → Umbrella: a small view switcher, Overview over Permissions and Sessions, and the three views. The banners of
 * Overview and Sessions sit beside the switcher while there is room, under it when there isn't.
 */
export class UmbrellaDashboardElement extends UmbLitElement {
  static properties = {
    _tab: { state: true },
  };

  constructor() {
    super();
    this._tab = returnTo ?? "overview";
    returnTo = null;
  }

  async #show(tab, { reload = true } = {}) {
    if (tab === this._tab) return;
    // Leaving Permissions with unsaved changes asks first.
    if (this._tab === "tool-groups" && (await this.shadowRoot?.querySelector("umbrella-tool-groups")?.confirmLeave()) === false) {
      return;
    }
    this._tab = tab;
    this.updateComplete.then(this.#measureLayout);
    // Settings changed on Permissions show in the Overview's MCP Users table.
    if (tab === "overview") this.shadowRoot?.querySelector("umbrella-overview")?.reload();
    // New sessions since the last visit.
    if (tab === "sessions" && reload) this.shadowRoot?.querySelector("umbrella-sessions")?.reload();
  }

  /**
   * Fills the backoffice's scroll area, so Permissions' footer sits at the bottom even when the page is short.
   */
  #scrollArea = null;
  #resizeObserver = new ResizeObserver(() => this.#measureLayout());

  connectedCallback() {
    super.connectedCallback();
    window.addEventListener("resize", this.#measureLayout);
    if (this.hasUpdated) this.#observeScrollArea();
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    window.removeEventListener("resize", this.#measureLayout);
    this.#resizeObserver.disconnect();
    this.#scrollArea = null;
  }

  firstUpdated() {
    const seg = this.shadowRoot?.querySelector(".segmented");
    if (seg) this.#resizeObserver.observe(seg);
    this.#observeScrollArea();
    // Back from a link out: nothing else loads the list.
    if (this._tab === "sessions") this.shadowRoot?.querySelector("umbrella-sessions")?.reload();
  }

  #observeScrollArea() {
    this.#scrollArea = this.#findScrollArea();
    if (this.#scrollArea) this.#resizeObserver.observe(this.#scrollArea);
    this.#measureLayout();
  }

  /** The nearest ancestor that scrolls, across shadow roots and slots (Umbraco's uui-scroll-container). */
  #findScrollArea() {
    let node = this;
    while ((node = node.assignedSlot ?? (node.parentNode instanceof ShadowRoot ? node.parentNode.host : node.parentElement))) {
      if (/(auto|scroll)/.test(getComputedStyle(node).overflowY)) return node;
    }
    return null;
  }

  #measureLayout = () => {
    this.#measureHeight();
    this.#measureSubnav();
  };

  #measureSubnav() {
    const seg = this.shadowRoot?.querySelector(".segmented");
    if (!seg) return;
    const height = Math.ceil(seg.getBoundingClientRect().height);
    if (height > 0) {
      this.style.setProperty("--umbrella-subnav-offset", `${height + 16}px`);
      this.style.setProperty("--umbrella-subnav-height", `${height}px`);
    }
  }

  #measureHeight = () => {
    const area = this.#scrollArea;
    const height = area
      ? area.clientHeight - (this.getBoundingClientRect().top - area.getBoundingClientRect().top + area.scrollTop)
      : window.innerHeight - Math.max(0, this.getBoundingClientRect().top);
    this.style.setProperty("--umbrella-height", `${Math.max(0, Math.round(height))}px`);
  };

  /** The Overview's "Edit permissions": open Permissions with that API user (and optional product) selected. */
  async #editPermissions(e) {
    await this.#show("tool-groups");
    const toolGroups = this.shadowRoot?.querySelector("umbrella-tool-groups");
    await toolGroups?.selectUser(e.detail.key, e.detail.productId);
    toolGroups?.focusEditor();
  }

  /** The Overview's "Sessions": open the Sessions tab with that API user's sessions. */
  async #showSessions(e) {
    // selectUser loads by itself.
    await this.#show("sessions", { reload: false });
    const sessions = this.shadowRoot?.querySelector("umbrella-sessions");
    sessions?.selectUser(e.detail.key);
    sessions?.focusList();
  }

  render() {
    return html`
      <div class="subnav ${this._tab === "tool-groups" ? "is-tool-groups" : ""}" role="navigation" aria-label="Umbrella views">
        <div class="segmented" role="group" aria-label="View selector">
          ${VIEWS.map((v) => {
            const active = this._tab === v.id;
            return html`<button
              type="button"
              class="seg-btn"
              aria-pressed=${active ? "true" : "false"}
              @click=${() => this.#show(v.id)}
            >
              <umb-icon name=${v.icon}></umb-icon>
              <span>${v.label}</span>
            </button>`;
          })}
        </div>
      </div>
      <umbrella-overview
        ?hidden=${this._tab !== "overview"}
        @umbrella-edit-permissions=${this.#editPermissions}
        @umbrella-show-sessions=${this.#showSessions}
      ></umbrella-overview>
      <umbrella-tool-groups ?hidden=${this._tab !== "tool-groups"}></umbrella-tool-groups>
      <umbrella-sessions ?hidden=${this._tab !== "sessions"} @umbrella-open-item=${() => (returnTo = "sessions")}></umbrella-sessions>
    `;
  }

  static styles = [
    UmbTextStyles,
    css`
      :host {
        position: relative;
        display: flex;
        flex-direction: column;
        min-height: var(--umbrella-height, auto);
        container-type: inline-size;
      }
      [hidden] {
        display: none !important;
      }
      /* At the top left, above the content: over the Permissions sidebar, or beside a view's banner. */
      .subnav {
        position: absolute;
        top: var(--uui-size-layout-1);
        left: var(--uui-size-layout-1);
        display: flex;
        width: 18rem;
        z-index: 2;
      }
      umbrella-overview,
      umbrella-sessions {
        --umbrella-banner-inset: calc(18rem + var(--uui-size-layout-1));
        --umbrella-banner-height: var(--umbrella-subnav-height, 74px);
      }
      /* No room for the banner beside the switcher: under it, at full width. */
      @container (max-width: 53rem) {
        .subnav:not(.is-tool-groups) {
          position: static;
          width: auto;
          padding: var(--uui-size-layout-1) var(--uui-size-layout-1) 0;
        }
        umbrella-overview,
        umbrella-sessions {
          --umbrella-banner-inset: 0px;
          --umbrella-banner-height: auto;
        }
      }
      /* On Permissions, the sidebar is under the switcher while there is a sidebar. */
      @media (max-width: 56rem) {
        .subnav.is-tool-groups {
          position: static;
          width: auto;
          padding: var(--uui-size-layout-1) var(--uui-size-layout-1) 0;
        }
      }
      /* Overview across the top, Permissions and Sessions as equal halves under it; 18rem as Permissions' sidebar. */
      .segmented {
        display: grid;
        grid-template-columns: repeat(2, minmax(0, 1fr));
        width: 18rem;
        max-width: 100%;
        box-sizing: border-box;
        gap: 4px;
        padding: 4px;
        background: var(--uui-color-surface);
        border: 1px solid var(--uui-color-border);
        border-radius: var(--uui-border-radius);
        box-shadow: var(--uui-shadow-depth-1);
      }
      .seg-btn:first-child {
        grid-column: 1 / -1;
      }
      .seg-btn {
        display: inline-flex;
        justify-content: center;
        align-items: center;
        gap: var(--uui-size-space-2);
        min-width: 0;
        height: 30px;
        padding: 0 var(--uui-size-space-3);
        border: 0;
        border-radius: calc(var(--uui-border-radius) - 1px);
        background: transparent;
        font: inherit;
        font-weight: 600;
        color: var(--uui-color-text-alt);
        cursor: pointer;
        white-space: nowrap;
        transition: background-color 120ms ease, color 120ms ease;
      }
      .seg-btn:hover {
        color: var(--uui-color-text);
        background: var(--uui-color-surface-alt);
      }
      .seg-btn:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: 1px;
      }
      .seg-btn[aria-pressed="true"] {
        background: var(--uui-color-current);
        color: var(--uui-color-current-contrast);
      }
      umbrella-tool-groups {
        flex: 1;
      }
    `,
  ];
}

customElements.define("umbrella-dashboard", UmbrellaDashboardElement);
export default UmbrellaDashboardElement;
