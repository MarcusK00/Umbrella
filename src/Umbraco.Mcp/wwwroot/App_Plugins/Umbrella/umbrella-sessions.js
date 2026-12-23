import { css, html, nothing, repeat } from "@umbraco-cms/backoffice/external/lit";
import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { umbConfirmModal, umbOpenModal } from "@umbraco-cms/backoffice/modal";
import { UmbTextStyles } from "@umbraco-cms/backoffice/style";
import { formatDate, request } from "./umbrella-api.js";
import "./umbrella-session-compare-modal.js";
import { UMBRELLA_SESSION_COMPARE_MODAL } from "./umbrella-session-modals.js";
import {
  blockText,
  canCompare,
  canForceUndo,
  canUndo,
  countText,
  forceLiveText,
  forceText,
  isUndone,
  itemName,
  liveText,
  rangeText,
  resultDetails,
  resultText,
  undoSummary,
  whatText,
} from "./umbrella-sessions-logic.js";

const SESSIONS_PER_PAGE = 20;
const CHANGES_PER_STEP = 100;

const sessionTitle = (s) => [s.clientName, s.userName].filter(Boolean).join(" · ");
const sessionRange = (s) => rangeText(formatDate(s.firstChange), formatDate(s.lastChange));

function changeIcon(change) {
  if (isUndone(change)) return "icon-undo";
  if (change.error || change.block !== "none") return "icon-alert";
  if (change.what.includes("created")) return "icon-add";
  if (change.what.includes("trashed") || change.what.includes("deleted")) return "icon-trash";
  if (change.what.includes("moved")) return "icon-enter";
  return "icon-edit";
}

/** A list of names in a confirmation; the dialog is in another shadow root, so it is styled inline. */
const nameList = (heading, names) =>
  names.length
    ? html`<p style="margin-bottom: 0"><strong>${heading} (${names.length})</strong></p>
        <ul style="margin-top: var(--uui-size-space-1)">
          ${names.map((name) => html`<li>${name}</li>`)}
        </ul>`
    : nothing;

/**
 * Settings → Umbrella → Sessions: what each AI session changed, with compare and undo. A paged list with one session
 * open at a time. A confirmation is built from the session as loaded right before it. The result of an undo stays at the
 * bottom until it is closed or the next undo starts; rows only show as undone once the site says so.
 */
export class UmbrellaSessionsElement extends UmbLitElement {
  static properties = {
    _data: { state: true },
    _error: { state: true },
    _loading: { state: true },
    _users: { state: true },
    _userKey: { state: true },
    _page: { state: true },
    _open: { state: true },
    _details: { state: true },
    _detailsError: { state: true },
    _shown: { state: true },
    _busy: { state: true },
    _result: { state: true },
    _announcement: { state: true },
  };

  #auth;
  #listSeq = 0;
  #detailsSeq = 0;
  // Set when a reload was asked for before the auth context arrived.
  #wanted = false;

