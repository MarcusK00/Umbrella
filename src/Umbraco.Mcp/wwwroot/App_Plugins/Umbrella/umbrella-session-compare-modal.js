import { css, html, nothing } from "@umbraco-cms/backoffice/external/lit";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { UmbModalBaseElement } from "@umbraco-cms/backoffice/modal";
import { UmbTextStyles } from "@umbraco-cms/backoffice/style";
import { comparisonGroups } from "./umbrella-sessions-logic.js";

/** The fields that aren't properties; a property can have one of these aliases too (`isProperty`). */
const FIELD_LABELS = { name: "Name", template: "Template", parent: "Location", published: "Published" };

function languageName(culture) {
  try {
    const name = new Intl.DisplayNames(["en"], { type: "language" }).of(culture);
    return name && name !== culture ? `${name}, ${culture}` : culture;
  } catch {
    return culture;
  }
}

/**
 * What an item was before a session next to what it is now, field by field; once for the draft and the published version
 * when both differ alike. Values are only ever rendered as text.
 * Data: `{ sessionId, changeId, name }`. Read-only; it only closes.
 */
export class UmbrellaSessionCompareModalElement extends UmbModalBaseElement {
  static properties = {
    _comparison: { state: true },
    _error: { state: true },
  };

  #auth;

  constructor() {
    super();
    this._comparison = null;
    this._error = null;
    this.consumeContext(UMB_AUTH_CONTEXT, (ctx) => {
      if (!ctx || this.#auth) return;
      this.#auth = ctx;
      this.#load();
    });
  }

  /** Its own call, not `request`: the message for 403 and 404 depends on the status. */
  async #load() {
    const { sessionId, changeId } = this.data;
    const config = this.#auth.getOpenApiConfiguration();
    const path = `sessions/${encodeURIComponent(sessionId)}/changes/${encodeURIComponent(changeId)}`;
    try {
      const response = await fetch(`${config.base}/umbraco/management/api/v1/mcp/${path}`, {
        credentials: config.credentials,
        headers: { Authorization: `Bearer ${await config.token()}` },
      });
      if (response.status === 403) this._error = "You don't have permission to see this item.";
      else if (response.status === 404) this._error = "There is nothing to compare.";
      else if (!response.ok) this._error = `Could not load the comparison: HTTP ${response.status}`;
      else this._comparison = await response.json();
    } catch (error) {
      this._error = `Could not load the comparison: ${error.message}`;
    }
  }

  #label(difference) {
    if (difference.isProperty) return difference.field;
    return FIELD_LABELS[difference.field] ?? difference.field;
  }

  #renderValue(difference, value) {
    if (value === null || value === undefined) {
      // No parent is the top of the tree, not a missing value.
      return html`<span class="none">${!difference.isProperty && difference.field === "parent" ? "Top level" : "(empty)"}</span>`;
    }
    if (!difference.isProperty && difference.field === "published") return value === "true" ? "Yes" : "No";
    return value;
  }

  #renderDifference(difference) {
    const notes = [
      difference.culture ? languageName(difference.culture) : null,
      difference.segment ? `segment ${difference.segment}` : null,
    ].filter(Boolean);
    return html`<div class="difference">
      <h4>
        ${this.#label(difference)}
        ${notes.length ? html`<span class="muted">· ${notes.join(" · ")}</span>` : nothing}
        ${difference.truncated ? html`<span class="muted">(shortened)</span>` : nothing}
      </h4>
      <div class="sides">
        ${[
          ["Before", difference.before],
          ["Now", difference.now],
        ].map(
          ([side, value]) => html`<div class="side is-${side.toLowerCase()}">
            <span class="side-label">${side}</span>
            <div class="value">${this.#renderValue(difference, value)}</div>
          </div>`,
        )}
      </div>
    </div>`;
  }

  #renderBody() {
    if (this._error) return html`<uui-box><p role="alert">${this._error}</p></uui-box>`;
    if (!this._comparison) return html`<div class="loader" role="status"><uui-loader></uui-loader><span>Comparing…</span></div>`;
    const differences = this._comparison.differences ?? [];
    if (differences.length === 0) {
      return html`<uui-box><p>No differences: the item is as it was before this session.</p></uui-box>`;
    }
    return html`<p class="muted intro">What it was before this session, and what it is now.</p>
      ${comparisonGroups(differences).map(
        (group) => html`<uui-box headline=${group.headline}>${group.differences.map((d) => this.#renderDifference(d))}</uui-box>`,
      )}`;
  }

  render() {
    const name = this._comparison?.name || this.data?.name || "";
    return html`<umb-body-layout headline="Compare ${name}">
      <div class="content">${this.#renderBody()}</div>
      <div slot="actions">
        <uui-button look="primary" label="Close" @click=${() => this._rejectModal()}></uui-button>
      </div>
    </umb-body-layout>`;
  }

  static styles = [
    UmbTextStyles,
    css`
      .content {
        display: flex;
        flex-direction: column;
        gap: var(--uui-size-space-4);
      }
      .muted {
        color: var(--uui-color-text-alt);
        font-weight: normal;
      }
      .intro {
        margin: 0;
      }
      .loader {
        display: flex;
        justify-content: center;
        align-items: center;
        gap: var(--uui-size-space-3);
        padding: var(--uui-size-layout-2);
      }
      .difference + .difference {
        margin-top: var(--uui-size-space-4);
        padding-top: var(--uui-size-space-4);
        border-top: 1px solid var(--uui-color-divider);
      }
      h4 {
        margin: 0 0 var(--uui-size-space-2);
        overflow-wrap: anywhere;
      }
      .sides {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(14rem, 1fr));
        gap: var(--uui-size-space-3);
      }
      .side {
        display: flex;
        flex-direction: column;
        gap: 4px;
        min-width: 0;
      }
      .side-label {
        font-size: var(--uui-type-small-size);
        color: var(--uui-color-text-alt);
        font-weight: 700;
      }
      .value {
        flex: 1;
        padding: var(--uui-size-space-2) var(--uui-size-space-3);
        border: 1px solid var(--uui-color-border);
        border-radius: var(--uui-border-radius);
        white-space: pre-wrap;
        overflow-wrap: anywhere;
      }
      /* Told apart by more than colour: what was is dashed, what is now is filled in. */
      .is-before .value {
        border-style: dashed;
      }
      .is-now .value {
        background: var(--uui-color-surface-alt);
        border-color: var(--uui-color-border-emphasis);
      }
      .none {
        color: var(--uui-color-text-alt);
        font-style: italic;
      }
    `,
  ];
}

customElements.define("umbrella-session-compare-modal", UmbrellaSessionCompareModalElement);
export default UmbrellaSessionCompareModalElement;
