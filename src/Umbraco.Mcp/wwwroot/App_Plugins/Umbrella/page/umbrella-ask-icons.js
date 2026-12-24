import { html } from "./lit-html.js";

const PATHS = {
  hand: "M5 3l6 17 2.5-6.500L20 11z",
  pin: "M12 21s-7-6.200-7-11a7 7 0 0 1 14 0c0 4.800-7 11-7 11zM12 7.500v5M9.500 10h5",
  down: "M6 9l6 6 6-6",
  toLeft: "M20 12H9M13 7l-5 5 5 5M4 5v14",
  toRight: "M4 12h11M11 7l5 5-5 5M20 5v14",
  picture: "M4 5h16v14H4zM4 16l5-5 4 4 3-3 4 4",
  send: "M5 12h14M13 6l6 6-6 6",
};

export const icon = (name) => html`<svg viewBox="0 0 24 24" aria-hidden="true"><path d=${PATHS[name]}></path></svg>`;

/** The same as `docs/images/umbrella-icon.png`. */
export const umbrella = html`
  <svg class="umbrella" viewBox="38 30 180 194" aria-hidden="true">
    <path class="b" d="M206 120L169 121C173 117 177 112 176 106"></path>
    <path class="a" d="M82 121L51 123C52 80 84 46 126 46C151 53 168 78 177 106C164 84 150 69 130 66C111 66 95 78 88 97"></path>
    <path class="a f" d="M112 56L126 46C151 53 168 78 177 106C164 84 150 69 130 66C120 66 112 69 105 74Z"></path>
    <path class="b" d="M129 46C172 47 205 80 206 120"></path>
    <path class="a" d="M142 139C136 150 131 160 131 178C131 200 122 210 112 210C104 210 100 206 101 200"></path>
  </svg>`;
