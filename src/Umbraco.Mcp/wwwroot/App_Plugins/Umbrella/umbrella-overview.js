import { css, html, nothing } from "@umbraco-cms/backoffice/external/lit";
import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { UMB_DOCUMENT_PICKER_MODAL } from "@umbraco-cms/backoffice/document";
import { UMB_NOTIFICATION_CONTEXT } from "@umbraco-cms/backoffice/notification";
import { umbConfirmModal, umbOpenModal } from "@umbraco-cms/backoffice/modal";
import { UmbTextStyles } from "@umbraco-cms/backoffice/style";
import { formatDate, request } from "./umbrella-api.js";
import { LEVEL_LABELS, formatRelative, glyphStyles, levelGlyph, tools } from "./umbrella-access.js";
import "./umbrella-access-table.js";
import { UMBRELLA_CONNECT_MODAL } from "./umbrella-connect-modal.js";
import { UMBRELLA_API_USER_INFO_MODAL, UMBRELLA_NEW_CONNECTION_MODAL, UMBRELLA_NEW_SECRET_MODAL } from "./umbrella-modals.js";
import { disableUser, enableUser } from "./umbrella-users-api.js";
import { productColor, sharePercent, toolsOnLabel } from "./umbrella-tool-share.js";
import { bannerStyles } from "./umbrella-banner.js";
import { TEXT as UMBRELLA_AI, loadUmbrellaAi } from "./umbrella-ai-people.js";
import { chatAllowed } from "./umbrella-ai-allowed.js";
import { openInChat } from "./umbrella-ai-open.js";
import { TEXT as USAGE, loadUsageSignal, saveUsageSignal, usageLine, usageQuestion, usageStyles } from "./umbrella-usage-signal.js";

const AREAS = { products: "Products", server: "MCP server", apiUsers: "API users" };

/**
 * Settings → Umbrella → Overview:
 * 1. Compact status banner beside the view switcher (all good, ready to connect, or what needs attention).
 * 2. Default permissions card (lists active products, their versions and default levels, with a prominent Edit default permissions action).
 * Under the banner, until somebody has answered: may the site send the weekly usage signal (`umbrella-usage-signal.js`).
 * 3. Connections table (connected and created API users, when each last connected, their per-product access and row actions).
 */
export class UmbrellaOverviewElement extends UmbLitElement {
  static properties = {
    _data: { state: true },
    _error: { state: true },
    _setup: { state: true },
    _busy: { state: true },
    _notesOpen: { state: true },
    _umbrellaAi: { state: true },
    _chatAllowed: { state: true },
    _usage: { state: true },
  };

  #auth;
  #notifications;
  #seq = 0;
  #usageSeq = 0;

