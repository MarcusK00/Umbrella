import { css, html, nothing } from "@umbraco-cms/backoffice/external/lit";
import { request } from "./umbrella-api.js";

/**
 * The weekly usage signal on the Overview: a question until somebody answers for the site, then one quiet line to change
 * the answer. The site decides whether to ask (`canAsk`), and keeps the signal off until a person says yes.
 */

export const TEXT = {
  headline: "Is Umbrella useful to you?",
  question: "Let us count this site. Once a week it sends Umbrella's version and on how many days it was used. Nothing else.",
  yes: "Count this site",
  no: "No thanks",
  on: "Weekly usage signal: on",
  off: "Weekly usage signal: off",
  minimal: "Weekly usage signal: off, because Umbraco's telemetry is set to Minimal",
  turnOn: "Turn on",
  turnOff: "Turn off",
  example: "Example of what is sent: ",
  failed: "Could not save your answer",
};

/** `{ share, blockedBy, canAsk, example }`, or null when it can't be read, which hides it and breaks nothing else. */
export const loadUsageSignal = (auth) => request(auth, "GET", "usage-signal").catch(() => null);

export const saveUsageSignal = (auth, share) => request(auth, "PUT", "usage-signal", { share });

/** The question, or nothing. Both answers look the same, and either one removes it for everybody. */
export function usageQuestion(state, onAnswer) {
  if (!state?.canAsk) return nothing;
  const button = (label, share) =>
    html`<uui-button look="secondary" label=${label} @click=${() => onAnswer(share)}>${label}</uui-button>`;
  return html`<uui-box class="usage-question">
    <div class="usage-row">
      <div class="usage-text">
        <h3>${TEXT.headline}</h3>
        <p title=${exampleOf(state)}>${TEXT.question}</p>
      </div>
      <div class="usage-buttons">${button(TEXT.yes, true)} ${button(TEXT.no, false)}</div>
    </div>
  </uui-box>`;
}

/** The line at the bottom, or nothing while nobody has answered or the site can't send it at all. */
export function usageLine(state, onAnswer) {
  if (typeof state?.share !== "boolean" || state.blockedBy === "noAddress" || state.blockedBy === "setting") return nothing;
  const minimal = state.blockedBy === "umbracoTelemetry";
  const change = (label, share) =>
    html`<uui-button compact look="default" label=${`${label} the weekly usage signal`} @click=${() => onAnswer(share)}
      >${label}</uui-button
    >`;
  // A yes can always be taken back; a new one has no effect while Umbraco's telemetry is Minimal.
  const action = state.share ? change(TEXT.turnOff, false) : minimal ? nothing : change(TEXT.turnOn, true);
  return html`<div class="usage-line">
    <span title=${exampleOf(state)}>${minimal ? TEXT.minimal : state.share ? TEXT.on : TEXT.off}</span>${action}
  </div>`;
}

const exampleOf = (state) => TEXT.example + JSON.stringify(state.example);

export const usageStyles = css`
  .usage-row {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: var(--uui-size-space-3) var(--uui-size-space-5);
  }
  .usage-text {
    flex: 1 1 18rem;
  }
  .usage-text h3,
  .usage-text p {
    margin: 0;
  }
  .usage-buttons {
    display: flex;
    flex-wrap: wrap;
    gap: var(--uui-size-space-3);
  }
  .usage-line {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: var(--uui-size-space-2);
    color: var(--uui-color-text-alt);
    font-size: var(--uui-type-small-size);
  }
`;
