/**
 * The chat on the site's own pages: what it knows, and what each action does. It draws in one element of its own after
 * the page, in a closed shadow root, so the site's styles don't reach it and its styles don't reach the site.
 */
import { html, render } from "./lit-html.js";
import { MAX_PLACES, cardView, nextStep, readPicture, restorePicture, takesMore } from "./umbrella-ask-card.js";
import { chatView, extraRightsText, noticeView } from "./umbrella-chat-view.js";
import { overlayView, placeCard, placeOverlay } from "./umbrella-ask-overlay.js";
import { AskPage, labelOfTarget } from "./umbrella-ask-page.js";
import { isWorking, pageOf, placeFor, rectOf } from "./umbrella-ask-logic.js";
import { PageRefresh, softly, typedOnPage } from "./umbrella-ask-refresh.js";
import { always, thisTab } from "./umbrella-ask-store.js";
import { call } from "./umbrella-ask-server.js";
import style from "./umbrella-chat-style.js";

/** Somebody or something still has to act on these. */
const OPEN = ["waiting", "working"];
/** The end of the address when the backoffice opens a page to edit it here (`umbrella-ai-address.js`). */
const TO_EDIT = "#umbrella-ai";
const ANSWERS = ["done", "failed", "noAnswer", "question", "options"];

export class Chat {
  /** From the site: `{ state, listening, asks, shortcuts, ownShortcuts, connection, code }`. Null until the first answer. */
  site = null;
  /** Why the site doesn't answer, or null. */
  problem = null;
  card = null;
  glows = [];
  unread = 0;
  /** Whether the connection is shown, under the status line. */
  details = false;
  /** What the person gives their AI tool to connect: `{ code, until }`, or null. Kept when it has run out. */
  code = null;
  codeError = null;
  /** A change on the page that waits, because showing it would disturb something. */
  held = null;
  status = "";

  #root;
  #view = document.createElement("div");
  #drawing = false;
  #frame = 0;
  #glideUntil = 0;
  #timer = 0;
  #wait = 1000;
  #asking = null;
  #coding = false;
  /** When this tab saw the person connect. Kept in the tab, because the page is loaded again right after. */
  #connectedAt = thisTab.get("connected", 0);
  #checking = null;
  #pins = new Map();
  #refresh = new PageRefresh();
  /** The last status of each request, to see what is new. It lasts for as long as the tab, across pages. */
  #seen = thisTab.get("seen", {});
  #anchors = thisTab.get("anchors", {});

  constructor() {
    this.host = document.createElement("umbrella-chat");
    this.#root = this.host.attachShadow({ mode: "closed" });
    const sheet = new CSSStyleSheet();
    sheet.replaceSync(style);
    this.#root.adoptedStyleSheets = [sheet];
    this.#root.append(this.#view);
    this.#keepToItself();
    document.documentElement.append(this.host);

    this.look = { side: always.get("look", {}).side === "left" ? "left" : "right" };
    this.met = always.get("met", false);
    this.open = always.get("open", true);
    this.mode = thisTab.get("mode", "browse");
    if (location.hash === TO_EDIT) {
      this.open = true;
      this.mode = "point";
      always.set("open", true);
      history.replaceState(history.state, "", location.pathname + location.search);
    }
    this.here = location.pathname;
    this.pageInfo = pageOf(document);
    this.page = new AskPage(this.host, { pick: this.pick, aim: this.#aimed, key: this.#key });
  }

  async start() {
    const keys = PageRefresh.back();
    await this.ask();
    if (!this.site && !this.problem) return;
    this.#glow(this.page.sections.filter((s) => keys.includes(s.key)));
    await this.#restoreCard();
    this.setMode(this.mode);
    // A screen reader only says what changes after the page is there.
    if (this.justConnected) setTimeout(() => this.#sayConnected(), 500);
    document.addEventListener("visibilitychange", () => !document.hidden && this.ask());
    window.addEventListener("focus", () => this.ask());
    window.addEventListener("pageshow", (e) => e.persisted && this.ask());
  }

  /** A script on the site can't press the chat's buttons, and the site's own shortcuts don't hear what is typed here. */
  #keepToItself() {
    const types = ["click", "keydown", "keyup", "keypress", "input", "paste", "submit", "pointerdown", "pointerup", "mousedown",
      "mouseup", "dblclick", "contextmenu", "touchstart", "touchend", "drop"];
    for (const type of types) {
      this.#root.addEventListener(type, (e) => e.isTrusted || type === "submit" || e.stopImmediatePropagation(), { capture: true });
      this.#root.addEventListener(type, (e) => {
        if (type === "keydown" && e.key === "Escape") this.escape();
        e.stopPropagation();
      });
    }
  }

