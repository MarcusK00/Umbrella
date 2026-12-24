import { css, html, nothing, repeat } from "@umbraco-cms/backoffice/external/lit";
import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { UmbTextStyles } from "@umbraco-cms/backoffice/style";
import { formatDate } from "./umbrella-api.js";
import { LEVEL_LABELS, formatRelative, glyphStyles, levelGlyph, tools } from "./umbrella-access.js";
import { ACTIVE_WITHIN_DAYS, activityStatus } from "./umbrella-activity.js";
import { TEXT as POINT_AND_ASK, askerOf } from "./umbrella-point-and-ask.js";

const STATE_TAGS = { disabled: "Disabled", lockedOut: "Locked out" };

/**
 * The Overview's API users table: one row per API user an MCP server connected as, then the API users the New connection
 * flow created that have not connected yet. The name cell carries how recently the user connected (Active, Idle or
 * Waiting, `umbrella-activity.js`); one column per active product, where "Default" stays quiet, custom settings show the
 * level in bold (its text lines up with "Default", the icon hangs to its left), and a product switched off for the user
 * shows "Disabled" the same way, greyed out. Clicking a row (or its chevron) slides open a bar under it with the user's actions; one row is
 * open at a time. The bar is one line: Edit permissions (Enable API user for a disabled one), Sessions, Info and a More
 * menu with New secret, Disable API user and Forget connection. A tag by the name says that somebody uses Point & ask
 * with the connection. Details live in the Info modal.
 *
 * Events (bubbling): `edit-permissions` { key }, `sessions`, `info`, `new-secret`, `toggle-disabled` and `forget`,
 * each { key }.
 */
export class UmbrellaAccessTableElement extends UmbLitElement {
  static properties = {
    users: { attribute: false },
    products: { attribute: false },
    busy: { attribute: false },
    canManageUsers: { attribute: false },
    pointAndAsk: { attribute: false },
    _expanded: { state: true },
  };

  constructor() {
    super();
    this.users = [];
    this.products = [];
    this.busy = false;
    this.canManageUsers = false;
    this.pointAndAsk = null;
    this._expanded = null;
  }