  constructor() {
    super();
    this._data = null;
    this._error = null;
    this._loading = false;
    this._users = [];
    this._userKey = "";
    this._page = 1;
    this._open = null;
    this._details = null;
    this._detailsError = null;
    this._shown = CHANGES_PER_STEP;
    // While a confirmation is prepared or an undo runs: { sessionId, changeId }, changeId null for the whole session.
    this._busy = null;
    this._result = null;
    // What the live region says.
    this._announcement = "";
    this.consumeContext(UMB_AUTH_CONTEXT, (ctx) => {
      if (!ctx) return;
      this.#auth = ctx;
      if (this.#wanted) this.reload();
    });
  }

  /** Loads the list again, and the open session; called each time the tab is shown. */
  reload() {
    if (!this.#auth) {
      this.#wanted = true;
      return;
    }
    this.#loadUsers();
    this.#loadList();
    if (this._open) this.#loadDetails();
  }

  /** Shows one API user's sessions (the Overview's "Sessions"). */
  selectUser(key) {
    this._userKey = key;
    this._page = 1;
    this.#close();
    this._data = null;
    this.reload();
  }

  async focusList() {
    await this.updateComplete;
    this.shadowRoot?.querySelector("uui-select")?.focus();
  }

  async #loadUsers() {
    try {
      this._users = (await request(this.#auth, "GET", "tool-settings")).apiUsers;
    } catch {
      // Only the filter's options.
    }
  }

  async #loadList() {
    const seq = ++this.#listSeq;
    const query = new URLSearchParams({ skip: (this._page - 1) * SESSIONS_PER_PAGE, take: SESSIONS_PER_PAGE });
    if (this._userKey) query.set("userKey", this._userKey);
    this._loading = true;
    try {
      const data = await request(this.#auth, "GET", `sessions?${query}`);
      if (seq !== this.#listSeq) return;
      // The page is gone, for example after retention removed sessions.
      if (data.items.length === 0 && data.total > 0 && this._page > 1) {
        this._page = Math.ceil(data.total / SESSIONS_PER_PAGE);
        await this.#loadList();
        return;
      }
      this._data = data;
      this._error = null;
    } catch (error) {
      if (seq !== this.#listSeq) return;
      this._error = error.message;
    }
    this._loading = false;
  }

  /** An answer for a session that isn't open any more is dropped. */
  async #loadDetails() {
    const seq = ++this.#detailsSeq;
    const id = this._open;
    this._detailsError = null;
    try {
      const details = await request(this.#auth, "GET", `sessions/${encodeURIComponent(id)}`);
      if (seq !== this.#detailsSeq) return;
      this._details = details;
    } catch (error) {
      if (seq !== this.#detailsSeq) return;
      this._details = null;
      this._detailsError = error.message;
    }
  }

  #close() {
    this.#detailsSeq++;
    this._open = null;
    this._details = null;
    this._detailsError = null;
    this._shown = CHANGES_PER_STEP;
  }

  #toggle(id) {
    const open = this._open !== id;
    this.#close();
    if (!open) return;
    this._open = id;
    this.#loadDetails();
  }

  #filter(key) {
    if (key === this._userKey) return;
    this._userKey = key;
    this._page = 1;
    this.#close();
    // The other filter's rows, or its empty text, would be wrong for this one.
    this._data = null;
    this.#loadList();
  }

  #goToPage(page) {
    if (page === this._page) return;
    this._page = page;
    this.#close();
    this.#loadList();
  }

  async #compare(change) {
    try {
      await umbOpenModal(this, UMBRELLA_SESSION_COMPARE_MODAL, {
        data: { sessionId: this._details.id, changeId: change.id, name: itemName(change) },
      });
    } catch {
      // Closed.
    }
  }

  #isBusy(sessionId, changeId) {
    return this._busy !== null && this._busy.sessionId === sessionId && this._busy.changeId === changeId;
  }