  // ---- What the site knows

  get ready() {
    return this.site?.state === "ready";
  }

  get codeValid() {
    return this.code !== null && Date.now() < this.code.until;
  }

  /** Until the first request, the chat says what the person is connected to. */
  get justConnected() {
    return this.ready && this.#connectedAt > 0;
  }

  /** Just connected: the AI tool needs a moment before it listens. */
  get settling() {
    return this.justConnected && !this.site?.listening && Date.now() - this.#connectedAt < 60_000;
  }

  get asks() {
    return this.site?.asks ?? [];
  }

  get working() {
    return this.ready && !this.problem && isWorking(this.asks, this.site.listening);
  }

  get shortcuts() {
    return this.site ? [...this.site.ownShortcuts, ...this.site.shortcuts] : [];
  }

  /** Whether a question still waits for an answer: it has none once another request replies to it. */
  isOpenQuestion = (ask) => ask.status === "question" && !this.asks.some((m) => m.replyTo === ask.id);

  /** Asks the site how things stand, and goes on asking for as long as something can change. */
  ask() {
    clearTimeout(this.#timer);
    this.#asking ??= call("GET", "umbrella-ai/requests")
      .then((site) => {
        this.problem = null;
        this.#wait = 1000;
        this.#take(site);
      })
      .catch((error) => {
        this.problem = error;
        this.#wait = Math.min(this.#wait * 2, 15_000);
        this.draw();
      })
      .finally(() => {
        this.#asking = null;
        const again = this.problem ? this.problem.status !== 401
          : this.ready ? this.mode === "point" || this.settling || this.asks.some((m) => OPEN.includes(m.status))
          : this.open && this.codeValid;
        if (again && !document.hidden) this.#timer = setTimeout(() => this.ask(), this.#wait);
        // The code or the moment to settle ran out, which no answer from the site will show any more.
        else if (this.code || this.justConnected) {
          if (this.code && !this.codeValid) this.status = "This code has run out.";
          this.draw();
        }
      });
    return this.#asking;
  }

  #take(site) {
    const wasReady = this.ready;
    const connected = this.site?.state === "notLinked" && site.state === "ready";
    this.site = site;
    if (site.state === "switchedOff" || site.state === "notAllowedHere") {
      this.page.setPointing(false);
      this.host.remove();
      return;
    }
    if (this.ready) this.code = this.codeError = null;
    else {
      this.page.setPointing(false);
      this.#connected(0);
      this.#checkCode();
    }
    if (wasReady && !this.ready) this.details = false;
    if (connected) {
      this.#connected(Date.now());
      // The site sent this page without its sections and drafts, as it does to somebody who isn't connected.
      const change = { reload: true, sections: [], page: document };
      if (!typedOnPage()) return this.#show(change);
      this.held = change;
      this.setMode(this.mode);
      this.#sayConnected();
    }
    if (site.state === "notLinked" && this.open && !this.code && !this.codeError) this.getCode();
    const answered = site.asks.filter((m) => ANSWERS.includes(m.status) && this.#seen[m.id] && this.#seen[m.id] !== m.status);
    this.#seen = Object.fromEntries(site.asks.map((m) => [m.id, m.status]));
    thisTab.set("seen", this.#seen);
    for (const ask of answered) this.#answered(ask);
    // To see what an answer changes, the page has to be known from before.
    if (site.asks.some((m) => OPEN.includes(m.status))) this.#refresh.remember();
    if (answered.length) this.#showChanges();
    this.draw();
  }

  #answered(ask) {
    if (!this.open || this.card) this.unread++;
    this.status = `${ask.message ?? { done: "Done", noAnswer: "No answer", options: "Ready to try" }[ask.status] ?? "It didn't work"}`;
    const pin = this.#pins.get(ask.id);
    if (ask.status !== "done" || !pin) return;
    pin.until = Date.now() + 4000;
    setTimeout(() => this.draw(), 4000);
    setTimeout(() => this.draw(), 4250);
  }

  // ---- Connecting

  #connected(at) {
    this.#connectedAt = at;
    thisTab.set("connected", at || null);
  }

