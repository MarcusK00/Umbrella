import { css, html, nothing, repeat } from "@umbraco-cms/backoffice/external/lit";
import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { umbConfirmModal, umbOpenModal } from "@umbraco-cms/backoffice/modal";
import { UmbTextStyles } from "@umbraco-cms/backoffice/style";
import { formatDate, request } from "./umbrella-api.js";
import { formatRelative } from "./umbrella-access.js";
import { bannerStyles } from "./umbrella-banner.js";
import { kindColor, kindStyles } from "./umbrella-session-activity.js";
import {
  NO_FILTERS,
  STATUSES,
  activeFilters,
  changeKind,
  isFiltered,
  kindsIn,
  kindsText,
  listQuery,
  matchText,
  openPath,
  sessionsHeadline,
  undoneText,
} from "./umbrella-sessions-filters.js";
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
  groupByDay,
  isUndone,
  itemName,
  liveText,
  namesText,
  rangeText,
  resultDetails,
  resultText,
  summaryText,
  timeText,
  titleText,
  undoSummary,
  whatText,
} from "./umbrella-sessions-logic.js";

const SESSIONS_PER_PAGE = 20;
const CHANGES_PER_STEP = 100;
const SEARCH_DELAY_MS = 300;

// Where the list was, kept while the backoffice is open: a link to an item leaves the dashboard and comes back.
const memory = { filters: NO_FILTERS, page: 1, open: null };

const sessionTitle = (s) => [s.clientName, s.userName].filter(Boolean).join(" · ");
const sessionRange = (s) => rangeText(formatDate(s.firstChange), formatDate(s.lastChange));

/** The icon on the timeline: undone and blocked say so, else what was done. */
function changeIcon(change) {
  if (isUndone(change)) return "icon-undo";
  if (change.error || change.block !== "none") return "icon-alert";
  if (change.what.includes("created")) return "icon-add";
  if (change.what.includes("trashed") || change.what.includes("deleted")) return "icon-trash";
  if (change.what.includes("moved")) return "icon-enter";
  return changeKind(change) === "published" ? "icon-globe" : "icon-edit";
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
 * Settings → Umbrella → Sessions: what each AI session changed, with compare and undo. A banner, the changes by kind and
 * by day (`umbrella-session-activity.js`), and a paged list with search and filters, grouped by day and titled by what was
 * changed, with one session open at a time as a timeline. A confirmation is built from the session as loaded right
 * before it. The result of an undo stays under the session's summary (or at the top, when that session isn't open) until
 * it is closed or the next undo starts; rows only show as undone once the site says so.
 */
export class UmbrellaSessionsElement extends UmbLitElement {
  static properties = {
    _data: { state: true },
    _error: { state: true },
    _loading: { state: true },
    _summary: { state: true },
    _summaryError: { state: true },
    _users: { state: true },
    _filters: { state: true },
    _page: { state: true },
    _open: { state: true },
    _details: { state: true },
    _detailsError: { state: true },
    _shown: { state: true },
    _busy: { state: true },
    _result: { state: true },
    _settled: { state: true },
    _announcement: { state: true },
  };

  #auth;
  #listSeq = 0;
  #summarySeq = 0;
  #detailsSeq = 0;
  #searchTimer;
  // Set when a reload was asked for before the auth context arrived.
  #wanted = false;
  #focusWanted = false;