  #emit(type, key) {
    this.dispatchEvent(new CustomEvent(type, { detail: { key }, bubbles: true, composed: false }));
  }

  // The bar under a row is as wide as the table, or as what shows of it where the table scrolls sideways.
  #resizeObserver = new ResizeObserver(() => {
    const table = this.shadowRoot.querySelector("uui-table");
    const scroll = this.shadowRoot.querySelector(".scroll");
    const width = Math.min(table?.offsetWidth ?? 0, scroll?.clientWidth ?? 0);
    if (width) this.style.setProperty("--umbrella-row-width", `${width}px`);
  });

  firstUpdated() {
    const table = this.shadowRoot.querySelector("uui-table");
    if (table) this.#resizeObserver.observe(table);
    this.#resizeObserver.observe(this.shadowRoot.querySelector(".scroll"));
  }

  updated(changed) {
    // A menu lives in the top layer, so it would stay open over a row that closed under it.
    if (changed.has("_expanded")) {
      for (const menu of this.shadowRoot.querySelectorAll(".more-menu:popover-open")) menu.hidePopover();
    }
    for (const button of this.shadowRoot.querySelectorAll(".more-btn")) {
      this.#describeMenuButton(button, button.nextElementSibling?.matches(":popover-open") ?? false);
    }
  }

  /** `uui-button` passes neither attribute to the button inside it, which is what screen readers meet. */
  async #describeMenuButton(button, open) {
    await button.updateComplete;
    const inner = button.shadowRoot?.querySelector("button");
    inner?.setAttribute("aria-haspopup", "menu");
    inner?.setAttribute("aria-expanded", String(open));
  }

  #onMenuToggle(e) {
    const menu = e.currentTarget;
    const open = e.newState === "open";
    this.#describeMenuButton(menu.previousElementSibling, open);
    // As in any menu: start on the first item.
    if (open) menu.querySelector("uui-menu-item:not([disabled])")?.focus();
  }

  #onMenuKey(e) {
    const menu = e.currentTarget;
    if (e.key === "Tab") {
      // Leaving the menu closes it; the Tab then goes on from the More button.
      menu.previousElementSibling.shadowRoot?.querySelector("button")?.focus();
      menu.hidePopover();
      return;
    }
    const items = [...menu.querySelectorAll("uui-menu-item:not([disabled])")];
    const at = items.indexOf(e.target);
    const next = {
      ArrowDown: (at + 1) % items.length,
      ArrowUp: (at - 1 + items.length) % items.length,
      Home: 0,
      End: items.length - 1,
    }[e.key];
    if (next === undefined) return;
    e.preventDefault();
    items[next]?.focus();
  }

  /** Closes the menu and leaves the keyboard on More, where a sidebar or a question returns it to. */
  async #choose(e, type, key) {
    const menu = e.currentTarget.closest(".more-menu");
    menu.hidePopover();
    await menu.previousElementSibling.focus();
    this.#emit(type, key);
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    this.#resizeObserver.disconnect();
  }

  #toggle(key) {
    this._expanded = this._expanded === key ? null : key;
  }

  /** A click anywhere on the row opens or closes its details, except in the actions cell, which has its own buttons. */
  #onRowClick(e, key) {
    if (e.composedPath().some((el) => el.classList?.contains("actions"))) return;
    if (window.getSelection?.()?.toString()) return;
    this.#toggle(key);
  }

  /** The products an API user's settings can cover: installed and enabled, in the site's order. */
  #columns() {
    return this.products.filter((p) => p.installed && p.enabled);
  }

  /**
   * The tooltip goes on the content, not on `uui-table-cell`: the cell removes its own `title` whenever its text fits.
   */
  #renderCellContent(primary, isMuted = false, title = "") {
    return html`<div class="cell-primary ${isMuted ? "is-muted" : ""}" title=${title}>${primary}</div>`;
  }

  /** The line under the name: a status dot and how recently the user's MCP server connected. */
  #renderActivity(u) {
    const status = activityStatus(u);
    if (status === "waiting") {
      return html`<div class="activity is-waiting"><span class="dot" aria-hidden="true"></span>Waiting for first connection</div>`;
    }
    const label = status === "active" ? "Active" : "Idle";
    const title = `Last connected ${formatDate(u.lastConnected)}. Active means connected in the last ${ACTIVE_WITHIN_DAYS} days.`;
    return html`<div class="activity is-${status}" title=${title}>
      <span class="dot" aria-hidden="true"></span>${label} · ${formatRelative(u.lastConnected)}
    </div>`;
  }

  #renderUserCell(u, product) {
    const a = u.access?.find((x) => x.productId === product.id);
    if (!a) {
      return html`<uui-table-cell class="product-col">
        ${this.#renderCellContent(html`<span>–</span>`, true, u.connected === false ? "Pending" : "Not reported")}
      </uui-table-cell>`;
    }
    if (a.sectionAccess === false) {
      const title = `None of this API user's user groups grant the ${product.displayName} section, so it gets no ${product.displayName} tools.`;
      return html`<uui-table-cell class="product-col">${this.#renderCellContent(html`<span>No access</span>`, true, title)}</uui-table-cell>`;
    }
    const level = a.level ?? "full";
    const levelLabel = LEVEL_LABELS[level] ?? LEVEL_LABELS.full;
    const isOff = level === "off";
    const countDetail = !isOff && a.toolCount !== null && a.toolCount !== undefined ? ` · ${tools(a.toolCount)}` : "";
    if (a.scope !== "user") {
      const title = `Follows default permissions for ${product.displayName}: ${levelLabel}${countDetail}`;
      return html`<uui-table-cell class="product-col">${this.#renderCellContent(html`<span>Default</span>`, true, title)}</uui-table-cell>`;
    }
    if (isOff) {
      const title = `Disabled for this API user: its MCP server doesn't load ${product.displayName}.`;
      return html`<uui-table-cell class="product-col">
        <div class="cell-primary is-custom is-off" title=${title}>
          <span class="level">${levelGlyph("off")}<span>Disabled</span></span>
        </div>
      </uui-table-cell>`;
    }
    const switchedOff = a.disabledToolCount > 0 ? a.disabledToolCount : 0;
    const title = `Custom settings for ${product.displayName}: ${levelLabel}${countDetail}${switchedOff ? ` (${switchedOff} switched off)` : ""}`;
    return html`<uui-table-cell class="product-col">
      <div class="cell-primary is-custom" title=${title}>
        <span class="level">${levelGlyph(level)}<span>${levelLabel}</span></span>
        ${switchedOff ? html`<span class="level-note">· ${switchedOff} off</span>` : nothing}
      </div>
    </uui-table-cell>`;
  }

  /**
   * The bar under an opened row: what can be done with this API user, on one line. What is used less, and the account
   * actions (Disable API user and Forget connection, both confirmed first by the Overview), are in the More menu. A
   * disabled user has nothing to edit, so Enable API user takes that place.
   */
  #renderActions(u) {
    const disabled = u.state === "disabled";
    const canToggle = this.canManageUsers && (u.state === "active" || disabled);
    const button = (type, label, icon, { busy = false, look = "outline" } = {}) =>
      html`<uui-button look=${look} label=${label} ?disabled=${busy} @click=${() => this.#emit(type, u.key)}>
        <span class="btn-content"><umb-icon name=${icon}></umb-icon><span>${label}</span></span>
      </uui-button>`;
    const primary = disabled
      ? canToggle
        ? button("toggle-disabled", "Enable API user", "icon-unlocked", { busy: this.busy, look: "primary" })
        : nothing
      : button("edit-permissions", "Edit permissions", "icon-edit", { look: "primary" });
    return html`<div class="row-bar" role="group" aria-label="Actions for ${u.name}">
      <div class="bar-buttons">
        ${primary} ${button("sessions", "Sessions", "icon-history")} ${button("info", "Info", "icon-info")}
        <uui-button class="more-btn" look="outline" label="More actions for ${u.name}" popovertarget="more-${u.key}">
          <span class="btn-content"><uui-symbol-more></uui-symbol-more><span>More</span></span>
        </uui-button>
        ${this.#renderMenu(u, canToggle && !disabled)}
      </div>
    </div>`;
  }

  /** Right after its button, so that Tab and focus go from the one into the other. */
  #renderMenu(u, canDisable) {
    const item = (type, label, icon, { busy = false, danger = false } = {}) =>
      html`<uui-menu-item
        class=${danger ? "is-danger" : ""}
        role="none"
        label=${label}
        ?disabled=${busy}
        @click-label=${(e) => this.#choose(e, type, u.key)}
      >
        <umb-icon slot="icon" name=${icon}></umb-icon>
      </uui-menu-item>`;
    return html`<uui-popover-container
      class="more-menu"
      id="more-${u.key}"
      placement="bottom-end"
      @toggle=${this.#onMenuToggle}
      @keydown=${this.#onMenuKey}
    >
      <umb-popover-layout>
        <div class="menu" role="menu" aria-label="More actions for ${u.name}">
          ${this.canManageUsers ? item("new-secret", "New secret", "icon-sync", { busy: this.busy }) : nothing}
          ${canDisable ? item("toggle-disabled", "Disable API user", "icon-lock", { busy: this.busy }) : nothing}
          ${this.canManageUsers ? html`<div class="menu-divider" role="separator"></div>` : nothing}
          ${item("forget", "Forget connection", "icon-trash", { busy: this.busy, danger: true })}
        </div>
      </umb-popover-layout>
    </uui-popover-container>`;
  }

  /**
   * Always rendered, so it can slide both ways. The bar sits in the first cell inside a zero-width box, so it spans the
   * whole row (`--umbrella-row-width`, measured from the table) without widening the name column, and sits above the
   * empty cells after it so they don't take its clicks.
   */
  #renderDetailRow(u, columns, open) {
    return html`<uui-table-row class="detail-row ${open ? "is-open" : ""}" id="details-${u.key}">
      <uui-table-cell class="detail-cell">
        <div class="slide"><div class="slide-inner" ?inert=${!open}><div class="bar-anchor">${this.#renderActions(u)}</div></div></div>
      </uui-table-cell>
      ${columns.map(() => html`<uui-table-cell class="detail-cell"></uui-table-cell>`)}
      <uui-table-cell class="detail-cell"></uui-table-cell>
    </uui-table-row>`;
  }

  #renderAsker(u) {
    const asker = askerOf(this.pointAndAsk, u.key);
    if (!asker?.enabled) return nothing;
    const title = `${asker.key === this.pointAndAsk.me ? "You use" : `${asker.name} uses`} ${POINT_AND_ASK.name} with this connection.`;
    return html`<uui-tag class="compact-tag" look="secondary" title=${title}>${POINT_AND_ASK.name}</uui-tag>`;
  }

  #renderUserRow(u, columns) {
    const open = this._expanded === u.key;
    return html`<uui-table-row
        class="user-row ${u.state === "disabled" ? "is-disabled" : ""} ${open ? "is-open" : ""}"
        @click=${(e) => this.#onRowClick(e, u.key)}
      >
        <uui-table-cell class="who-col">
          <div class="who">
            <uui-avatar name=${u.name}></uui-avatar>
            <div class="who-text">
              <div class="who-name">
                <strong class="user-name" title=${u.name}>${u.name}</strong>
                ${STATE_TAGS[u.state]
                  ? html`<uui-tag class="compact-tag" color="warning" look="primary">${STATE_TAGS[u.state]}</uui-tag>`
                  : nothing}
                ${this.#renderAsker(u)}
              </div>
              ${this.#renderActivity(u)}
            </div>
          </div>
        </uui-table-cell>
        ${columns.map((p) => this.#renderUserCell(u, p))}
        <uui-table-cell class="actions actions-col">
          <div class="row-actions">
            <uui-button
              class="expand-btn"
              look="default"
              compact
              label="${open ? "Hide" : "Show"} actions for ${u.name}"
              aria-expanded=${open ? "true" : "false"}
              aria-controls="details-${u.key}"
              @click=${() => this.#toggle(u.key)}
            >
              <uui-symbol-expand ?open=${open}></uui-symbol-expand>
            </uui-button>
          </div>
        </uui-table-cell>
      </uui-table-row>
      ${this.#renderDetailRow(u, columns, open)}`;
  }

  render() {
    const columns = this.#columns();
    return html`<div class="scroll" tabindex="0" role="region" aria-label="Tool access per API user">
      <uui-table aria-label="Tool access per API user">
        <uui-table-head>
          <uui-table-head-cell class="who-col">API user</uui-table-head-cell>
          ${columns.map(
            (p) => html`<uui-table-head-cell class="product-col">
              <span class="product">${p.displayName.replace(/^Umbraco /, "")}</span>
            </uui-table-head-cell>`,
          )}
          <uui-table-head-cell class="actions-col"><span class="visually-hidden">Actions</span></uui-table-head-cell>
        </uui-table-head>
        ${repeat(this.users, (u) => u.key, (u) => this.#renderUserRow(u, columns))}
      </uui-table>
    </div>`;
  }

  static styles = [
    UmbTextStyles,
    glyphStyles,
    css`
      :host {
        display: block;
      }
      .scroll {
        overflow-x: auto;
      }
      uui-table {
        width: 100%;
        min-width: max-content;
        --uui-table-cell-padding: var(--uui-size-space-3) var(--uui-size-space-4);
      }
      uui-table-head-cell {
        white-space: nowrap;
        vertical-align: middle;
        background: var(--uui-color-surface-alt);
      }
      uui-table-cell {
        vertical-align: middle;
      }
      .user-row {
        cursor: pointer;
        transition: background-color 120ms ease;
      }
      .user-row:hover,
      .user-row.is-open {
        background: var(--uui-color-surface-emphasis);
      }
      .user-row.is-disabled uui-avatar,
      .user-row.is-disabled .user-name,
      .user-row.is-disabled .activity,
      .user-row.is-disabled .product-col {
        opacity: 0.6;
      }

      .who-col {
        width: 30%;
      }
      .actions-col {
        width: 3rem;
      }
      .who {
        display: flex;
        align-items: center;
        gap: var(--uui-size-space-3);
        min-width: 13rem;
        max-width: 16rem;
      }
      .who-text {
        flex: 1;
        min-width: 0;
        display: flex;
        flex-direction: column;
        gap: 2px;
      }
      .who-name {
        display: flex;
        align-items: center;
        gap: var(--uui-size-space-2);
        min-width: 0;
      }
      .user-name {
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      uui-avatar {
        flex: none;
        font-size: 0.75rem;
        width: 2.25rem;
        height: 2.25rem;
      }

      .activity {
        display: flex;
        align-items: center;
        gap: 6px;
        font-size: var(--uui-type-small-size);
        color: var(--uui-color-text-alt);
        white-space: nowrap;
        overflow: hidden;
        text-overflow: ellipsis;
      }
      .dot {
        flex: none;
        width: 7px;
        height: 7px;
        border-radius: 50%;
        box-sizing: border-box;
      }
      .activity.is-active .dot {
        background: var(--uui-color-positive);
      }
      .activity.is-idle .dot {
        background: var(--uui-color-border-emphasis);
      }
      .activity.is-waiting .dot {
        border: 1.5px solid var(--uui-color-border-emphasis);
      }

      .product-col {
        white-space: nowrap;
      }
      .product-col .cell-primary {
        min-width: 6rem;
      }
      .cell-primary {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        line-height: 1.35rem;
        white-space: nowrap;
      }
      .cell-primary.is-muted {
        color: var(--uui-color-text-alt);
      }
      /* Custom settings: the level's text starts where "Default" does; its icon hangs in the cell padding to the left. */
      .cell-primary.is-custom {
        color: var(--uui-color-text);
        font-weight: 700;
      }
      /* Switched off for the user: same layout as a custom level, greyed out (lighter than "Default", which is near-black). */
      .cell-primary.is-custom.is-off,
      .cell-primary.is-custom.is-off .glyph {
        color: var(--uui-palette-dusty-grey-dark, #8d8d8d);
      }
      .level {
        position: relative;
      }
      .level .glyph {
        position: absolute;
        right: calc(100% + 5px);
        top: 50%;
        transform: translateY(-50%);
        color: var(--uui-color-text-alt);
      }
      .level-note {
        font-weight: normal;
        color: var(--uui-color-text-alt);
      }

      uui-tag.compact-tag {
        flex: none;
        --uui-tag-font-size: 0.6875rem;
        --uui-tag-padding: 0 6px;
      }

      .actions {
        white-space: nowrap;
        cursor: default;
      }
      .row-actions {
        display: flex;
        align-items: center;
        justify-content: flex-end;
        gap: var(--uui-size-space-1);
      }
      .row-actions uui-button {
        margin: 0;
        flex: none;
      }
      .expand-btn {
        color: var(--uui-color-text-alt);
      }

      /* The details panel: a row under each user that stays collapsed until opened, so it can slide both ways. */
      .detail-row {
        background: var(--uui-color-surface-emphasis);
      }
      uui-table-cell.detail-cell {
        border-top: none;
        height: auto;
        padding-top: 0;
        padding-bottom: 0;
        vertical-align: top;
      }
      .slide {
        display: grid;
        grid-template-rows: 0fr;
        transition: grid-template-rows 220ms ease;
      }
      .detail-row.is-open .slide {
        grid-template-rows: 1fr;
      }
      .slide-inner {
        min-height: 0;
        /* Clip only vertically while it slides; the bar may run past the first cell sideways. */
        overflow-x: visible;
        overflow-y: clip;
      }
      @media (prefers-reduced-motion: reduce) {
        .slide {
          transition: none;
        }
      }
      .bar-anchor {
        width: 0;
      }
      .row-bar {
        position: relative;
        z-index: 1;
        box-sizing: border-box;
        /* The row's width less the first cell's padding on each side, so the bar centres under the whole row. */
        width: calc(var(--umbrella-row-width, 100%) - 2 * var(--uui-size-space-4));
        /* The side padding holds focus outlines. */
        padding: var(--uui-size-space-3) 4px var(--uui-size-space-4);
        container-type: inline-size;
      }
      /* One line, shared evenly; where four don't fit, two lines of two. */
      .bar-buttons {
        display: grid;
        grid-auto-flow: column;
        grid-auto-columns: minmax(0, 1fr);
        gap: var(--uui-size-space-2);
      }
      @container (max-width: 34rem) {
        .bar-buttons {
          grid-auto-flow: row;
          grid-template-columns: repeat(2, minmax(0, 1fr));
        }
        /* Three buttons: the odd one takes the second line rather than half of it. */
        .bar-buttons > uui-button:last-of-type:nth-of-type(odd) {
          grid-column: 1 / -1;
        }
      }
      .row-bar uui-button {
        margin: 0;
        min-width: 0;
        --uui-button-height: 32px;
        --uui-button-padding-left-factor: 1;
        --uui-button-padding-right-factor: 1;
      }
      /* UUI's default colour outranks its disabled colour, so a disabled primary button would look enabled. */
      .row-bar uui-button[look="primary"][disabled] {
        --uui-button-contrast-disabled: var(--uui-color-disabled-contrast);
        --uui-button-background-color-disabled: var(--uui-color-disabled);
      }
      .btn-content {
        display: inline-flex;
        align-items: center;
        justify-content: center;
        gap: var(--uui-size-space-2);
        line-height: 1;
        white-space: nowrap;
      }
      .btn-content umb-icon {
        font-size: 0.9375rem;
      }
      /* Two narrow columns have room for the words only. */
      @container (max-width: 20rem) {
        .btn-content umb-icon,
        .btn-content uui-symbol-more {
          display: none;
        }
      }

      .menu {
        min-width: 13rem;
        padding: var(--uui-size-space-2) 0;
        --uui-menu-item-flat-structure: 1;
      }
      .menu-divider {
        height: 1px;
        margin: var(--uui-size-space-2) 0;
        background: var(--uui-color-border);
      }
      /* Mixed with the text colour, which keeps it over 4.5:1 on the dark theme's surface too. */
      .menu uui-menu-item.is-danger {
        color: color-mix(in srgb, var(--uui-color-danger-standalone) 55%, var(--uui-color-text));
        --uui-menu-item-color-hover: color-mix(in srgb, var(--uui-color-danger-standalone) 55%, var(--uui-color-text));
      }

      .visually-hidden {
        position: absolute;
        width: 1px;
        height: 1px;
        overflow: hidden;
        clip: rect(0 0 0 0);
        white-space: nowrap;
      }
    `,
  ];
}

customElements.define("umbrella-access-table", UmbrellaAccessTableElement);
export default UmbrellaAccessTableElement;
