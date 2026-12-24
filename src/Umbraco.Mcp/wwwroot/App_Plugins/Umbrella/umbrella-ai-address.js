/** Where a page of the site opens with the Umbrella AI chat. No imports, so plain `node` can load and check it. */

/** What the chat (`page/umbrella-chat.js`) looks for in the address. */
const HASH = "umbrella-ai";

const NOT_PUBLISHED = "Publish this page once, then open it in Umbrella AI.";
const OTHER_DOMAIN = "This page is on another domain. Sign in to Umbraco on that domain to use Umbrella AI there.";

function parse(url, origin) {
  try {
    return new URL(url, origin);
  } catch {
    return null;
  }
}

/**
 * `{ href }` of the page, or `{ problem }` to show. `urlInfos` is `[{ culture, url }]` from Umbraco's
 * `GET document/urls`, `culture` the language wanted, or null. A language without an address is a problem, not a reason to
 * open another one. An address on this domain goes first, as the person is only signed in here.
 */
export function pageAddress(urlInfos, culture, origin) {
  const ofCulture = culture ? urlInfos.filter((u) => u.culture === culture) : [];
  const ofAll = urlInfos.filter((u) => !u.culture);
  const wanted = [ofCulture, ofAll, urlInfos].find((infos) => infos.length) ?? [];
  const urls = wanted.filter((u) => u.url).map((u) => parse(u.url, origin));
  if (!urls.length) return { problem: NOT_PUBLISHED };
  const here = urls.find((url) => url?.origin === origin);
  if (!here) return { problem: OTHER_DOMAIN };
  here.hash = HASH;
  return { href: here.href };
}
