/** The chat's panel, the round button it folds into, and the welcome. */
import { html, nothing } from "./lit-html.js";
import { icon, umbrella } from "./umbrella-ask-icons.js";

const COMMAND = "Wait for my requests";
const SHOWN = 20;
const CONNECT = "Connect to Point & ask, code";
const COLOURS = [["#3544b1", "Blue"], ["#c2255c", "Pink"], ["#0b7285", "Teal"], ["#a34700", "Orange"], ["#5f3dc4", "Purple"]];

export function chatView(chat) {
  const { look, mode, open, card, unread, ready, met } = chat;
  const pointing = mode === "point" && ready;
  if (!open || card) {
    return html`
      <button class="bubble ${look.side} ${pointing ? "pointing" : ""}" title="Change this page with your AI tool"
        ?hidden=${!!card} @click=${() => chat.setOpen(true)}>
        ${umbrella}<span>${pointing ? "Pointing" : "Change this page"}</span>
        ${unread ? html`<i aria-label="${unread} new">${unread}</i>` : nothing}
      </button>`;
  }
  return html`
    <section class="chat ${look.side}" aria-label="Change this page">
      <header>
        ${umbrella}
        <span class="who"><b>Umbrella</b>${met || !ready ? html`<small><span class="dot ${ready && chat.site.listening ? "on" : ""}"></span>${stateOf(chat)}</small>` : nothing}</span>
        ${ready && met ? html`<button class="icon" aria-label="Look" title="Look" aria-expanded=${chat.prefs} @click=${chat.togglePrefs}>${icon("look")}</button>` : nothing}
        <button class="icon" data-first aria-label="Fold the chat away" title="Fold away" @click=${() => chat.setOpen(false)}>${icon("down")}</button>
      </header>
      ${chat.problem ? problemView(chat) : !ready ? notLinkedView(chat) : !met ? helloView(chat) : [
        switchView(chat, pointing),
        chat.prefs ? prefsView(chat) : nothing,
        connectedView(chat),
        logView(chat, pointing),
        sayView(chat),
      ]}
    </section>`;
}

function stateOf({ problem, ready, site, settling }) {
  if (problem) return problem.status === 401 ? "Signed out" : "No contact with the site";
  if (!ready) return "Not connected yet";
  if (settling) return "Connected";
  return site.listening ? "Your AI tool is listening" : "Your AI tool isn't listening";
}

const problemView = ({ problem }) => html`
  <div class="hello">
    <b>${problem.message}</b>
    ${problem.status === 401
      ? html`<p>Sign in to Umbraco again, then load this page again.</p>`
      : html`<p>Trying again by itself.</p>`}
  </div>`;

/** Shows the idea without words, for somebody who has never heard of it. */
const demo = html`
  <div class="demo" aria-hidden="true">
    <i class="line1"></i><i class="line2"></i><i class="button"></i><span class="request">Make it red</span>
    <svg class="mouse" viewBox="0 0 24 24"><path d="M5 3l6 17 2.5-6.500L20 11z"></path></svg>
  </div>`;

const notLinkedView = (chat) => html`
  <div class="hello">
    ${demo}
    <b>Point at anything. Say what you want.</b>
    ${codeView(chat)}
    <p class="muted">No AI tool connected to this site yet? Ask an administrator for a connection. Visitors don't see this.</p>
  </div>`;

function codeView(chat) {
  if (chat.codeError) {
    return html`<p role="alert">${chat.codeError}</p>
      <div class="row"><button class="btn main" @click=${chat.newCode}>Try again</button></div>`;
  }
  if (!chat.code) return html`<p>Getting your code…</p>`;
  if (!chat.codeValid) {
    return html`<p>This code has run out.</p>
      <div class="row"><button class="btn main" @click=${chat.newCode}>New code</button></div>`;
  }
  const { code } = chat.code;
  return html`
    <div class="listen connect">Tell your AI tool:
      <code>${CONNECT} <span class="code">${code}</span></code>
      <span class="row"><span class="dot"></span>Waiting for your AI tool…
        ${copyButton(`${CONNECT} ${code}`, "btn main end")}</span>
    </div>`;
}

export const extraRightsText = ({ extraRights }) =>
  (extraRights.length ? `Its AI tool can do more than you can yourself: ${extraRights.join(", ")}.` : "");

const connectedView = ({ justConnected, site }) => (justConnected && site.connection ? html`
  <p class="connected">Connected to <b>${site.connection.apiUserName}</b>. ${extraRightsText(site.connection)}</p>` : nothing);

const helloView = (chat) => html`
  <div class="hello">
    ${connectedView(chat)}
    ${demo}
    <b>Point at anything. Say what you want.</b>
    <p>Your AI tool changes the page while you watch. Visitors don't see this chat, and content is saved as a draft.</p>
    <div class="row">
      <button class="btn main" @click=${() => chat.meet("point")}>Try it on this page</button>
      <button class="btn" @click=${() => chat.meet("browse")}>Not now</button>
    </div>
  </div>`;

const switchView = (chat, pointing) => html`
  <div class="switch ${pointing ? "pointing" : ""}" role="group" aria-label="What a click on the page does">
    <button aria-pressed=${!pointing} @click=${() => chat.setMode("browse")}>${icon("hand")}Look around</button>
    <button aria-pressed=${pointing} @click=${(e) => chat.setMode("point", e.detail === 0)}>${icon("pin")}Point</button>
  </div>`;