  constructor() {
    super();
    this._data = null;
    this._error = null;
    this._loading = false;
    this._summary = null;
    this._summaryError = null;
    this._users = [];
    this._filters = memory.filters;
    this._page = memory.page;
    this._open = memory.open;
    this._details = null;
    this._detailsError = null;
    this._shown = CHANGES_PER_STEP;
    // While a confirmation is prepared or an undo runs: { sessionId, changeId }, changeId null for the whole session.
    this._busy = null;
    this._result = null;
    // The changes the last undo undid, for their row to settle calmly.
    this._settled = new Set();
    // What the live region says.
    this._announcement = "";
    this.consumeContext(UMB_AUTH_CONTEXT, (ctx) => {
      if (!ctx) return;
      this.#auth = ctx;
      if (this.#wanted) this.reload();
    });
  }

  /** Loads the summary, the list and the open session again; called each time the tab is shown. */
  reload() {
    if (!this.#auth) {
      this.#wanted = true;
      return;
    }
    this.#loadUsers();
    this.#loadSummary();
    this.#loadList();
    if (this._open) this.#loadDetails();
  }

  /** Shows one API user's sessions and no other filter (the Overview's "Sessions"). */
  selectUser(key) {
    clearTimeout(this.#searchTimer);
    this._filters = { ...NO_FILTERS, userKey: key };
    this._page = 1;
    this.#close();
    this._data = null;
    this.reload();
  }

  /** Puts the keyboard on the first session, or on the list's region when there is none; waits for the list. */
  focusList() {
    this.#focusWanted = true;
    this.#focusWhenLoaded();
  }

  async #focusWhenLoaded() {
    if (!this.#focusWanted || (!this._data && !this._error)) return;
    this.#focusWanted = false;
    await this.updateComplete;
    (this.shadowRoot?.querySelector(".session-toggle") ?? this.shadowRoot?.querySelector(".content"))?.focus();
  }

  disconnectedCallback() {
    super.disconnectedCallback();
    clearTimeout(this.#searchTimer);
  }

  updated() {
    Object.assign(memory, { filters: this._filters, page: this._page, open: this._open });
    this.#focusWhenLoaded();
  }

  async #loadSummary() {
    const seq = ++this.#summarySeq;
    try {
      const summary = await request(this.#auth, "GET", "sessions/summary");
      if (seq !== this.#summarySeq) return;
      this._summary = summary;
      this._summaryError = null;
    } catch (error) {
      if (seq !== this.#summarySeq) return;
      this._summaryError = error.message;
    }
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
    const filtered = isFiltered(this._filters);
    const query = listQuery(this._filters, (this._page - 1) * SESSIONS_PER_PAGE, SESSIONS_PER_PAGE);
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
      // With the filters it was asked for, so that "no match" is never said about other ones.
      this._data = { ...data, filtered };
      this._error = null;
      // A filter or a page that leaves the open session out closes it.
      if (this._open && !data.items.some((s) => s.id === this._open)) this.#close();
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
    this._settled = new Set();
  }

  #toggle(id) {
    const open = this._open !== id;
    this.#close();
    if (!open) return;
    this._open = id;
    this.#loadDetails();
  }

  /** The rows stay while the matching ones load. */
  async #setFilters(patch) {
    const filters = { ...this._filters, ...patch };
    if (Object.keys(filters).every((key) => filters[key] === this._filters[key])) return;
    this._filters = filters;
    this._page = 1;
    await this.#loadList();
    if (this._data) this._announcement = `${matchText(this._data.total)} found`;
  }

  #search(text) {
    clearTimeout(this.#searchTimer);
    this.#searchTimer = setTimeout(() => this.#setFilters({ search: text }), SEARCH_DELAY_MS);
  }

  async #clearFilters(key) {
    // A search still being typed goes too when it, or everything, is taken off.
    if (!key || key === "search") {
      clearTimeout(this.#searchTimer);
      this.shadowRoot.querySelector(".search").value = "";
    }
    this.#setFilters(key ? { [key]: "" } : NO_FILTERS);
    // The button that was pressed is gone.
    await this.updateComplete;
    (this.shadowRoot?.querySelector(".chip") ?? this.shadowRoot?.querySelector(".search"))?.focus();
  }

  #goToPage(page) {
    if (page === this._page) return;
    this._page = page;
    this.#close();
    this.#loadList();
  }

  /** A link to an item is about to leave the dashboard. */
  #leaving() {
    this.dispatchEvent(new CustomEvent("umbrella-open-item", { bubbles: true, composed: true }));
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
      this._result = { sessionId: id, about, title: "Nothing was undone", error: `Could not check the session: ${error.message}` };
      this._announcement = `Nothing was undone. ${this._result.error}`;
      await this.#showResult();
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
      this._settled = new Set(answer.undone.map((o) => o.changeId));
      const result = { ...answer, skipped: [...left, ...answer.skipped] };
      this._result = {
        sessionId: details.id,
        about,
        title: resultText(result),
        undone: answer.undone.length,
        ...resultDetails(result),
      };
      this._announcement = this._result.title;
    } catch (error) {
      this._result = {
        sessionId: details.id,
        about,
        title: "The undo failed. Some changes may have been undone.",
        error: error.message,
        reload: true,
      };
      this._announcement = this._result.title;
    }
    // Rows show as undone only from what the site says now.
    await Promise.all([this.#loadSummary(), this.#loadList(), this._open ? this.#loadDetails() : null]);
    this._busy = null;
    // The button that was pressed is gone or disabled; keep the keyboard's place at the answer.
    await this.#showResult();
  }

  async #showResult() {
    await this.updateComplete;
    const result = this.shadowRoot?.querySelector(".result");
    result?.scrollIntoView({ block: "nearest" });
    result?.focus({ preventScroll: true });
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
    (
      this.shadowRoot?.querySelector('.session-toggle[aria-expanded="true"]') ??
      this.shadowRoot?.querySelector(".session-toggle") ??
      this.shadowRoot?.querySelector(".content")
    )?.focus();
  }

  #renderBanner({ look, icon, headline, lead, leadText }) {
    return html`<uui-box class="status ${look}">
      <div class="status-head" role="status">
        <span class="status-icon">${icon ? html`<umb-icon name=${icon}></umb-icon>` : html`<uui-loader-circle></uui-loader-circle>`}</span>
        <div class="status-text">
          <h2 title=${headline}>${headline}</h2>
          ${lead ? html`<p title=${leadText ?? lead}>${lead}</p>` : nothing}
        </div>
      </div>
    </uui-box>`;
  }

