import { pageAddress } from "./umbrella-ai-address.js";
import { managementRequest } from "./umbrella-management-api.js";

/**
 * Opens a page of the site in a new tab, with the chat ready to edit. `find` gives `{ auth, documentKey, culture }`; it is
 * called after the tab is there, as browsers block a tab that is opened later than the click. Gives null, or the problem to
 * show, and then no tab stays behind.
 */
export async function openInChat(find) {
  const tab = window.open("", "_blank");
  if (!tab) return "Your browser blocked the new tab.";
  let problem;
  try {
    const { auth, documentKey, culture } = await find();
    const answer = await managementRequest(auth, "GET", `document/urls?id=${encodeURIComponent(documentKey)}`);
    const address = pageAddress(answer?.[0]?.urlInfos ?? [], culture, location.origin);
    if (address.href) {
      tab.location.replace(address.href);
      return null;
    }
    problem = address.problem;
  } catch (error) {
    problem = error.message;
  }
  tab.close();
  return problem;
}
