import { UmbModalToken } from "@umbraco-cms/backoffice/modal";

/**
 * The Sessions tab's sidebars, apart from `umbrella-modals.js` so released modules keep their exact export surface.
 * Data `{ sessionId, changeId, name }`; read-only.
 */
export const UMBRELLA_SESSION_COMPARE_MODAL = new UmbModalToken("Umbrella.Modal.SessionCompare", {
  modal: { type: "sidebar", size: "medium" },
});