  /** What the Overview's banner does, for AI sessions; in its place, so that switching between them moves nothing. */
  #renderStatus() {
    const attention = (headline, lead) => this.#renderBanner({ look: "attention", icon: "icon-alert", headline, lead });
    if (this._summaryError) return attention("Could not load the sessions", this._summaryError);
    const s = this._summary;
    if (!s) return this.#renderBanner({ look: "ready", headline: "Loading…" });
    if (!s.ready) {
      return attention("Sessions needs a database update.", "Run Umbrella's package migration under Packages, then reload.");
    }
    if (!s.enabled) return attention("Recording is switched off", "(Umbraco:Mcp:Rewind:Enabled)");
    if (!s.sessions) {
      return this.#renderBanner({
        look: "ready",
        icon: "icon-history",
        headline: "Nothing to undo yet",
        lead: "What an AI tool changes shows up here, ready to undo. Try asking it: “Change the opening hours on the About page”.",
      });
    }
    const changes = countText(s.changes);
    const latest = s.latest;
    const tool = latest?.clientName ? ` in ${latest.clientName}` : "";
    return this.#renderBanner({
      look: "ready",
      icon: "icon-history",
      headline: sessionsHeadline(s),
      lead: latest
        ? html`${changes} <span class="sep">·</span> Latest <span title=${formatDate(latest.at)}>${formatRelative(latest.at)}</span> by
            <strong>${latest.userName}</strong>${tool}`
        : changes,
      leadText: latest ? `${changes} · Latest ${formatRelative(latest.at)} by ${latest.userName}${tool}` : changes,
    });
  }

  #userName(key) {
    return this._users.find((u) => u.key === key)?.name;
  }

  /** A choice is offered only when there is more than one thing to choose; a filter in use is also a tag below. */
  #renderSelect(label, key, all, choices) {
    const value = this._filters[key];
    const options = [{ name: all, value: "" }, ...choices].map((o) => ({ ...o, selected: o.value === value }));
    return html`<uui-select label=${label} .options=${options} @change=${(e) => this.#setFilters({ [key]: e.target.value })}></uui-select>`;
  }

  #renderFilters() {
    const clients = this._summary?.clients ?? [];
    const tags = activeFilters(this._filters, this.#userName(this._filters.userKey));
    return html`<div class="filters" role="search" aria-label="Filter sessions">
        <uui-input
          class="search"
          type="search"
          label="Search by page or item name"
          placeholder="Search by page or item name"
          maxlength="100"
          .value=${this._filters.search}
          @input=${(e) => this.#search(e.target.value)}
        >
          <umb-icon slot="prepend" name="icon-search"></umb-icon>
        </uui-input>
        ${this._users.length > 1
          ? this.#renderSelect("API user", "userKey", "All API users", this._users.map((u) => ({ name: u.name, value: u.key })))
          : nothing}
        ${clients.length > 1
          ? this.#renderSelect("AI tool", "client", "All AI tools", clients.map((c) => ({ name: c, value: c })))
          : nothing}
        ${this.#renderSelect("Status", "status", "All statuses", STATUSES.filter((o) => o.value))}
      </div>
      ${tags.length
        ? html`<div class="active-filters">
            <span class="found">${this._loading || !this._data ? "Searching…" : `${matchText(this._data.total)} found`}</span>
            ${tags.map(
              (t) => html`<button type="button" class="chip" aria-label="Remove filter ${t.name}: ${t.label}" @click=${() => this.#clearFilters(t.key)}>
                <span class="chip-name">${t.name}:</span> <span class="chip-value">${t.label}</span>
                <umb-icon name="icon-delete" aria-hidden="true"></umb-icon>
              </button>`,
            )}
            <uui-button look="default" compact label="Clear all" @click=${() => this.#clearFilters()}></uui-button>
          </div>`
        : nothing}`;
  }

  /** One change on the timeline. The two button columns are kept when a button isn't offered, so that the buttons line up. */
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
    const path = openPath(change);
    const kind = undone || reason ? "" : changeKind(change);
    return html`<li
      class="change ${undone ? "is-undone" : ""} ${reason ? "is-blocked" : ""} ${this._settled.has(change.id) ? "is-settling" : ""}"
      data-change=${change.id}
      tabindex="-1"
    >
      <time class="when muted small" datetime=${change.at}>${formatDate(change.at).split(" ")[1]}</time>
      <span class="node" aria-hidden="true" style=${kindColor(kind)}>
        <span class="node-icon ${kind ? "kind-tint" : ""}"><umb-icon class=${kind ? "kind-icon" : ""} name=${changeIcon(change)}></umb-icon></span>
      </span>
      <div class="change-text">
        <div class="change-first">
          <span><strong class="change-name">${name}</strong> <span class="muted">${whatText(change)}</span></span>
          ${path
            ? html`<a class="open" href=${path} aria-label="Open ${name}" title="Open ${name}" @click=${this.#leaving}
                >Open<umb-icon name="icon-out" aria-hidden="true"></umb-icon
              ></a>`
            : nothing}
        </div>
        ${undone
          ? html`<div class="muted small">Undone by ${change.undoneBy || "somebody"}, ${formatDate(change.undoneAt)}</div>`
          : nothing}
        ${reason || live
          ? html`<div class="muted small">
              ${reason ? html`<span class="reason">${reason}</span>` : nothing}
              ${reason && live ? html`<span aria-hidden="true"> · </span>` : nothing}
              ${live ? html`<span id="live-${change.id}">${live}</span>` : nothing}
            </div>`
          : nothing}
      </div>
      ${canCompare(change)
        ? html`<uui-button class="compare" look="default" label="Compare ${name}" @click=${() => this.#compare(change)}>Compare</uui-button>`
        : nothing}
      ${canUndo(change)
        ? html`<uui-button
            class="undo"
            look="outline"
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
            class="undo"
            look="outline"
            color="danger"
            data-anyway=${change.id}
            label="Undo anyway: ${name}${effect}"
            aria-describedby=${live ? `live-${change.id}` : nothing}
            ?disabled=${busy}
            state=${waiting ? "waiting" : nothing}
            @click=${() => this.#confirmUndo(change.id)}
            >Undo anyway</uui-button
          >`
        : nothing}
    </li>`;
  }

  /** What is under an open session's row: what can be undone, the last result, and the changes. */
  #renderDetails(id) {
    const details = this._details?.id === id ? this._details : null;
    const result = this._result?.sessionId === id ? this.#renderResult() : nothing;
    if (this._detailsError) {
      return html`<div class="details">
        ${result}
        <p role="alert">Could not load the session: ${this._detailsError}</p>
        <uui-button look="secondary" label="Try again" @click=${() => this.#loadDetails()}></uui-button>
      </div>`;
    }
    if (!details) {
      return html`<div class="details">
        ${result}
        <div class="loader" role="status"><uui-loader></uui-loader><span>Loading changes…</span></div>
      </div>`;
    }
    const { changes, incomplete } = details;
    const left = changes.length - this._shown;
    const waiting = this.#isBusy(id, null);
    const undoable = undoSummary(changes).ids.length;
    return html`<div class="slide">
      <div class="details">
        <div class="details-head">
          <span class="summary muted">${summaryText(changes)}</span>
          <uui-button
            class="undo-session"
            look="outline"
            label="Undo session"
            ?disabled=${undoable === 0 || (this._busy !== null && !waiting)}
            state=${waiting ? "waiting" : nothing}
            @click=${() => this.#confirmUndo(null)}
          ></uui-button>
        </div>
        ${result}
        ${incomplete
          ? html`<p class="incomplete small">
              <umb-icon name="icon-alert" aria-hidden="true"></umb-icon>Some changes in this session could not be recorded.
            </p>`
          : nothing}
        <ul class="changes">
          ${repeat(changes.slice(0, this._shown), (c) => c.id, (c) => this.#renderChange(c))}
        </ul>
        ${left > 0
          ? html`<uui-button class="more" look="placeholder" label="Show more (${left} left)" @click=${this.#showMore}></uui-button>`
          : nothing}
      </div>
    </div>`;
  }

  #renderSession(s) {
    const open = this._open === s.id;
    const names = namesText(s);
    const time = timeText(formatDate(s.firstChange), formatDate(s.lastChange));
    const kinds = kindsIn(s.kinds);
    const undone = undoneText(s);
    return html`<li class="session ${open ? "is-open" : ""}">
      <button
        type="button"
        class="session-toggle"
        aria-expanded=${open ? "true" : "false"}
        aria-controls="session-${s.id}"
        @click=${() => this.#toggle(s.id)}
      >
        <uui-avatar name=${s.clientName || s.userName} aria-hidden="true"></uui-avatar>
        <span class="session-text">
          <strong class="session-title" title=${names}>${titleText(s)}</strong>
          <span class="muted small">${[s.clientName, s.userName, time].filter(Boolean).join(" · ")}</span>
        </span>
        <span class="session-marks">
          ${s.incomplete ? html`<uui-tag class="compact-tag" color="warning" look="primary">Incomplete</uui-tag>` : nothing}
          ${undone ? html`<span class="undone-tag"><umb-icon name="icon-undo" aria-hidden="true"></umb-icon>${undone}</span>` : nothing}
          ${kinds.length
            ? html`<span class="badges" role="img" aria-label=${kindsText(s.kinds)} title=${kindsText(s.kinds)}>
                ${kinds.map(
                  (k) => html`<span class="badge kind-tint" style=${kindColor(k.id)}>
                    <umb-icon class="kind-icon" name=${k.icon}></umb-icon>${k.count}
                  </span>`,
                )}
              </span>`
            : names
              ? html`<span class="muted small">${countText(s.changes)}</span>`
              : nothing}
        </span>
        <uui-symbol-expand class="muted" ?open=${open}></uui-symbol-expand>
      </button>
      <div id="session-${s.id}">${open ? this.#renderDetails(s.id) : nothing}</div>
    </li>`;
  }

  #renderList() {
    if (this._error) {
      return html`<div class="list">
        <div class="empty" role="alert">
          <p>Could not load the sessions: ${this._error}</p>
          <uui-button look="secondary" label="Try again" @click=${() => this.reload()}></uui-button>
        </div>
      </div>`;
    }
    if (!this._data) {
      return html`<div class="list"><div class="loader" role="status"><uui-loader></uui-loader><span>Loading sessions…</span></div></div>`;
    }
    const { total, items, filtered } = this._data;
    const pages = Math.ceil(total / SESSIONS_PER_PAGE);
    return html`${total === 0 && !this._loading
        ? html`<div class="list">
            <div class="empty">
              <span class="empty-icon"><umb-icon name=${filtered ? "icon-search" : "icon-history"}></umb-icon></span>
              <p><strong>${filtered ? "No sessions match these filters" : "No sessions"}</strong></p>
              ${filtered ? html`<uui-button look="secondary" label="Clear all" @click=${() => this.#clearFilters()}></uui-button>` : nothing}
            </div>
          </div>`
        : nothing}
      ${items.length
        ? html`<div class="list">
            ${repeat(
              groupByDay(items, new Date()),
              (group) => group.day,
              (group) => html`<h3 class="day">${group.day}</h3>
                <ul>
                  ${repeat(group.sessions, (s) => s.id, (s) => this.#renderSession(s))}
                </ul>`,
            )}
          </div>`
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
      <umb-icon class="result-icon" name=${clean ? "icon-check" : "icon-alert"} aria-hidden="true"></umb-icon>
      <div class="result-body">
        <h3>${r.title}</h3>
        <span class="muted small">${r.about}</span>
        ${r.error
          ? html`<p>${r.error}</p>
              ${r.reload ? html`<uui-button look="secondary" label="Reload" @click=${() => this.reload()}></uui-button>` : nothing}`
          : html`${this.#renderResultGroup("Skipped", r.skipped)} ${this.#renderResultGroup("Failed", r.failed)}
            ${this.#renderResultGroup("Undone, with notes", r.notes)}`}
      </div>
      <uui-button class="result-close" look="default" compact label="Close result" @click=${this.#closeResult}>
        <umb-icon name="icon-delete"></umb-icon>
      </uui-button>
    </section>`;
  }

  render() {
    const summary = this._summary;
    // Nothing to show and nothing to filter: the banner says it all.
    const shown = this._error || isFiltered(this._filters) || Boolean(this._data?.total) || Boolean(summary?.ready && summary.sessions);
    // Under its session when that is on the page and open, else over the list.
    const inSession = this._result && this._open === this._result.sessionId && this._data?.items.some((s) => s.id === this._open);
    return html`${this.#renderStatus()}
      ${summary?.ready && summary.sessions
        ? html`<umbrella-session-activity
            .summary=${summary}
            .kind=${this._filters.kind}
            .day=${this._filters.day}
            @pick=${(e) => this.#setFilters(e.detail)}
          ></umbrella-session-activity>`
        : nothing}
      ${shown
        ? html`<uui-box headline="Sessions" headline-variant="h2">
            <div class="content" tabindex="-1" role="region" aria-label="Sessions">
              ${this._loading && this._data ? html`<uui-loader-bar></uui-loader-bar>` : nothing} ${this.#renderFilters()}
              ${inSession ? nothing : this.#renderResult()} ${this.#renderList()}
            </div>
          </uui-box>`
        : nothing}
      ${summary?.ready
        ? html`<p class="footnote muted small">
            Covers the CMS only, not Forms, Automate or Engage. Changes are kept for ${summary.retentionDays} days.
          </p>`
        : nothing}
      <div class="announcer" role="status">${this._announcement}</div>`;
  }

  static styles = [
    UmbTextStyles,
    bannerStyles,
    kindStyles,
    css`
      :host {
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-layout-1);
        padding: var(--uui-size-layout-1);
      }
      /* Over 4.5:1 in both themes; --uui-color-text-alt is as strong as the text. */
      .muted {
        color: color-mix(in srgb, var(--uui-color-text) 70%, var(--uui-color-surface));
      }
      .small {
        font-size: var(--uui-type-small-size);
      }
      .content {
        position: relative;
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-space-4);
        container-type: inline-size;
      }
      .content:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: 2px;
      }
      /* Over the content, so that nothing moves while the list loads again. */
      uui-loader-bar {
        position: absolute;
        top: calc(-1 * var(--uui-size-space-3));
        left: 0;
        right: 0;
      }
      .loader {
        display: flex;
        justify-content: center;
        align-items: center;
        gap: var(--uui-size-space-3);
        padding: var(--uui-size-layout-1);
      }

      .filters {
        display: flex;
        flex-wrap: wrap;
        gap: var(--uui-size-space-3);
      }
      .filters uui-input {
        flex: 1 1 16rem;
        min-width: 0;
      }
      .filters uui-input umb-icon {
        align-self: center;
        margin-left: var(--uui-size-space-3);
      }
      .filters uui-select {
        flex: 0 1 auto;
        min-width: 10rem;
        max-width: 16rem;
      }
      @container (max-width: 34rem) {
        .filters uui-select {
          flex: 1 1 10rem;
          max-width: none;
        }
      }
      .active-filters {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: var(--uui-size-space-2) var(--uui-size-space-3);
      }
      .found {
        font-weight: 700;
      }
      .chip {
        display: inline-flex;
        align-items: center;
        gap: var(--uui-size-space-2);
        min-height: 28px;
        max-width: 100%;
        padding: 0 var(--uui-size-space-3);
        border: 1px solid var(--uui-color-border);
        border-radius: 999px;
        background: var(--uui-color-surface-alt);
        font: inherit;
        font-size: var(--uui-type-small-size);
        color: var(--uui-color-text);
        cursor: pointer;
      }
      .chip:hover {
        border-color: var(--uui-color-border-emphasis);
      }
      .chip:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: 1px;
      }
      .chip-value {
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
        font-weight: 700;
      }

      .empty {
        display: flex;
        flex-direction: column;
        align-items: center;
        gap: var(--uui-size-space-3);
        text-align: center;
        padding: var(--uui-size-layout-2) var(--uui-size-space-4);
      }
      .empty p {
        margin: 0;
      }
      .empty-icon {
        display: inline-grid;
        place-items: center;
        width: 3.5rem;
        height: 3.5rem;
        border-radius: 50%;
        background: var(--uui-color-surface-alt);
        font-size: 1.75rem;
      }
      ul {
        list-style: none;
        margin: 0;
        padding: 0;
      }

      /* One list, as the Connections table: a border around it all and a line between the rows. */
      .list {
        border: 1px solid var(--uui-color-divider-standalone);
        border-radius: var(--uui-border-radius-3);
        overflow: clip;
      }
      .day {
        margin: 0;
        padding: var(--uui-size-space-2) var(--uui-size-space-4);
        background: var(--uui-color-surface-alt);
        font-size: var(--uui-type-small-size);
        font-weight: 700;
      }
      ul + .day {
        border-top: 1px solid var(--uui-color-border);
      }
      .session {
        border-top: 1px solid var(--uui-color-border);
        transition: background-color 120ms ease;
      }
      .session:has(> .session-toggle:hover),
      .session.is-open {
        background: var(--uui-color-surface-emphasis);
      }
      .session-toggle {
        box-sizing: border-box;
        width: 100%;
        display: grid;
        grid-template-columns: auto minmax(0, 1fr) auto auto;
        grid-template-areas: "avatar text marks chevron";
        align-items: center;
        column-gap: var(--uui-size-space-4);
        row-gap: var(--uui-size-space-2);
        padding: var(--uui-size-space-3) var(--uui-size-space-5) var(--uui-size-space-3) var(--uui-size-space-4);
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
      uui-avatar {
        grid-area: avatar;
        font-size: 0.75rem;
        width: 2.25rem;
        height: 2.25rem;
      }
      .session-text {
        grid-area: text;
        min-width: 0;
        display: flex;
        flex-direction: column;
        gap: 2px;
        overflow-wrap: anywhere;
      }
      .session-title {
        overflow: hidden;
        text-overflow: ellipsis;
        white-space: nowrap;
      }
      .session-marks {
        grid-area: marks;
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        justify-content: flex-end;
        gap: var(--uui-size-space-3);
      }
      uui-symbol-expand {
        grid-area: chevron;
      }
      @container (max-width: 40rem) {
        .session-toggle {
          grid-template-columns: auto minmax(0, 1fr) auto;
          grid-template-areas:
            "avatar text chevron"
            ". marks marks";
        }
        .session-marks {
          justify-content: flex-start;
        }
        /* Two lines before the names are cut, where one holds too few. */
        .session-title {
          display: -webkit-box;
          -webkit-box-orient: vertical;
          -webkit-line-clamp: 2;
          line-clamp: 2;
          white-space: normal;
        }
      }
      .badges {
        display: inline-flex;
        flex-wrap: wrap;
        gap: var(--uui-size-space-2);
      }
      .badge {
        display: inline-flex;
        align-items: center;
        gap: 5px;
        height: 24px;
        padding: 0 var(--uui-size-space-3);
        border-radius: 999px;
        font-size: var(--uui-type-small-size);
        font-weight: 700;
        font-variant-numeric: tabular-nums;
      }
      .undone-tag {
        display: inline-flex;
        align-items: center;
        gap: 5px;
        height: 22px;
        padding: 0 var(--uui-size-space-3);
        border: 1px solid var(--uui-color-border-emphasis);
        border-radius: 999px;
        font-size: var(--uui-type-small-size);
        white-space: nowrap;
      }
      uui-tag.compact-tag {
        --uui-tag-font-size: 0.6875rem;
        --uui-tag-padding: 0 6px;
      }

      /* An open session: its changes on the row's own surface, set in from it. */
      .slide {
        display: grid;
        grid-template-columns: minmax(0, 1fr);
        grid-template-rows: 1fr;
      }
      .details {
        min-height: 0;
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-space-3);
        padding: 0 var(--uui-size-space-4) var(--uui-size-space-3);
        container-type: inline-size;
      }
      @media (prefers-reduced-motion: no-preference) {
        .slide {
          animation: slide-open 220ms ease;
        }
        .slide > .details {
          overflow: clip;
        }
      }
      @keyframes slide-open {
        from {
          grid-template-rows: 0fr;
        }
      }
      .details p {
        margin: 0;
      }
      .details > uui-button {
        align-self: flex-start;
      }
      .details-head {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        justify-content: space-between;
        gap: var(--uui-size-space-3);
        padding-top: var(--uui-size-space-3);
        border-top: 1px solid var(--uui-color-border);
      }
      .incomplete {
        display: flex;
        align-items: center;
        gap: var(--uui-size-space-2);
      }
      .incomplete umb-icon {
        color: var(--uui-color-warning-standalone);
      }

      /* A timeline: time, the icon on its line, text, then a column for Compare and one for Undo, the same in every row. */
      .change {
        display: grid;
        grid-template-columns: 2.75rem 2rem minmax(0, 1fr) 6.5rem 8rem;
        grid-template-areas: "when node text compare undo";
        align-items: center;
        column-gap: var(--uui-size-space-3);
        border-radius: var(--uui-border-radius);
      }
      .change:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: -2px;
      }
      .when {
        grid-area: when;
        font-variant-numeric: tabular-nums;
      }
      /* The line runs from icon to icon: above and below each, but not before the first or after the last. */
      .node {
        grid-area: node;
        align-self: stretch;
        display: grid;
        grid-template-rows: minmax(0, 1fr) 2rem minmax(0, 1fr);
        justify-items: center;
      }
      .node::before,
      .node::after {
        content: "";
        width: 2px;
        min-height: var(--uui-size-space-3);
        background: var(--uui-color-border);
      }
      .change:first-child .node::before,
      .change:last-child .node::after {
        visibility: hidden;
      }
      .node-icon {
        box-sizing: border-box;
        display: grid;
        place-items: center;
        width: 2rem;
        height: 2rem;
        border-radius: 50%;
      }
      .change.is-undone .node-icon {
        border: 1px dashed var(--uui-color-border-emphasis);
      }
      .change.is-blocked .node-icon {
        border: 1px solid var(--uui-color-warning-standalone);
        background: color-mix(in srgb, var(--uui-color-warning-standalone) 18%, var(--uui-color-surface));
        color: color-mix(in srgb, var(--uui-color-warning-standalone) 75%, var(--uui-color-text));
      }
      .change-text {
        grid-area: text;
        min-width: 0;
        padding: var(--uui-size-space-3) 0;
        overflow-wrap: anywhere;
      }
      .change-first {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        column-gap: var(--uui-size-space-3);
      }
      .open {
        display: inline-flex;
        align-items: center;
        gap: 4px;
        min-height: 24px;
        margin-block: -2px;
        font-size: var(--uui-type-small-size);
        color: var(--uui-color-interactive);
        text-decoration: none;
      }
      .open:hover {
        color: var(--uui-color-interactive-emphasis);
        text-decoration: underline;
      }
      .open:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: 1px;
      }
      .reason {
        font-weight: 700;
        color: var(--uui-color-text);
      }
      .compare {
        grid-area: compare;
      }
      .undo {
        grid-area: undo;
      }
      @container (max-width: 34rem) {
        .change {
          grid-template-columns: 2.75rem 2rem 6.5rem 8rem minmax(0, 1fr);
          grid-template-areas:
            "when node text text text"
            ". node compare undo .";
        }
        .change uui-button {
          margin-bottom: var(--uui-size-space-3);
        }
      }
      /* On a phone: the time above the text, and no empty column after the buttons. */
      @container (max-width: 24rem) {
        .change {
          grid-template-columns: 2rem 5.5rem minmax(0, 8rem);
          grid-template-areas:
            "node when when"
            "node text text"
            "node compare undo";
          column-gap: var(--uui-size-space-2);
          justify-content: start;
        }
        .when {
          padding-top: var(--uui-size-space-3);
          align-self: end;
        }
        .change-text {
          padding-top: 0;
        }
      }
      /* Muted by colour, not opacity, and still over 4.5:1 in both themes. */
      .change.is-undone .change-text,
      .change.is-undone .change-text .muted,
      .change.is-undone .node-icon {
        color: color-mix(in srgb, var(--uui-color-text) 65%, var(--uui-color-surface));
      }
      @media (prefers-reduced-motion: no-preference) {
        .change-text,
        .node-icon {
          transition: color 600ms ease;
        }
        .change.is-settling {
          animation: settle 1600ms ease;
        }
      }
      @keyframes settle {
        from {
          background: color-mix(in srgb, var(--uui-color-positive) 22%, transparent);
        }
      }
      .change uui-button,
      .details-head uui-button {
        --uui-button-height: 32px;
        --uui-button-padding-left-factor: 2;
        --uui-button-padding-right-factor: 2;
      }
      /* UUI's default colour outranks its disabled colour, so a disabled button would look enabled. */
      .change uui-button[disabled],
      .details-head uui-button[disabled] {
        --uui-button-contrast-disabled: var(--uui-color-disabled-contrast);
        --uui-button-border-color-disabled: var(--uui-color-disabled-standalone);
      }
      /* On the dark theme's surfaces the danger colour alone is under 4.5:1. */
      @container style(--uui-color-scheme: dark) {
        .change uui-button[color="danger"] {
          --uui-button-contrast: color-mix(in srgb, var(--uui-color-danger-standalone) 45%, var(--uui-color-text));
          --uui-button-contrast-hover: var(--uui-button-contrast);
        }
      }
      .more {
        width: 100%;
      }
      uui-pagination {
        display: block;
      }
      .footnote {
        margin: calc(-1 * var(--uui-size-space-4)) 0 0;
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
        display: flex;
        align-items: flex-start;
        gap: var(--uui-size-space-3);
        padding: var(--uui-size-space-3) var(--uui-size-space-4);
        border: 1px solid var(--uui-color-border);
        border-radius: var(--uui-border-radius);
        background: var(--uui-color-surface);
        overflow-wrap: anywhere;
      }
      .result-icon {
        flex: none;
        margin-top: 2px;
        color: var(--uui-color-warning-standalone);
      }
      .result.is-clean .result-icon {
        color: var(--uui-color-positive-standalone);
      }
      .result:focus {
        outline: none;
      }
      .result:focus-visible {
        outline: 2px solid var(--uui-color-focus);
        outline-offset: 2px;
      }
      .result-body {
        flex: 1;
        min-width: 0;
      }
      .result h3 {
        margin: 0;
        font-size: var(--uui-type-default-size);
      }
      .result h4 {
        margin: var(--uui-size-space-3) 0 var(--uui-size-space-1);
      }
      .result ul {
        list-style: disc;
        padding-left: 1.15em;
      }
      .result-body > p {
        margin: var(--uui-size-space-2) 0;
      }
      .result-close {
        flex: none;
      }
    `,
  ];
}

customElements.define("umbrella-sessions", UmbrellaSessionsElement);
export default UmbrellaSessionsElement;
