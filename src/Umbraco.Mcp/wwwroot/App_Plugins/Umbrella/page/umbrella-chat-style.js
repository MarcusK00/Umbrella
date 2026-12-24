/** How the chat, the card and the outlines look. `--um` is the person's own colour. */
export default `
:host { all: initial !important; position: fixed !important; z-index: 2147483000 !important; left: 0 !important; top: 0 !important; width: 0 !important; height: 0 !important; display: block !important; }
@media (hover: none) { .keys { display: none; } }
@media print { :host { display: none !important; } }
:host > div {
  --ease: cubic-bezier(.2, .8, .2, 1); --surface: #fff; --soft: #f3f3f5; --text: #1b1b1f; --quiet: #5c5c66; --border: #d8d7d9; --divider: #ececef;
  font: 14px/1.45 Lato, system-ui, -apple-system, "Segoe UI", sans-serif; color: var(--text); color-scheme: light; text-align: left;
}
* { box-sizing: border-box; }
[hidden] { display: none !important; }
.unseen, .hidden { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); white-space: nowrap; }
p { margin: 0; overflow-wrap: anywhere; }
button, .btn, .icon { -webkit-tap-highlight-color: transparent; }
button:focus-visible, textarea:focus-visible, input:focus-visible, a:focus-visible, .icon:focus-within:has(:focus-visible) { outline: 2px solid var(--um); outline-offset: 2px; }
svg { width: 18px; height: 18px; fill: none; stroke: currentColor; stroke-width: 2; stroke-linecap: round; stroke-linejoin: round; display: block; }
svg.umbrella { width: 36px; height: 36px; padding: 4px; border-radius: 10px; background: #f7f4ef; stroke-width: 14; flex: none; }
.umbrella .a { stroke: #3544b1; } .umbrella .b { stroke: #ffa493; } .umbrella .f { fill: #3544b1; stroke-width: 4; }

/* On the page */
.layer { position: fixed; inset: 0; overflow: hidden; pointer-events: none; z-index: 1; }
.nowhere { visibility: hidden; }
.ring { position: absolute; border: 2px solid var(--um); border-radius: 7px; opacity: 0; transition: opacity 120ms; box-shadow: 0 0 0 1px rgb(255 255 255 / .55); }
.ring.show { opacity: 1; }
.ring.glide { transition: left 120ms var(--ease), top 120ms var(--ease), width 120ms var(--ease), height 120ms var(--ease), opacity 120ms; }
.ring.hover { background: color-mix(in srgb, var(--um) 7%, transparent); }
.ring.set { box-shadow: 0 0 0 1px rgb(255 255 255 / .55), 0 0 0 9999px rgb(10 15 40 / .08); }
.ring.area { border-style: dashed; }
.tag { position: absolute; left: -2px; bottom: 100%; margin-bottom: 4px; background: var(--um); color: #fff; font-size: 12px; font-weight: 600; padding: 3px 9px; border-radius: 6px; white-space: nowrap; }
.low .tag { bottom: auto; top: 100%; margin: 4px 0 0; }
.no { position: absolute; left: -13px; top: -13px; width: 24px; height: 24px; border-radius: 50%; background: var(--um); color: #fff; font-size: 13px; font-weight: 700; display: grid; place-items: center; box-shadow: 0 2px 8px rgb(0 0 0 / .25); }
.gap { position: absolute; height: 0; opacity: 0; transition: opacity 120ms; } .gap.show { opacity: 1; }
.gap::before { content: ""; position: absolute; inset: -1.5px 0 auto; height: 3px; border-radius: 3px; background: var(--um); transform: scaleX(0); transition: transform 160ms var(--ease); }
.gap.show::before { transform: scaleX(1); }
.gap span { position: absolute; left: 50%; top: 0; translate: -50% -50%; display: flex; align-items: center; gap: 7px; background: var(--um); color: #fff; border-radius: 20px; padding: 5px 13px 5px 8px; font-size: 13px; font-weight: 600; white-space: nowrap; scale: .8; transition: scale 160ms var(--ease); }
.gap.show span { scale: 1; }
.gap i { font-style: normal; width: 18px; height: 18px; border-radius: 50%; background: #fff; color: var(--um); display: grid; place-items: center; font-weight: 800; line-height: 1; }
.pin { position: absolute; display: flex; align-items: center; height: 28px; min-width: 28px; border-radius: 14px; background: var(--um); color: #fff; font-family: inherit; font-size: 13px; font-weight: 700; line-height: 1; box-shadow: 0 3px 12px rgb(10 15 40 / .3); pointer-events: auto; cursor: pointer; border: 0; padding: 0; animation: pop 200ms var(--ease) backwards; transition: background 160ms, opacity 200ms; translate: -24px -20px; }
@keyframes pop { from { opacity: 0; transform: scale(.4); } }
.pin em { font-style: normal; width: 28px; text-align: center; flex: none; }
.pin small { font-size: 13px; font-weight: 600; padding-right: 12px; white-space: nowrap; max-width: 260px; overflow: hidden; text-overflow: ellipsis; line-height: 1.4; }
.pin.done { background: #1c7c46; } .pin.failed, .pin.noAnswer { background: #b3261e; } .pin.question { background: #9a5b00; } .pin.leaving { opacity: 0; }
.run { position: absolute; border-radius: 9px; padding: 3px; overflow: hidden; mask: linear-gradient(#000 0 0) content-box exclude, linear-gradient(#000 0 0); background: color-mix(in srgb, var(--um) 30%, transparent); }
.run::before { content: ""; position: absolute; left: 50%; top: 50%; width: 200vmax; height: 200vmax; margin: -100vmax; background: conic-gradient(transparent 0 60%, var(--um) 85%, #fff 95%, transparent); animation: run 1.8s linear infinite; }
@keyframes run { to { transform: rotate(1turn); } }
.glow { position: absolute; border-radius: 9px; animation: glow 1.2s ease-out forwards; }
@keyframes glow { 0% { box-shadow: 0 0 0 0 color-mix(in srgb, #1c9c56 70%, transparent); } 100% { box-shadow: 0 0 0 16px transparent; } }

/* The card */
.card, .chat, .notice { background: var(--surface); border: 1px solid var(--border); box-shadow: 0 14px 44px rgb(10 15 40 / .22), 0 2px 6px rgb(10 15 40 / .1); }
.card { position: fixed; z-index: 4; width: min(348px, calc(100vw - 20px)); max-height: calc(100vh - 20px); overflow: auto; border-radius: 12px; padding: 14px; display: grid; gap: 11px; animation: in 160ms var(--ease) backwards; }
.card.sheet { left: 10px !important; right: 10px; top: auto !important; bottom: 10px; width: auto; }
@keyframes in { from { opacity: 0; transform: translateX(var(--um-from, 6px)); } }
.asks { font-weight: 600; }
.path { display: flex; flex-wrap: wrap; align-items: center; gap: 2px; font-size: 13px; margin: -3px -4px; }
.path button { all: unset; cursor: pointer; padding: 3px 7px; border-radius: 6px; color: var(--quiet); } .path button:hover { background: var(--soft); color: var(--text); }
.path button[aria-pressed=true] { color: var(--um); background: color-mix(in srgb, var(--um) 11%, transparent); font-weight: 700; } .path span { opacity: .4; }
.places { display: flex; flex-wrap: wrap; gap: 6px; }
.place { display: flex; align-items: center; gap: 6px; background: var(--soft); border-radius: 20px; padding: 3px 5px 3px 4px; font-size: 13px; max-width: 100%; overflow-wrap: anywhere; }
.place b { background: var(--um); color: #fff; border-radius: 50%; width: 20px; height: 20px; display: grid; place-items: center; font-size: 12px; flex: none; }
.x { all: unset; cursor: pointer; width: 20px; height: 20px; display: grid; place-items: center; border-radius: 50%; opacity: .6; flex: none; } .x:hover { opacity: 1; background: var(--border); }
textarea { width: 100%; min-height: 78px; resize: none; field-sizing: content; max-height: 220px; font: inherit; font-size: 16px; color: inherit; background: transparent; border: 1px solid var(--border); border-radius: 8px; padding: 10px 11px; }
textarea:focus { outline: 0; border-color: var(--um); box-shadow: 0 0 0 3px color-mix(in srgb, var(--um) 18%, transparent); }
.chips { display: flex; flex-wrap: wrap; gap: 6px; }
.chip { all: unset; box-sizing: border-box; cursor: pointer; border: 1px solid var(--border); border-radius: 16px; padding: 4px 11px; font-size: 13px; transition: background 100ms, border-color 100ms; } .chip:hover, .chip.at { border-color: var(--um); background: color-mix(in srgb, var(--um) 8%, transparent); }
.pics { display: flex; gap: 9px; } .pics div { position: relative; } .pics canvas { width: 62px; height: 62px; border-radius: 8px; display: block; } .pics .x { position: absolute; top: -6px; right: -6px; background: var(--surface); opacity: 1; box-shadow: 0 1px 4px rgb(0 0 0 / .3); }
.row { display: flex; align-items: center; gap: 8px; } .row > .end { margin-left: auto; } .muted { color: var(--quiet); font-size: 13px; }
.error { color: #a1160e; background: #fbe9e7; border-radius: 8px; padding: 7px 10px; font-size: 13px; }
.btn { all: unset; box-sizing: border-box; cursor: pointer; padding: 7px 12px; border-radius: 8px; font-weight: 600; white-space: nowrap; transition: background 100ms, filter 100ms; } .btn:hover { background: var(--soft); }
.btn.main { background: var(--um); color: #fff; padding: 7px 14px; } .btn.main:hover { filter: brightness(1.1); }
[disabled] { opacity: .45; pointer-events: none; }
.icon { all: unset; position: relative; cursor: pointer; width: 32px; height: 32px; border-radius: 8px; display: grid; place-items: center; flex: none; } .icon:hover { background: var(--soft); }
.link { all: unset; cursor: pointer; color: var(--um); font-weight: 600; font-size: 13px; } .link:hover { text-decoration: underline; } .link + .link { margin-left: 12px; }

/* The chat */
.chat { position: fixed; bottom: 16px; z-index: 3; width: min(340px, calc(100vw - 24px)); max-height: calc(100vh - 32px); overflow: hidden; display: flex; flex-direction: column; border-radius: 14px; animation: up 220ms var(--ease) backwards; }
.chat > * { flex: none; }
@keyframes up { from { opacity: 0; transform: translateY(14px) scale(.97); } }
.left { left: 16px; transform-origin: 0 100%; } .right { right: 16px; transform-origin: 100% 100%; }
.chat header { display: flex; align-items: center; gap: 9px; padding: 11px 9px 7px 13px; }
.who { flex: 1; display: grid; line-height: 1.25; } .who small { display: flex; align-items: center; gap: 6px; font-size: 12px; color: var(--quiet); }
.dot { width: 7px; height: 7px; border-radius: 50%; background: #a1a1a1; flex: none; } .dot.on { background: #1c9c56; }
.switch { position: relative; display: grid; grid-template-columns: 1fr 1fr; margin: 4px 12px 12px; padding: 3px; border-radius: 10px; background: var(--soft); }
.switch::before { content: ""; position: absolute; top: 3px; bottom: 3px; left: 3px; width: calc(50% - 3px); border-radius: 8px; background: var(--surface); box-shadow: 0 1px 4px rgb(0 0 0 / .18); transition: translate 180ms var(--ease), background 180ms; } .switch.pointing::before { translate: 100%; background: var(--um); }
.switch button { all: unset; position: relative; cursor: pointer; display: flex; align-items: center; justify-content: center; gap: 7px; padding: 7px 0; border-radius: 8px; color: var(--quiet); font-weight: 600; transition: color 180ms; } .switch button[aria-pressed=true] { color: var(--text); } .switch.pointing button[aria-pressed=true] { color: #fff; }
.chat .body { flex: 0 1 auto; border-top: 1px solid var(--divider); max-height: 34vh; min-height: 60px; overflow: auto; overscroll-behavior: contain; padding: 13px 14px; display: grid; align-content: start; gap: 7px; }
.me { justify-self: end; max-width: 86%; background: var(--um); color: #fff; border-radius: 13px 13px 4px 13px; padding: 7px 12px; white-space: pre-line; } .me small { display: block; opacity: .85; font-size: 12px; } .me a { color: inherit; }
.ai { justify-self: start; max-width: 90%; background: var(--soft); border-radius: 13px 13px 13px 4px; padding: 7px 12px; margin-bottom: 5px; } .ai.failed, .ai.noAnswer { background: #fbe9e7; } .ai.question { background: #fdf1dc; }
.listen { border: 1px dashed var(--border); border-radius: 10px; padding: 8px 11px; font-size: 13px; color: var(--quiet); } .listen code { font: 600 13px/1.6 ui-monospace, Menlo, Consolas, monospace; color: var(--text); }
.listen.connect { display: grid; gap: 7px; } .listen.connect code { background: var(--soft); color: var(--text); border-radius: 7px; padding: 7px 9px; user-select: all; } .connect .code { white-space: nowrap; color: var(--um); }
.connected { background: #e4f4ea; color: #14532d; border-radius: 10px; padding: 8px 11px; font-size: 13px; overflow-wrap: anywhere; } .chat > .connected { margin: 0 12px 10px; } .hello .connected { color: #14532d; } .hello .connected b, .hello .connect b { font-size: inherit; }
.chat > .error { margin: 0 12px 10px; }
.say { display: flex; gap: 8px; padding: 10px 12px; margin: 0; border-top: 1px solid var(--divider); } .say input { flex: 1; min-width: 0; font: inherit; font-size: 16px; color: inherit; background: transparent; border: 1px solid var(--border); border-radius: 9px; padding: 7px 11px; }
.prefs { border-top: 1px solid var(--divider); padding: 12px 14px; display: grid; gap: 11px; } .prefs .row { justify-content: space-between; }
.colours { display: flex; gap: 9px; } .colours button { all: unset; cursor: pointer; width: 22px; height: 22px; border-radius: 50%; background: var(--c); transition: scale 120ms; } .colours button:hover { scale: 1.12; } .colours button[aria-pressed=true] { outline: 2px solid var(--um); outline-offset: 2px; }
.choice { display: flex; background: var(--soft); border-radius: 8px; padding: 3px; } .choice button { all: unset; cursor: pointer; padding: 3px 10px; border-radius: 6px; } .choice button[aria-pressed=true] { background: var(--surface); box-shadow: 0 1px 4px rgb(0 0 0 / .16); font-weight: 600; }
.toggle { all: unset; cursor: pointer; width: 38px; height: 22px; border-radius: 11px; background: #8b8b92; position: relative; transition: background 140ms; } .toggle::after { content: ""; position: absolute; left: 3px; top: 3px; width: 16px; height: 16px; border-radius: 50%; background: #fff; transition: translate 140ms var(--ease); } .toggle[aria-checked=true] { background: var(--um); } .toggle[aria-checked=true]::after { translate: 16px; }
.bubble { all: unset; box-sizing: border-box; cursor: pointer; position: fixed; bottom: 16px; z-index: 3; height: 52px; border-radius: 26px; padding: 0 20px 0 9px; display: flex; align-items: center; gap: 9px; font-weight: 700; background: var(--surface); color: #1b264f; border: 1px solid var(--border); box-shadow: 0 8px 26px rgb(10 15 40 / .24); animation: up 220ms var(--ease) backwards; transition: background 160ms, color 160ms, scale 120ms; }
.bubble.left { left: 16px; } .bubble.right { right: 16px; } .bubble:hover { scale: 1.03; } .bubble.pointing { background: var(--um); color: #fff; } .bubble svg.umbrella { width: 34px; height: 34px; border-radius: 50%; }
.bubble i { position: absolute; top: -5px; right: -3px; min-width: 20px; height: 20px; border-radius: 10px; background: #1c7c46; color: #fff; font: 700 12px/20px system-ui; text-align: center; }
.notice { position: fixed; z-index: 5; left: 50%; top: 16px; translate: -50%; display: flex; gap: 12px; align-items: center; border-radius: 22px; padding: 9px 18px; white-space: nowrap; }

/* The welcome */
.hello { padding: 4px 16px 16px; display: grid; gap: 8px; } .hello b { font-size: 16px; line-height: 1.3; } .hello p { color: var(--quiet); } .hello .row { margin-top: 4px; }
.demo { position: relative; height: 112px; border-radius: 10px; background: #f7f4ef; overflow: hidden; margin-bottom: 4px; } .demo i { position: absolute; left: 24px; border-radius: 4px; background: #d9d5cc; }
.demo .line1 { top: 20px; width: 128px; height: 13px; } .demo .line2 { top: 42px; width: 176px; height: 8px; } .demo .button { top: 66px; width: 84px; height: 26px; border-radius: 7px; background: #3544b1; animation: demo-button 5s infinite; }
.demo .request { position: absolute; left: 126px; top: 64px; background: #fff; border-radius: 8px; padding: 5px 11px; font-size: 13px; font-weight: 600; box-shadow: 0 4px 14px rgb(10 15 40 / .18); animation: demo-request 5s infinite; }
.demo .mouse { position: absolute; left: 84px; top: 80px; width: 20px; height: 20px; fill: #1b264f; stroke: #fff; stroke-width: 1.5; animation: demo-mouse 5s var(--ease) infinite; }
@keyframes demo-mouse { 0% { translate: 130px -62px; } 22%, 100% { translate: 0 0; } }
@keyframes demo-request { 0%, 28% { opacity: 0; translate: -6px; } 34%, 88% { opacity: 1; translate: 0; } 96%, 100% { opacity: 0; } }
@keyframes demo-button { 0%, 20% { background: #3544b1; outline: 0 solid transparent; } 24%, 54% { background: #3544b1; outline: 2px solid #3544b1; outline-offset: 3px; } 60%, 92% { background: #c62828; outline: 0 solid transparent; } 100% { background: #3544b1; } }

.still *, .still *::before, .still *::after { animation: none !important; transition: none !important; }
@media (prefers-reduced-motion: reduce) { *, *::before, *::after { animation: none !important; transition: none !important; } }
`;