  constructor() {
    super();
    this._data = null;
    this._error = null;
    this._setup = null;
    this._busy = false;
    this._notesOpen = false;
    this._umbrellaAi = null;
    this._chatAllowed = false;
    this._usage = null;
    this.consumeContext(UMB_NOTIFICATION_CONTEXT, (ctx) => (this.#notifications = ctx));
    this.consumeContext(UMB_AUTH_CONTEXT, (ctx) => {
      if (!ctx) return;
      this.#auth = ctx;
      this.#load();
    });
  }

  /** Loads the overview again, for example after settings changed on Tool Permissions. */
  reload() {
    if (this.#auth) this.#load();
  }

  async #load() {
    const seq = ++this.#seq;
    const setup = this.#loadSetup();
    const umbrellaAi = Promise.all([loadUmbrellaAi(this.#auth), chatAllowed(this.#auth)]);
    const usage = this.#loadUsage();
    try {
      const data = await request(this.#auth, "GET", "overview");
      if (seq !== this.#seq) return;
      this._data = data;
      this._error = null;
    } catch (error) {
      if (seq !== this.#seq) return;
      this._error = error.message;
    }
    await setup;
    const [loaded, allowed] = await umbrellaAi;
    if (seq !== this.#seq) return;
    this._umbrellaAi = loaded;
    this._chatAllowed = allowed;
    await usage;
  }

  /** Counted apart from the rest, so that an answer that was already on its way can't replace a newer one. */
  async #loadUsage() {
    const seq = ++this.#usageSeq;
    const usage = await loadUsageSignal(this.#auth);
    if (seq === this.#usageSeq) this._usage = usage;
  }

  /** Saves whether the site may be counted; the answer is for everybody. */
  #answerUsage = async (share) => {
    try {
      await saveUsageSignal(this.#auth, share);
    } catch (error) {
      this.#notifications?.peek("danger", { data: { headline: USAGE.failed, message: error.message } });
    }
    await this.#loadUsage();
  };

  async #loadSetup() {
    try {
      this._setup = await request(this.#auth, "GET", "client-setup");
    } catch {
      // Fallback for takenClientIds only.
    }
  }

  /** The API users whose MCP server has connected; rows created on the dashboard that haven't are left out. */
  #connectedUsers() {
    return this._data.apiUsers.filter((u) => u.connected !== false);
  }

  #user(key) {
    return this._data.apiUsers.find((u) => u.key === key);
  }

  async #forget(key) {
    const user = this.#user(key);
    try {
      await umbConfirmModal(this, {
        headline: `Forget ${user?.name ?? "this"} connection?`,
        content:
          user?.connected === false
            ? "It is no longer listed here. The API user is not deleted."
            : "This does not delete the API user. It appears here again the next time its MCP server connects.",
        confirmLabel: "Forget",
        color: "danger",
      });
    } catch {
      return;
    }
    this._busy = true;
    try {
      await request(this.#auth, "DELETE", `connections/${encodeURIComponent(key)}`);
      await this.#load();
    } catch (error) {
      this.#notifications?.peek("danger", { data: { headline: "Could not forget the connection", message: error.message } });
    } finally {
      this._busy = false;
    }
  }

  async #showInfo(key) {
    const user = this.#user(key);
    if (!user) return;
    try {
      await umbOpenModal(this, UMBRELLA_API_USER_INFO_MODAL, {
        data: { user, products: this._data.products, addonVersion: this._data.addonVersion },
      });
    } catch {
      // Closed.
    }
  }

  /** Every client id an API user already has, so a new one can't clash. */
  #takenClientIds() {
    const fromSetup = (this._setup?.apiUsers ?? []).flatMap((u) => u.clientIds ?? []);
    const fromOverview = (this._data?.apiUsers ?? []).flatMap((u) => u.clientIds ?? []);
    return [...new Set([...fromSetup, ...fromOverview])];
  }

  async #newConnection() {
    const products = this._data.products.filter((p) => p.installed && p.enabled);
    try {
      await umbOpenModal(this, UMBRELLA_NEW_CONNECTION_MODAL, { data: { products, takenClientIds: this.#takenClientIds() } });
    } catch {
      // Closed before Done; a user may still have been created, so reload below.
    }
    await this.#load();
  }

  async #openConnect(userKey) {
    const user = userKey ? this.#user(userKey) : null;
    const clientId = user?.clientIds?.[0] ?? undefined;
    try {
      await umbOpenModal(this, UMBRELLA_CONNECT_MODAL, { data: { clientId } });
    } catch {
      // Close is the only way out.
    }
  }

  async #newSecret(key) {
    const user = this.#user(key);
    if (!user) return;
    const takenClientIds = this.#takenClientIds();
    try {
      await umbOpenModal(this, UMBRELLA_NEW_SECRET_MODAL, { data: { user, takenClientIds } });
    } catch {
      // Closed without a new secret; something may still have changed, so reload below.
    }
    await this.#load();
  }

  async #toggleDisabled(key) {
    const user = this.#user(key);
    if (!user) return;
    const disable = user.state === "active";
    if (disable) {
      try {
        await umbConfirmModal(this, {
          headline: `Disable ${user.name}?`,
          content: "Its AI tool can no longer sign in. You can enable it again later.",
          confirmLabel: "Disable",
          color: "danger",
        });
      } catch {
        return;
      }
    }
    this._busy = true;
    try {
      await (disable ? disableUser : enableUser)(this.#auth, key);
      await this.#load();
    } catch (error) {
      this.#notifications?.peek("danger", {
        data: { headline: disable ? "Could not disable the API user" : "Could not enable the API user", message: error.message },
      });
    } finally {
      this._busy = false;
    }
  }

  #editPermissions(key, productId) {
    this.dispatchEvent(new CustomEvent("umbrella-edit-permissions", { detail: { key, productId }, bubbles: true, composed: true }));
  }

  #showSessions(key) {
    this.dispatchEvent(new CustomEvent("umbrella-show-sessions", { detail: { key }, bubbles: true, composed: true }));
  }

  /** Lets somebody choose a page, and opens it with the chat. */
  async #openChat() {
    let picked;
    try {
      picked = await umbOpenModal(this, UMB_DOCUMENT_PICKER_MODAL, { data: { multiple: false, hideTreeRoot: true } });
    } catch {
      return;
    }
    const documentKey = picked?.selection?.[0];
    if (!documentKey) return;
    const problem = await openInChat(async () => ({ auth: this.#auth, documentKey, culture: null }));
    if (problem) this.#notifications?.peek("warning", { data: { message: problem } });
  }

  #renderStatus() {
    const { findings } = this._data;
    const apiUsers = this.#connectedUsers();
    const latest = apiUsers.reduce((a, u) => (!a || u.lastConnected > a.lastConnected ? u : a), null);
    const warnings = findings.filter((f) => f.severity === "warning");
    const notes = findings.filter((f) => f.severity === "info" && !(f.area === "apiUsers" && apiUsers.length === 0));
    const attention = warnings.length > 0;
    const users = apiUsers.length;
    const headline = attention
      ? `${warnings.length} ${warnings.length === 1 ? "thing needs" : "things need"} attention`
      : users === 0
        ? "Ready to connect"
        : "Everything is working";
    const connected = `${users} API ${users === 1 ? "user has" : "users have"} connected through MCP`;
    const lead = attention
      ? "AI tools may be missing tools until these are fixed."
      : users === 0
        ? "The add-on is installed. Create a new connection or open Client setup to start using MCP with this site."
        : html`${connected}${latest
            ? html` <span class="sep">·</span> Last connected <span title=${formatDate(latest.lastConnected)}>${formatRelative(latest.lastConnected)}</span> by <strong>${latest.name}</strong>`
            : nothing}.`;
    // The line can be cut short, so all of it is in its tooltip too.
    const leadText =
      typeof lead === "string"
        ? lead
        : `${connected}${latest ? ` · Last connected ${formatRelative(latest.lastConnected)} by ${latest.name}` : ""}.`;
    const areas = Object.keys(AREAS).filter((a) => warnings.some((f) => f.area === a));

    return html`<uui-box class="status ${attention ? "attention" : users === 0 ? "ready" : "ok"}">
      <div class="status-head" role="status">
        <span class="status-icon">
          <umb-icon name=${attention ? "icon-alert" : users === 0 ? "icon-wall-plug" : "icon-check"}></umb-icon>
        </span>
        <div class="status-text">
          <h2 title=${headline}>${headline}</h2>
          <p title=${leadText}>${lead}</p>
        </div>
        <div class="status-actions">
          ${this._chatAllowed
            ? html`<div class="open-chat">
                <uui-button look="secondary" compact label="Open ${UMBRELLA_AI.name}" @click=${this.#openChat}>
                  <umb-icon name="icon-chat"></umb-icon> Open ${UMBRELLA_AI.name}
                </uui-button>
                <uui-tag look="secondary">Experimental</uui-tag>
              </div>`
            : nothing}
          ${notes.length > 0
            ? html`<uui-button
                look="secondary"
                compact
                label=${this._notesOpen ? `Hide ${notes.length} ${notes.length === 1 ? "note" : "notes"}` : `${notes.length} ${notes.length === 1 ? "note" : "notes"}`}
                @click=${() => (this._notesOpen = !this._notesOpen)}
              >
                <umb-icon name="icon-info"></umb-icon>
                ${notes.length} ${notes.length === 1 ? "note" : "notes"}
                <uui-symbol-expand ?open=${this._notesOpen}></uui-symbol-expand>
              </uui-button>`
            : nothing}
          ${attention
            ? html`<uui-button
                look="secondary"
                compact
                label="Open health checks"
                href="/umbraco/section/settings/dashboard/health-check"
              ></uui-button>`
            : nothing}
        </div>
      </div>
      ${attention
        ? html`<div class="findings">
            ${areas.map(
              (a) => html`<div class="finding-group">
                <h3>${AREAS[a]}</h3>
                <ul>
                  ${warnings.filter((f) => f.area === a).map((f) => html`<li>${f.message}</li>`)}
                </ul>
              </div>`,
            )}
          </div>`
        : nothing}
      ${this._notesOpen && notes.length > 0
        ? html`<div class="notes-panel">
            <ul>
              ${notes.map((f) => html`<li>${f.message}</li>`)}
            </ul>
          </div>`
        : nothing}
    </uui-box>`;
  }

  /** The tools on with the default permissions and the product's total; either is null when unknown. */
  #defaultToolCounts(p) {
    let count = p.toolCount;
    const total = p.totalToolCount;
    if (count === undefined) {
      for (const u of this._data.apiUsers ?? []) {
        const a = u.access?.find((x) => x.productId === p.id && x.scope === "site" && x.sectionAccess !== false && x.toolCount != null);
        if (a) {
          count = a.toolCount;
          break;
        }
      }
    }
    return { count: count ?? null, total: total ?? null };
  }

  #defaultToolCountLabel(p) {
    if (p.access === "off") return "Not loaded";
    const { count, total } = this.#defaultToolCounts(p);
    if (count === null) return "";
    if (total !== null && count < total) return `${count} / ${tools(total)}`;
    return tools(count);
  }

  /** The tile's top strip: the product's colour fills by the share of its tools that are on, over a muted track. */
  #renderTileStrip(p, isOff) {
    // The clip covers the tile with its border radius, so the strip follows the rounded corners at any radius.
    if (isOff) return html`<span class="tile-strip-clip"><span class="tile-strip is-off" aria-hidden="true"></span></span>`;
    const { count, total } = this.#defaultToolCounts(p);
    if (count === null || total === null || total <= 0) {
      return html`<span class="tile-strip-clip"
        ><span class="tile-strip" aria-hidden="true"><span class="tile-strip-fill" style="width: 100%"></span></span
      ></span>`;
    }
    const label = toolsOnLabel(Math.min(count, total), total);
    return html`<span class="tile-strip-clip"
      ><span class="tile-strip" role="img" aria-label=${label} title=${label}
        ><span class="tile-strip-fill" style="width: ${sharePercent(count, total).toFixed(2)}%"></span></span
    ></span>`;
  }

  /** Installed & enabled products and their default access levels, with a prominent Edit default permissions action. */
  #renderDefaultProducts() {
    const activeProducts = this._data.products.filter((p) => p.installed && p.enabled);
    return html`<uui-box headline="Default permissions" headline-variant="h2">
      <div slot="header-actions">
        <uui-button look="secondary" label="Edit default permissions" @click=${() => this.#editPermissions("")}>
          <umb-icon name="icon-edit"></umb-icon> Edit default permissions
        </uui-button>
      </div>
      <div class="products-grid">
        ${activeProducts.map((p, i) => {
          const level = p.access ?? "full";
          const levelLabel = LEVEL_LABELS[level] ?? LEVEL_LABELS.full;
          const isOff = level === "off";
          const shortName = p.displayName.replace(/^Umbraco /, "");
          const countLabel = this.#defaultToolCountLabel(p);

          return html`<div class="product-tile ${isOff ? "is-off" : ""}" style="--tile-accent: ${productColor(p.id, i)}">
            ${this.#renderTileStrip(p, isOff)}
            <div class="tile-head">
              <div class="tile-title">
                <span class="tile-name">${shortName}</span>
              </div>
              ${p.version ? html`<span class="tile-version">${p.version}</span>` : nothing}
            </div>
            <div class="tile-foot">
              <span class="tile-level">
                ${levelGlyph(level)}
                <span>${levelLabel}</span>
              </span>
              ${countLabel ? html`<span class="tile-tools">${countLabel}</span>` : nothing}
            </div>
          </div>`;
        })}
      </div>
    </uui-box>`;
  }

  #renderUsers() {
    const { apiUsers, products, canManageUsers } = this._data;
    const connectBtn = (look = "secondary") =>
      html`<uui-button look=${look} label="Client setup" @click=${() => this.#openConnect()}>
        <umb-icon name="icon-code"></umb-icon> Client setup
      </uui-button>`;
    const newConnectionBtn = (look = "primary") =>
      html`<uui-button look=${look} label="New connection" @click=${this.#newConnection}>
        <umb-icon name="icon-add"></umb-icon> New connection
      </uui-button>`;

    return html`<uui-box id="users" headline="Connections" headline-variant="h2">
      <div slot="header-actions" class="header-actions">
        ${connectBtn("secondary")}
        ${canManageUsers && apiUsers.length > 0 ? newConnectionBtn("primary") : nothing}
      </div>
      ${apiUsers.length === 0
        ? html`<div class="empty">
            <span class="empty-icon"><umb-icon name="icon-users"></umb-icon></span>
            <h3>No MCP server has connected yet</h3>
            <p class="muted">
              ${canManageUsers
                ? "Create a new connection to set up an API user with client credentials and product access, or generate the config for an existing API user."
                : "When an AI tool starts the MCP server, the API user it signs in as appears here along with the tools it receives."}
            </p>
            <div class="empty-actions">
              ${canManageUsers ? newConnectionBtn("primary") : nothing}
              ${connectBtn(canManageUsers ? "secondary" : "primary")}
            </div>
          </div>`
        : html`<umbrella-access-table
            .users=${apiUsers}
            .products=${products}
            .busy=${this._busy}
            .canManageUsers=${canManageUsers === true}
            .umbrellaAi=${this._umbrellaAi}
            @edit-permissions=${(e) => this.#editPermissions(e.detail.key)}
            @sessions=${(e) => this.#showSessions(e.detail.key)}
            @info=${(e) => this.#showInfo(e.detail.key)}
            @new-secret=${(e) => this.#newSecret(e.detail.key)}
            @toggle-disabled=${(e) => this.#toggleDisabled(e.detail.key)}
            @forget=${(e) => this.#forget(e.detail.key)}
          ></umbrella-access-table>`}
    </uui-box>`;
  }

  /** In the banner's place while the overview loads, or when it can't be loaded, so that nothing moves. */
  #renderPending(error) {
    return html`<uui-box class="status ${error ? "attention" : "ready"}">
      <div class="status-head" role="status">
        <span class="status-icon">
          ${error ? html`<umb-icon name="icon-alert"></umb-icon>` : html`<uui-loader-circle></uui-loader-circle>`}
        </span>
        <div class="status-text">
          <h2>${error ? "Could not load the overview" : "Loading…"}</h2>
          ${error ? html`<p title=${error}>${error}</p>` : nothing}
        </div>
      </div>
    </uui-box>`;
  }

  render() {
    if (this._error || !this._data) return this.#renderPending(this._error);
    return html`${this.#renderStatus()} ${usageQuestion(this._usage, this.#answerUsage)} ${this.#renderDefaultProducts()}
    ${this.#renderUsers()} ${usageLine(this._usage, this.#answerUsage)}`;
  }

  static styles = [
    UmbTextStyles,
    glyphStyles,
    bannerStyles,
    usageStyles,
    css`
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-layout-1);
        padding: var(--uui-size-layout-1);
      }
      h2,
      h3 {
        margin: 0;
      }
      .muted {
        color: var(--uui-color-text-alt);
        margin: 0;
      }
      .small {
        font-size: var(--uui-type-small-size);
      }
      /* The tag is about this button only, so it sits under it; the other buttons stay level with the button. */
      .status-actions {
        align-items: flex-start;
      }
      .open-chat {
        display: flex;
        flex-direction: column;
        align-items: center;
        gap: 3px;
      }
      .open-chat uui-tag {
        --uui-tag-font-size: 10px;
        --uui-tag-padding: 1px 6px;
      }
      .findings {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(18rem, 1fr));
        gap: var(--uui-size-space-3);
        margin-top: var(--uui-size-space-4);
      }
      .finding-group {
        padding: var(--uui-size-space-3) var(--uui-size-space-4);
        border-radius: var(--uui-border-radius);
        background: var(--uui-color-surface-alt);
        border: 1px solid var(--uui-color-divider);
      }
      .finding-group h3 {
        font-size: var(--uui-type-small-size);
        color: var(--uui-color-text-alt);
        font-weight: 700;
        text-transform: uppercase;
        letter-spacing: 0.04em;
      }
      .finding-group ul {
        margin: var(--uui-size-space-2) 0 0;
        padding-left: 1.15em;
      }
      .finding-group li {
        margin-bottom: var(--uui-size-space-1);
        font-size: var(--uui-type-small-size);
      }

      /* Room under what made the banner grow. */
      .findings:last-child,
      .notes-panel:last-child {
        margin-bottom: var(--uui-size-space-2);
      }
      .notes-panel {
        margin-top: var(--uui-size-space-4);
        padding: var(--uui-size-space-3) var(--uui-size-space-4);
        border-radius: var(--uui-border-radius);
        background: var(--uui-color-surface-alt);
        border: 1px solid var(--uui-color-divider);
      }
      .notes-panel ul {
        margin: 0;
        padding-left: 1.15em;
      }
      .notes-panel li {
        color: var(--uui-color-text-alt);
        font-size: var(--uui-type-small-size);
        margin-bottom: var(--uui-size-space-1);
      }

      .products-grid {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(13rem, 1fr));
        gap: var(--uui-size-space-3);
      }
      .product-tile {
        position: relative;
        display: flex;
        flex-direction: column;
        justify-content: space-between;
        gap: var(--uui-size-space-4);
        padding: calc(var(--uui-size-space-3) + 2px) var(--uui-size-space-4) var(--uui-size-space-3);
        border: 1px solid var(--uui-color-border);
        border-radius: var(--uui-border-radius);
        background: var(--uui-color-surface-alt);
      }
      .tile-strip-clip {
        position: absolute;
        inset: -1px;
        border-radius: inherit;
        overflow: hidden;
        pointer-events: none;
      }
      .tile-strip {
        position: absolute;
        top: 0;
        left: 0;
        right: 0;
        height: 3px;
        background: var(--uui-color-border, #d8d7d9);
        pointer-events: auto;
      }
      .tile-strip-fill {
        display: block;
        height: 100%;
        background: var(--tile-accent);
        transition: width 200ms ease;
      }
      .tile-strip.is-off {
        background: none;
        border-top: 3px dashed var(--uui-color-border-emphasis, #a1a1a1);
        height: 0;
      }
      .product-tile.is-off {
        opacity: 0.78;
      }
      @media (prefers-reduced-motion: reduce) {
        .tile-strip-fill {
          transition: none;
        }
      }
      .tile-head {
        display: flex;
        align-items: flex-start;
        justify-content: space-between;
        gap: var(--uui-size-space-2);
        min-width: 0;
      }
      .tile-title {
        display: flex;
        flex-direction: column;
        min-width: 0;
        line-height: 1.2;
      }
      .tile-name {
        font-size: 0.95rem;
        font-weight: 700;
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      .tile-version {
        flex: none;
        font-size: var(--uui-type-small-size);
        color: var(--uui-color-text-alt);
        font-variant-numeric: tabular-nums;
      }
      .tile-foot {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: var(--uui-size-space-3);
      }
      .tile-level {
        display: inline-flex;
        align-items: center;
        gap: var(--uui-size-space-2);
        font-weight: 600;
        font-size: var(--uui-type-small-size);
      }
      .product-tile.is-off .tile-level {
        color: var(--uui-color-text-alt);
        font-weight: normal;
      }
      .tile-tools {
        font-size: var(--uui-type-small-size);
        color: var(--uui-color-text-alt);
        font-variant-numeric: tabular-nums;
        white-space: nowrap;
      }

      .header-actions {
        display: flex;
        align-items: center;
        gap: var(--uui-size-space-2);
        flex-wrap: wrap;
      }

      .empty {
        display: flex;
        flex-direction: column;
        align-items: center;
        text-align: center;
        gap: var(--uui-size-space-2);
        padding: var(--uui-size-layout-2) var(--uui-size-space-5);
      }
      .empty-icon {
        display: inline-grid;
        place-items: center;
        width: 3.5rem;
        height: 3.5rem;
        border-radius: 50%;
        background: var(--uui-color-surface-alt);
        color: var(--uui-color-text-alt);
        font-size: 1.75rem;
        margin-bottom: var(--uui-size-space-2);
      }
      .empty p {
        margin: 0;
        max-width: 54ch;
      }
      .empty-actions {
        display: flex;
        flex-wrap: wrap;
        justify-content: center;
        gap: var(--uui-size-space-2);
        margin-top: var(--uui-size-space-4);
      }
    `,
  ];
}

customElements.define("umbrella-overview", UmbrellaOverviewElement);
export default UmbrellaOverviewElement;
