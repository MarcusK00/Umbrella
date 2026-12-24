/**
 * The Umbrella AI chat, on a page of the site. The add-on adds this script for a signed-in backoffice user who may use it, and
 * for nobody else, never on a live site (`UmbrellaAiPageStartupFilter`). A page in a frame has none.
 */
import { Chat } from "./umbrella-chat.js";

if (window === window.top && !document.querySelector("umbrella-chat")) new Chat().start();