  #sayConnected() {
    const { connection } = this.site;
    if (!connection) return;
    this.status = `Connected to ${connection.apiUserName}. ${extraRightsText(connection)}`;
    this.draw();
  }

  /** The site may have lost the code in a restart, or another tab may have used it. Then the chat needs the next one. */
  #checkCode() {
    if (!this.codeValid) return;
    const { code } = this.site;
    if (code) this.code = { code: code.code, until: Date.now() + code.validSeconds * 1000 };
    // In its last seconds it has just run out, and the person asks for a new one when they are there.
    else if (this.code.until - Date.now() < 5000) this.code.until = 0;
    else this.code = null;
  }

  /** The site gives the same code for as long as it works, so every tab shows the same one. */
  getCode = async () => {
    if (this.#coding) return;
    this.#coding = true;
    this.codeError = null;
    try {
      const { code, validSeconds } = await call("POST", "umbrella-ai/code");
      this.code = { code, until: Date.now() + validSeconds * 1000 };
    } catch (error) {
      this.code = null;
      this.codeError = error.message;
    }
    this.#coding = false;
    this.draw();
    await this.#asking;
    this.ask();
  };

  /** From a button, which goes away: the keyboard moves on to the button that takes its place. */
  newCode = async () => {
    await this.getCode();
    this.status = this.codeError ?? "There is a new code.";
    this.draw();
    this.#focus(navigator.clipboard || this.codeError ? ".hello .row button" : "[data-first]");
  };

  disconnect = async () => {
    try {
      await call("DELETE", "umbrella-ai/link");
      this.sayError = null;
      this.status = "Disconnected";
    } catch (error) {
      // Refused: an administrator, or another tab, was first.
      if (error.status !== 403) this.sayError = error.message;
    }
    this.details = false;
    this.draw();
    this.#focus("[data-first]");
    // An answer that is on its way may be from before.
    await this.#asking;
    this.ask();
  };

  // ---- What changed on the page

  #showChanges() {
    this.#checking = (this.#checking ?? Promise.resolve()).then(async () => {
      const change = await this.#refresh.check();
      if (!change) return;
      const { card } = this;
      const busy = this.page.drag || (card && (change.reload || card.text.trim() || card.places.length > 1 || card.pictures.length));
      if (busy || (change.reload && typedOnPage())) this.held = change;
      else this.#show(change);
      this.draw();
    });
  }

  showHeld = () => {
    this.#show(this.held);
    this.held = null;
    this.draw();
  };

  #show(change) {
    const sections = this.#refresh.show(change);
    this.page.read();
    this.#glow(sections);
  }

  #glow(sections) {
    if (!sections.length) return;
    if (this.#moves()) sections.forEach(softly);
    const glows = sections.map((section) => () => rectOf({ kind: "element", section }));
    this.glows = [...this.glows, ...glows];
    this.draw();
    setTimeout(() => {
      this.glows = this.glows.filter((glow) => !glows.includes(glow));
      this.draw();
    }, 1250);
  }

  // ---- Pins

  /** One per request that is open, or was finished a moment ago, on this page. */
  #currentPins() {
    const now = Date.now();
    this.asks.forEach((ask, i) => {
      const known = this.#pins.get(ask.id);
      const first = ask.places[0];
      const open = OPEN.includes(ask.status) || ["failed", "noAnswer", "options"].includes(ask.status) || this.isOpenQuestion(ask);
      if (!first || first.kind === "page" || first.pageUrl !== this.here || !(open || known?.until > now - 250)) {
        this.#pins.delete(ask.id);
        return;
      }
      const spot = known?.spot ?? this.page.follow(this.#anchors[ask.id]?.[0] ?? anchorFrom(first));
      this.#pins.set(ask.id, { ask, spot, number: i + 1, until: known?.until, leaving: known?.until <= now });
    });
    for (const id of this.#pins.keys()) if (!this.asks.some((m) => m.id === id)) this.#pins.delete(id);
    return this.mode === "point" ? [...this.#pins.values()] : [];
  }

  openPin = (ask) => {
    if (this.isOpenQuestion(ask)) this.answer(ask);
    else this.setOpen(true);
  };

  // ---- Pointing

  setMode = (mode, byKeys = false) => {
    this.mode = mode;
    thisTab.set("mode", mode);
    this.page.setPointing(mode === "point" && this.ready && this.met, byKeys);
    if (mode === "point") this.ask();
    this.draw();
  };

  #aimed = (was) => {
    const now = this.page.aimed;
    // The outline glides from one element to the next, but doesn't fly in from where it was last time.
    this.#glideUntil = was?.kind === "element" && now?.kind === "element" ? performance.now() + 140 : 0;
    if (this.page.byKeys && now) this.status = labelOfTarget(now);
    this.draw();
  };

  #placeOf(target) {
    const { sections } = this.page;
    const anchor = this.page.anchor(target);
    return {
      target,
      anchor,
      spot: this.page.follow(anchor, target),
      place: placeFor(1, target, sections, this.pageInfo, this.here),
    };
  }

  pick = (target, add) => {
    const { card } = this;
    if (card?.sending) return;
    const place = { ...this.#placeOf(target), clicked: target.element };
    if (card && add && !card.reply) {
      const known = card.places.some((p) => p.target && p.target.kind === target.kind && target.kind !== "area" && p.target.element === target.element && p.target.before === target.before);
      if (known || card.places.length >= MAX_PLACES) return this.#nudge();
      card.places = [...card.places, place];
      return this.#cardChanged(true);
    }
    if (card && (card.reply || card.text.trim() || card.places.length > 1 || card.pictures.length)) return this.#nudge();
    this.page.aim(null);
    this.details = false;
    this.card = { places: [place], text: "", pictures: [], reply: null, at: 0, error: null, sending: false, saved: false };
    this.#cardChanged(true);
  };

  answer = (ask) => {
    if (this.card?.text.trim()) return this.#nudge();
    const pin = this.#pins.get(ask.id);
    const anchor = this.#anchors[ask.id]?.[0] ?? (ask.places[0] && anchorFrom(ask.places[0]));
    this.details = false;
    const places = anchor ? [{ target: null, anchor, spot: pin?.spot ?? this.page.follow(anchor), place: ask.places[0] }] : [];
    this.card = { places, text: "", pictures: [], reply: ask, at: 0, error: null, sending: false, saved: false };
    this.#cardChanged(true);
  };

  closeCard = () => {
    this.card = null;
    this.#cardChanged(false);
    if (this.held) this.showHeld();
  };

  escape = () => {
    if (this.details) {
      // Its buttons go, so the keyboard goes back to the line that opened them.
      if (this.#root.activeElement?.closest(".details")) this.#focus(".state");
      this.details = false;
    } else if (this.card) return this.card.sending || this.closeCard();
    else if (this.mode === "point") return this.setMode("browse");
    this.draw();
  };

  #key = (e) => {
    if (e.key === "Escape") this.escape();
    if (e.metaKey || e.ctrlKey || e.altKey || e.repeat || this.card || !this.ready || !this.met) return;
    if (e.key.toLowerCase() === "e") this.setMode(this.mode === "point" ? "browse" : "point", true);
  };

  #cardChanged(focus) {
    const { card } = this;
    thisTab.set("card", card && this.#keep(card, true)) || thisTab.set("card", this.#keep(card, false));
    this.draw();
    if (focus) this.#focus("textarea");
  }

  /** The card as plain data. Pictures may be too much for a browser to keep; the words never are. */
  #keep = (card, pictures) => ({
    text: card.text,
    reply: card.reply,
    places: card.places.map(({ anchor, place }) => ({ anchor, place })),
    pictures: pictures ? card.pictures.map(({ name, data }) => ({ name, data })) : [],
  });

  async #restoreCard() {
    const kept = thisTab.get("card", null);
    if (!kept || !this.ready) return;
    const pictures = await Promise.all(kept.pictures.map((p) => restorePicture(p).catch(() => null)));
    const places = kept.places.map(({ anchor, place }) => ({
      anchor, place, target: null, spot: place.pageUrl === this.here ? this.page.follow(anchor) : () => null,
    }));
    this.card = { places, text: kept.text, reply: kept.reply, pictures: pictures.filter(Boolean), at: 0, error: null, sending: false, saved: false };
  }

  resize = (by) => {
    const step = nextStep(this.card.places[0], this.page.sections, by);
    if (step) this.resizeTo(step);
  };

  resizeTo = ({ element, section }) => {
    const { clicked } = this.card.places[0];
    this.card.places = [{ ...this.#placeOf({ kind: "element", element, section }), clicked }];
    this.#cardChanged(true);
  };

  removePlace = (place) => {
    this.card.places = this.card.places.filter((p) => p !== place);
    this.#cardChanged(true);
  };

  addPictures = async (files) => {
    const { card } = this;
    card.error = files.length > takesMore(card) ? "There can be three pictures at most." : null;
    for (const file of files.slice(0, takesMore(card))) {
      try {
        const picture = await readPicture(file);
        card.pictures = [...card.pictures, picture];
      } catch (error) {
        card.error = error.message;
      }
      if (this.card === card) this.#cardChanged(false);
    }
    this.draw();
  };

  removePicture = (picture) => {
    this.card.pictures = this.card.pictures.filter((p) => p !== picture);
    this.#cardChanged(true);
  };

  saveShortcut = async () => {
    const { card } = this;
    const text = card.text.trim();
    const own = this.site.ownShortcuts;
    const name = text.replace(/\s+/g, " ");
    const shortcut = {
      id: newId(), name: name.length > 40 ? `${name.slice(0, 39).trimEnd()}…` : name, icon: "own", text,
      fits: card.places[0].place.kind === "gap" ? "gap" : "any", sectionTypes: [],
    };
    try {
      if (!own.some((s) => s.text === text)) await call("PUT", "umbrella-ai/requests/shortcuts", { shortcuts: [shortcut, ...own] });
      card.saved = true;
      card.error = null;
      this.ask();
    } catch (error) {
      card.error = error.message;
    }
    this.draw();
  };

  // ---- Sending

  send = async (text) => {
    const { card } = this;
    if (card.sending) return;
    if (!text.trim()) return this.#nudge();
    card.sending = true;
    card.error = null;
    this.draw();
    try {
      const ask = await call("POST", "umbrella-ai/requests", {
        text: text.trim(),
        places: card.reply ? [] : card.places.map((p, i) => ({ ...p.place, number: i + 1 })),
        pictures: card.pictures.map(({ name, data }) => ({ name, data })),
        replyTo: card.reply?.id ?? null,
      });
      this.#sent(ask, card.places.map((p) => p.anchor));
      if (this.card !== card) return;
      await this.#shrink(card);
      this.closeCard();
    } catch (error) {
      card.sending = false;
      card.error = error.message;
      if (this.card === card) this.#cardChanged(true);
    }
  };

  /** Asks for something on the whole page, from the chat. Gives false when the text has to stay where it was. */
  askPage = async (text) => {
    try {
      const ask = await call("POST", "umbrella-ai/requests", {
        text: text.trim(), places: [placeFor(1, { kind: "page" }, [], this.pageInfo, this.here)], pictures: [], replyTo: null,
      });
      this.#sent(ask, []);
      this.sayError = null;
      return true;
    } catch (error) {
      this.sayError = error.message;
      this.draw();
      return false;
    }
  };

  #sent(ask, anchors) {
    this.site = { ...this.site, asks: [...this.asks, ask] };
    this.#seen[ask.id] = ask.status;
    this.#anchors = Object.fromEntries([...Object.entries(this.#anchors).slice(-49), [ask.id, anchors]]);
    thisTab.set("seen", this.#seen);
    thisTab.set("anchors", this.#anchors);
    this.#refresh.remember();
    this.status = "Sent";
    this.#connected(0);
    this.draw();
    this.ask();
  }

  /** Again, or away with it. */
  act = async (ask, method, path) => {
    try {
      await call(method, path);
    } catch (error) {
      if (error.status !== 404) this.sayError = error.message;
    }
    // Sent again it is as good as new, so the next answer counts.
    if (method === "POST") this.#seen[ask.id] = "waiting";
    this.ask();
  };

  // ---- The panel

  setOpen = (open) => {
    this.open = open;
    this.details = false;
    this.unread = 0;
    always.set("open", open);
    this.draw();
    if (open) this.ask();
    this.#focus(open ? "[data-first]" : ".bubble");
  };

  meet = (mode) => {
    this.met = true;
    always.set("met", true);
    // Always, as a page opened from the backoffice starts in Edit.
    this.setMode(mode);
    if (mode === "browse") this.setOpen(false);
  };

  switchSide = () => {
    this.look = { side: this.look.side === "left" ? "right" : "left" };
    always.set("look", this.look);
    this.draw();
  };

  toggleDetails = () => {
    this.details = !this.details;
    this.draw();
  };

  // ---- Drawing

  draw = () => {
    if (this.#drawing) return;
    this.#drawing = true;
    queueMicrotask(() => {
      this.#drawing = false;
      this.#draw();
    });
  };

  #draw() {
    if (!this.host.isConnected || (!this.site && !this.problem)) return;
    const { card } = this;
    const on = {
      changed: () => this.#cardChanged(false), send: this.send, close: this.closeCard, resize: this.resize, resizeTo: this.resizeTo,
      removePlace: this.removePlace, addPictures: this.addPictures, removePicture: this.removePicture, saveShortcut: this.saveShortcut,
    };
    const log = this.#root.querySelector(".body");
    const atEnd = !log || log.scrollTop + log.clientHeight > log.scrollHeight - 30;
    render(html`
      ${overlayView({ card, pins: this.#currentPins(), glows: this.glows, openPin: this.openPin })}
      ${card ? cardView({ card, shortcuts: this.shortcuts, sections: this.page.sections, here: this.here, on }) : ""}
      ${noticeView(this)}
      ${chatView(this)}
      <div class="unseen" role="status">${this.status}</div>`, this.#view);
    const body = this.#root.querySelector(".body");
    if (body && atEnd) body.scrollTop = body.scrollHeight;
    this.#follow();
    this.#run();
  }

  /** Follows the page once per frame, but only while there is something that has to. */
  #run() {
    const needed = this.page.active || this.card || this.glows.length || this.#pins.size;
    if (needed && !this.#frame) {
      const next = () => {
        this.#frame = requestAnimationFrame(next);
        this.#follow();
      };
      this.#frame = requestAnimationFrame(next);
    } else if (!needed) {
      cancelAnimationFrame(this.#frame);
      this.#frame = 0;
    }
  }

  #follow() {
    placeOverlay(this.#root, this.page, this.#glideUntil);
    const card = this.#root.querySelector(".card");
    if (card && !this.card?.leaving) placeCard(card, this.card?.places[0]?.spot() ?? null, this.look.side);
  }

  #focus(selector) {
    queueMicrotask(() => queueMicrotask(() => this.#root.querySelector(selector)?.focus({ preventScroll: true })));
  }

  #moves = () => !matchMedia("(prefers-reduced-motion: reduce)").matches;

  /** Says no: what is written would be lost. */
  #nudge() {
    this.#root.querySelector(".card")?.animate([{ translate: "0" }, { translate: "-5px" }, { translate: "4px" }, { translate: "0" }], { duration: 240 });
    this.#focus("textarea");
  }

  /** The card turns into the pin on the place. */
  async #shrink(card) {
    const element = this.#root.querySelector(".card");
    const rect = card.places[0]?.spot();
    if (!element || !rect || !this.#moves()) return;
    card.leaving = true;
    const from = element.getBoundingClientRect();
    element.style.transformOrigin = "0 0";
    await element.animate([
      { transform: "none", opacity: 1 },
      { transform: `translate(${rect.left - from.left}px, ${rect.top - from.top}px) scale(.08)`, opacity: 0.2 },
    ], { duration: 190, easing: "cubic-bezier(.4, 0, .6, 1)" }).finished;
  }
}

/** Where a request is when this tab didn't make it: its section. */
function anchorFrom(place) {
  const ref = (b) => (b ? { key: b.key, nth: 0 } : null);
  if (place.kind === "gap") return { kind: "gap", before: ref(place.before), after: ref(place.after) };
  return { kind: "element", section: ref(place.block ?? place.contains[0]) ?? { key: "", nth: 0 }, whole: true, steps: [] };
}

/** `crypto.randomUUID` is only there on https and localhost. */
function newId() {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  return [...bytes].map((b) => b.toString(16).padStart(2, "0")).join("").replace(/^(.{8})(.{4})(.{4})(.{4})/, "$1-$2-$3-$4-");
}