function logView(chat, pointing) {
  const { asks, site } = chat;
  return html`
    <div class="body" role="group" aria-label="Your requests">
      ${asks.length ? asks.slice(-SHOWN).map((ask) => askView(chat, ask)) : pointing
        ? html`<p><b>Click what you want to change.</b></p>
          <p class="muted">Or click the line between two sections to add something. <span class="keys">Drag for an area, hold
            Shift for several places, and hold Alt to use the page for a moment. With the keyboard: arrows, then Enter.</span></p>`
        : html`<p><b>The site works as normal.</b></p>
          <p class="muted">Switch to Point when you want to change something. You see your drafts too, not only what is live.</p>`}
      ${site.listening || chat.settling ? nothing : html`
        <div class="listen">Your AI tool isn't listening. Tell it this, once:
          <span class="row"><code>${COMMAND}</code>
            ${copyButton(COMMAND, "link")}</span>
        </div>`}
    </div>`;
}

/** A browser has no clipboard on plain http, except on localhost. */
const copyButton = (text, look) => (navigator.clipboard
  ? html`<button class=${look} @click=${(e) => copy(e.currentTarget, text)}>Copy</button>` : nothing);

async function copy(button, text) {
  await navigator.clipboard.writeText(text);
  button.textContent = "Copied";
  // The code next to it can change.
  setTimeout(() => { button.textContent = "Copy"; }, 2000);
}

function askView(chat, ask) {
  const place = ask.places[0];
  const elsewhere = place && place.pageUrl !== chat.here;
  const question = chat.isOpenQuestion(ask);
  return html`
    <p class="me"><small>${whereOf(ask)}${elsewhere ? html` on <a href=${place.pageUrl}>${place.pageUrl}</a>` : nothing}</small>${ask.text}</p>
    <div class="ai ${ask.status}">
      <p>${answerOf(chat, ask)}</p>
      ${question ? html`<button class="link" @click=${() => chat.answer(ask)}>Answer</button>` : nothing}
      ${ask.status === "waiting" ? html`<button class="link" @click=${() => chat.act(ask, "DELETE", `point-and-ask/requests/${ask.id}`)}>Cancel</button>` : nothing}
      ${ask.status === "failed" || ask.status === "noAnswer" ? html`
        <button class="link" @click=${() => chat.act(ask, "POST", `point-and-ask/requests/${ask.id}/again`)}>Send again</button>
        <button class="link" @click=${() => chat.act(ask, "DELETE", `point-and-ask/requests/${ask.id}`)}>Remove</button>` : nothing}
    </div>`;
}

const whereOf = (ask) => ask.places.map((p) => (p.kind === "page" ? "Whole page" : p.title)).join(" + ") || "Your answer";

function answerOf({ site }, { status, message, options }) {
  switch (status) {
    case "waiting": return site.listening ? "Sent" : "Waiting for your AI tool";
    case "working": return `${message ?? "Working on it"}…`;
    case "options": return options.length > 1 ? `${options.length} versions are ready: ${options.map((o) => o.name).join(", ")}` : "Ready to try";
    case "noAnswer": return "No answer in ten minutes.";
    case "failed": return message || "It didn't work.";
    default: return message || "Done";
  }
}

function sayView(chat) {
  const submit = async (e) => {
    e.preventDefault();
    const input = e.target.querySelector("input");
    const text = input.value;
    if (!text.trim() || input.readOnly) return;
    input.readOnly = true;
    if (await chat.askPage(text)) input.value = "";
    input.readOnly = false;
  };
  return html`
    ${chat.sayError ? html`<p class="error" role="alert">${chat.sayError}</p>` : nothing}
    <form class="say" @submit=${submit}>
      <input aria-label="Ask for something on this page" placeholder="Ask for anything on this page" autocomplete="off" maxlength="2000">
      <button class="btn main" aria-label="Send">${icon("send")}</button>
    </form>`;
}

const prefsView = ({ look, setLook, site, disconnect }) => html`
  <div class="prefs">
    <div class="row"><span>Colour</span><span class="colours">${COLOURS.map(([colour, name]) => html`
      <button data-colour=${colour} aria-label=${name} title=${name} aria-pressed=${colour === look.colour} @click=${() => setLook("colour", colour)}></button>`)}</span></div>
    <div class="row"><span>Side</span><span class="choice">${["left", "right"].map((side) => html`
      <button aria-pressed=${look.side === side} @click=${() => setLook("side", side)}>${side === "left" ? "Left" : "Right"}</button>`)}</span></div>
    <div class="row"><span>Animations</span>
      <button class="toggle" role="switch" aria-label="Animations" aria-checked=${look.move} @click=${() => setLook("move", !look.move)}></button></div>
    <div class="row"><span>Connected to <b>${site.connection?.apiUserName}</b></span>
      <button class="link" @click=${disconnect}>Disconnect</button></div>
    ${site.connection?.extraRights.length ? html`<p class="muted">${extraRightsText(site.connection)}</p>` : nothing}
  </div>`;

/** Something changed on the page while showing it would disturb. */
export const noticeView = (chat) => (chat.held ? html`
  <div class="notice" role="status">The page has changed.<button class="link" @click=${chat.showHeld}>Show it</button></div>` : nothing);