  async #focus(selector) {
    await this.updateComplete;
    this.shadowRoot?.querySelector(selector)?.focus();
  }

  /**
   * Asks before an undo of the whole session (`changeId` null) or of one change past somebody else's edit. The session is
   * loaded again first, so the question names what is true now; without that, or when there is nothing left to ask
   * about, no dialog opens.
   */
  async #confirmUndo(changeId) {
    if (this._busy || !this._details) return;
    const { id } = this._details;
    const about = `${sessionTitle(this._details)}, ${sessionRange(this._details)}`;
    const button = changeId ? `[data-anyway="${changeId}"]` : ".undo-session";
    this._busy = { sessionId: id, changeId };
    this._result = null;
    this._announcement = "Checking…";
    let details = null;
    try {
      const seq = ++this.#detailsSeq;
      const fresh = await request(this.#auth, "GET", `sessions/${encodeURIComponent(id)}`);
      // Another session was opened meanwhile.
      if (seq === this.#detailsSeq) details = this._details = fresh;
    } catch (error) {
      this._busy = null;
      this._result = { about, title: "Nothing was undone", error: `Could not check the session: ${error.message}` };
      this._announcement = `Nothing was undone. ${this._result.error}`;
      await this.#focus(".result");
      return;
    }
    this._busy = null;
    this._announcement = "";
    if (!details) return;
    await (changeId ? this.#askAnyway(details, changeId, button) : this.#askSession(details, button));
  }

  async #askSession(details, button) {
    const summary = undoSummary(details.changes);
    const count = summary.ids.length;
    if (count === 0) {
      this._announcement = "Nothing here can be undone any more.";
      await this.#focus('.session-toggle[aria-expanded="true"]');
      return;
    }
    try {
      await umbConfirmModal(this, {
        headline: `Undo ${count} ${count === 1 ? "change" : "changes"}?`,
        content: html`<div role="region" aria-label="What will be undone" style="max-height: 50vh; overflow: auto" tabindex="0">
          ${nameList("Goes live again", summary.goesLive)} ${nameList("Goes offline", summary.goesOffline)}
          ${nameList("Published version changes", summary.changesPublished)}
          ${summary.goesLive.length || summary.goesOffline.length || summary.changesPublished.length
            ? nothing
            : html`<p>Nothing goes live or offline.</p>`}
          ${nameList(
            "Will be skipped",
            summary.skip.map((s) => `${s.name}: ${s.reason}`),
          )}
        </div>`,
        confirmLabel: "Undo session",
        color: "danger",
      });
    } catch {
      await this.#focus(button);
      return;
    }
    // Only what the dialog listed as undone; what it listed as skipped is part of the result.
    await this.#undo(null, details, { changeIds: summary.ids }, summary.left);
  }

  async #askAnyway(details, changeId, button) {
    const change = details.changes.find((c) => c.id === changeId);
    if (!change || !canForceUndo(change)) {
      this._announcement = `${change ? itemName(change) : "The item"} has changed. Nothing was undone.`;
      await this.#focus(`li[data-change="${changeId}"]`);
      return;
    }
    const effect = forceLiveText(change);
    try {
      await umbConfirmModal(this, {
        headline: "Undo anyway",
        content: html`<p>${forceText(change)}</p>
          ${effect ? html`<p>${effect}</p>` : nothing}`,
        confirmLabel: "Undo anyway",
        color: "danger",
      });
    } catch {
      await this.#focus(button);
      return;
    }
    // With the state the dialog was about, so that a later edit is skipped, not overwritten.
    await this.#undo(changeId, details, { changeIds: [changeId], force: true, stateHash: change.stateHash });
  }

  /** `left` are changes the confirmation listed as skipped: not sent, but part of what the result says. */
  async #undo(changeId, details, body, left = []) {
    if (this._busy) return;
    this._busy = { sessionId: details.id, changeId };
    this._result = null;
    this._announcement = "Undoing…";
    const about = `${sessionTitle(details)}, ${sessionRange(details)}`;
    try {
      const answer = await request(this.#auth, "POST", `sessions/${encodeURIComponent(details.id)}/undo`, body);
      const result = { ...answer, skipped: [...left, ...answer.skipped] };
      this._result = { about, title: resultText(result), undone: answer.undone.length, ...resultDetails(result) };
      this._announcement = this._result.title;
    } catch (error) {
      this._result = {
        about,
        title: "The undo failed. Some changes may have been undone.",
        error: error.message,
        reload: true,
      };
      this._announcement = this._result.title;
    }
    // Rows show as undone only from what the site says now.
    await Promise.all([this.#loadList(), this._open ? this.#loadDetails() : null]);
    this._busy = null;
    // The button that was pressed is gone or disabled; keep the keyboard's place at the answer.
    await this.updateComplete;
    this.shadowRoot?.querySelector(".result")?.focus({ preventScroll: true });
  }

  async #showMore() {
    const first = this._shown;
    this._shown += CHANGES_PER_STEP;
    await this.updateComplete;
    // The button is gone with the last step: go on from the first row it added.
    if (this._details && this._shown >= this._details.changes.length) {
      this.shadowRoot?.querySelectorAll("li.change")[first]?.focus();
    }
  }

  async #closeResult() {
    this._result = null;
    await this.updateComplete;
    (this.shadowRoot?.querySelector('.session-toggle[aria-expanded="true"]') ?? this.shadowRoot?.querySelector("uui-select"))?.focus();
  }

  #renderFilter() {
    const options = [
      { name: "All API users", value: "" },
      ...this._users.map((u) => ({ name: u.name, value: u.key })),
    ];
    if (this._userKey && !options.some((o) => o.value === this._userKey)) {
      options.push({ name: "Selected API user", value: this._userKey });
    }
    return html`<uui-select
      label="API user"
      .options=${options.map((o) => ({ ...o, selected: o.value === this._userKey }))}
      @change=${(e) => this.#filter(e.target.value)}
    ></uui-select>`;
  }

  #renderChange(change) {
    const undone = isUndone(change);
    const reason = undone ? "" : blockText(change);
    const name = itemName(change);
    const waiting = this.#isBusy(this._details.id, change.id);
    // The pressed button isn't disabled while it waits, which would drop the keyboard's focus.
    const busy = this._busy !== null && !waiting;
    const live = liveText(change);
    // aria-describedby stays on the host and doesn't reach the button inside, so the label says it too.
    const effect = live ? `. ${live}` : "";
    return html`<li class="change ${undone ? "is-undone" : ""}" data-change=${change.id} tabindex="-1">
      <umb-icon class="change-icon ${reason ? "is-blocked" : ""}" name=${changeIcon(change)} aria-hidden="true"></umb-icon>
      <div class="change-text">
        <div><strong class="change-name">${name}</strong> <span class="muted">${whatText(change)}</span></div>
        ${undone
          ? html`<div class="muted small">Undone by ${change.undoneBy || "somebody"}, ${formatDate(change.undoneAt)}</div>`
          : nothing}
        ${reason ? html`<div class="reason small">${reason}</div>` : nothing}
        ${live ? html`<div class="live small" id="live-${change.id}">${live}</div>` : nothing}
      </div>
      <div class="change-actions">
        ${canCompare(change)
          ? html`<uui-button look="secondary" compact label="Compare ${name}" @click=${() => this.#compare(change)}>Compare</uui-button>`
          : nothing}
        ${canUndo(change)
          ? html`<uui-button
              look="outline"
              compact
              label="Undo ${name}${effect}"
              aria-describedby=${live ? `live-${change.id}` : nothing}
              ?disabled=${busy}
              state=${waiting ? "waiting" : nothing}
              @click=${() => this.#undo(change.id, this._details, { changeIds: [change.id] })}
              >Undo</uui-button
            >`
          : nothing}
        ${canForceUndo(change)
          ? html`<uui-button
              look="outline"
              color="danger"
              compact
              data-anyway=${change.id}
              label="Undo anyway: ${name}${effect}"
              aria-describedby=${live ? `live-${change.id}` : nothing}
              ?disabled=${busy}
              state=${waiting ? "waiting" : nothing}
              @click=${() => this.#confirmUndo(change.id)}
              >Undo anyway</uui-button
            >`
          : nothing}
      </div>
    </li>`;
  }

  #renderDetails() {
    if (this._detailsError) {
      return html`<div class="details-body">
        <p role="alert">Could not load the session: ${this._detailsError}</p>
        <uui-button look="secondary" label="Try again" @click=${() => this.#loadDetails()}></uui-button>
      </div>`;
    }
    if (!this._details) {
      return html`<div class="details-body loader" role="status"><uui-loader></uui-loader><span>Loading changes…</span></div>`;
    }
    const { changes, incomplete } = this._details;
    const left = changes.length - this._shown;
    return html`<div class="details-body">
      ${incomplete
        ? html`<p class="notice"><umb-icon name="icon-alert" aria-hidden="true"></umb-icon>Some changes in this session could not be recorded.</p>`
        : nothing}
      <ul class="changes">
        ${repeat(changes.slice(0, this._shown), (c) => c.id, (c) => this.#renderChange(c))}
      </ul>
      ${left > 0
        ? html`<uui-button class="more" look="placeholder" label="Show more (${left} left)" @click=${this.#showMore}></uui-button>`
        : nothing}
    </div>`;
  }

  #renderSession(s) {
    const open = this._open === s.id;
    const details = open && this._details?.id === s.id ? this._details : null;
    const undoable = details ? undoSummary(details.changes).ids.length : 0;
    const waiting = this.#isBusy(s.id, null);
    return html`<li class="session ${open ? "is-open" : ""}">
      <div class="session-head">
        <button
          type="button"
          class="session-toggle"
          aria-expanded=${open ? "true" : "false"}
          aria-controls="session-${s.id}"
          @click=${() => this.#toggle(s.id)}
        >
          <uui-symbol-expand ?open=${open}></uui-symbol-expand>
          <span class="session-text">
            <strong>${sessionTitle(s)}</strong>
            <span class="muted small">${sessionRange(s)} · ${countText(s.changes)}${s.incomplete ? " · Incomplete" : ""}</span>
          </span>
        </button>
        ${details
          ? html`<div class="session-actions">
              ${undoable === 0 ? html`<span class="muted small">Nothing here can be undone.</span>` : nothing}
              <uui-button
                class="undo-session"
                look="primary"
                label="Undo session"
                ?disabled=${undoable === 0 || (this._busy !== null && !waiting)}
                state=${waiting ? "waiting" : nothing}
                @click=${() => this.#confirmUndo(null)}
              ></uui-button>
            </div>`
          : nothing}
      </div>
      <div id="session-${s.id}">${open ? this.#renderDetails() : nothing}</div>
    </li>`;
  }

  #renderList() {
    if (this._error) {
      return html`<p role="alert">Could not load the sessions: ${this._error}</p>
        <uui-button look="secondary" label="Try again" @click=${() => this.reload()}></uui-button>`;
    }
    if (!this._data) return html`<div class="loader" role="status"><uui-loader></uui-loader><span>Loading sessions…</span></div>`;
    const { ready, enabled, total, items } = this._data;
    if (!ready) {
      return html`<p class="notice">
        <umb-icon name="icon-alert" aria-hidden="true"></umb-icon>Rewind needs a database update. Run Umbrella's package migration under
        Packages, then reload.
      </p>`;
    }
    const pages = Math.ceil(total / SESSIONS_PER_PAGE);
    return html`${enabled
        ? nothing
        : html`<p class="notice">
            <umb-icon name="icon-alert" aria-hidden="true"></umb-icon>Recording is switched off (Umbraco:Mcp:Rewind:Enabled).
          </p>`}
      ${total === 0 && enabled
        ? html`<p class="empty">
            ${this._userKey
              ? "No changes by this API user."
              : "No AI changes yet. When an AI tool changes content on this site, you can see and undo it here."}
          </p>`
        : nothing}
      ${items.length
        ? html`<ul class="sessions">
            ${repeat(items, (s) => s.id, (s) => this.#renderSession(s))}
          </ul>`
        : nothing}
      ${pages > 1
        ? html`<uui-pagination .current=${this._page} .total=${pages} @change=${(e) => this.#goToPage(e.target.current)}></uui-pagination>`
        : nothing}`;
  }

  #renderResultGroup(heading, lines) {
    return lines.length
      ? html`<h4>${heading}</h4>
          <ul>
            ${lines.map((l) => html`<li><strong>${l.name}</strong>: ${l.reason}</li>`)}
          </ul>`
      : nothing;
  }

  #renderResult() {
    const r = this._result;
    if (!r) return nothing;
    const clean = !r.error && r.undone > 0 && !r.skipped.length && !r.failed.length && !r.notes.length;
    return html`<section class="result ${clean ? "is-clean" : "is-warning"}" tabindex="-1" aria-label="Undo result">
      <div class="result-head">
        <umb-icon name=${clean ? "icon-check" : "icon-alert"} aria-hidden="true"></umb-icon>
        <div class="result-title">
          <h3>${r.title}</h3>
          <span class="muted small">${r.about}</span>
        </div>
        <uui-button look="secondary" compact label="Close result" @click=${this.#closeResult}>
          <umb-icon name="icon-delete"></umb-icon>
        </uui-button>
      </div>
      ${r.error
        ? html`<p>${r.error}</p>
            ${r.reload ? html`<uui-button look="secondary" label="Reload" @click=${() => this.reload()}></uui-button>` : nothing}`
        : html`${this.#renderResultGroup("Skipped", r.skipped)} ${this.#renderResultGroup("Failed", r.failed)}
          ${this.#renderResultGroup("Undone, with notes", r.notes)}`}
    </section>`;
  }

  render() {
    return html`<uui-box headline="Sessions" headline-variant="h2">
        <div slot="header-actions">${this.#renderFilter()}</div>
        ${this._loading && this._data ? html`<uui-loader-bar></uui-loader-bar>` : nothing} ${this.#renderList()}
      </uui-box>
      ${this._data?.ready
        ? html`<p class="footnote muted small">
            Covers the CMS only, not Forms, Automate or Engage. Changes are kept for ${this._data.retentionDays} days.
          </p>`
        : nothing}
      ${this.#renderResult()}
      <div class="announcer" role="status">${this._announcement}</div>`;
  }

  static styles = [
    UmbTextStyles,
    css`
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-space-4);
        padding: var(--uui-size-layout-1);
      }
      .muted {
        color: var(--uui-color-text-alt);
      }
      .small {
        font-size: var(--uui-type-small-size);
      }
      .loader {
        display: flex;
        justify-content: center;
        align-items: center;
        gap: var(--uui-size-space-3);
        padding: var(--uui-size-layout-1);
      }
      .empty {
        text-align: center;
        padding: var(--uui-size-layout-2) var(--uui-size-space-4);
        margin: 0;
        color: var(--uui-color-text-alt);
      }
      .notice {
        display: flex;
        align-items: flex-start;
        gap: var(--uui-size-space-3);
        padding: var(--uui-size-space-3) var(--uui-size-space-4);
        border: 1px solid var(--uui-color-divider);
        border-left: 4px solid var(--uui-color-warning-standalone);
        border-radius: var(--uui-border-radius);
        background: var(--uui-color-surface-alt);
        margin: 0 0 var(--uui-size-space-4);
        overflow-wrap: anywhere;
      }
      .notice umb-icon {
        flex: none;
        margin-top: 2px;
      }
      ul {
        list-style: none;
        margin: 0;
        padding: 0;
      }
      .session {
        border: 1px solid var(--uui-color-border);
        border-radius: var(--uui-border-radius);
      }
      .session + .session {
        margin-top: var(--uui-size-space-3);
      }
      .session-head {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: var(--uui-size-space-3);
        padding-right: var(--uui-size-space-4);
        background: var(--uui-color-surface-alt);
      }
      .session-toggle {
        flex: 1 1 16rem;
        min-width: 0;
        display: flex;
        align-items: center;
        gap: var(--uui-size-space-3);
        padding: var(--uui-size-space-3) var(--uui-size-space-4);
        border: 0;
        background: transparent;
        font: inherit;
        color: var(--uui-color-text);
        text-align: left;
        cursor: pointer;
      }
      .session-toggle:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: -2px;
      }
      .session-text {
        display: flex;
        flex-direction: column;
        min-width: 0;
        overflow-wrap: anywhere;
      }
      .session-actions {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        justify-content: flex-end;
        gap: var(--uui-size-space-3);
        margin-left: auto;
        padding: var(--uui-size-space-2) 0 var(--uui-size-space-2) var(--uui-size-space-4);
      }
      /* UUI's default colour outranks its disabled colour, so a disabled button would look enabled. */
      .session-actions uui-button[disabled],
      .change-actions uui-button[disabled] {
        --uui-button-contrast-disabled: var(--uui-color-disabled-contrast);
        --uui-button-border-color-disabled: var(--uui-color-disabled);
      }
      .session-actions uui-button[disabled] {
        --uui-button-background-color-disabled: var(--uui-color-disabled);
      }
      .details-body {
        padding: var(--uui-size-space-3) var(--uui-size-space-4);
        border-top: 1px solid var(--uui-color-divider);
      }
      .change {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: var(--uui-size-space-3);
        padding: var(--uui-size-space-3) 0;
      }
      .change + .change {
        border-top: 1px solid var(--uui-color-divider);
      }
      /* Muted by colour, not opacity, and still over 4.5:1 in both themes; --uui-color-text-alt is as strong as text. */
      .change.is-undone .change-text,
      .change.is-undone .change-text .muted,
      .change.is-undone .change-icon {
        color: color-mix(in srgb, var(--uui-color-text) 65%, var(--uui-color-surface));
      }
      .change:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: -2px;
      }
      .change-icon {
        flex: none;
      }
      .change-icon.is-blocked {
        color: var(--uui-color-warning-standalone);
      }
      .change-text {
        flex: 1 1 14rem;
        min-width: 0;
        overflow-wrap: anywhere;
      }
      .reason {
        font-weight: 600;
      }
      .change-actions {
        display: flex;
        flex-wrap: wrap;
        gap: var(--uui-size-space-2);
        margin-left: auto;
      }
      .more {
        width: 100%;
        margin-top: var(--uui-size-space-3);
      }
      uui-pagination {
        display: block;
        margin-top: var(--uui-size-space-4);
      }
      .footnote {
        margin: 0;
      }
      /* For screen readers only, and always there, so that what appears in it is announced. */
      .announcer {
        position: absolute;
        width: 1px;
        height: 1px;
        overflow: hidden;
        clip-path: inset(50%);
        white-space: nowrap;
      }
      .result {
        position: sticky;
        bottom: var(--uui-size-space-4);
        z-index: 2;
        max-height: 45vh;
        overflow: auto;
        padding: var(--uui-size-space-4) var(--uui-size-space-5);
        border: 1px solid var(--uui-color-border);
        border-left: 4px solid var(--uui-color-warning-standalone);
        border-radius: var(--uui-border-radius);
        background: var(--uui-color-surface);
        box-shadow: var(--uui-shadow-depth-3, var(--uui-shadow-depth-1));
        overflow-wrap: anywhere;
      }
      .result.is-clean {
        border-left-color: var(--uui-color-positive-standalone);
      }
      .result:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: 2px;
      }
      .result-head {
        display: flex;
        align-items: center;
        gap: var(--uui-size-space-3);
      }
      .result-title {
        flex: 1;
        min-width: 0;
      }
      .result h3 {
        margin: 0;
        font-size: var(--uui-type-h5-size, 1.125rem);
      }
      .result h4 {
        margin: var(--uui-size-space-4) 0 var(--uui-size-space-1);
      }
      .result ul {
        list-style: disc;
        padding-left: 1.15em;
      }
      .result p {
        margin-bottom: 0;
      }
    `,
  ];
}

customElements.define("umbrella-sessions", UmbrellaSessionsElement);
export default UmbrellaSessionsElement;
