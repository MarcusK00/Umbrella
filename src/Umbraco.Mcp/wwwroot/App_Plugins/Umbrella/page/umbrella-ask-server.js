/**
 * The chat's calls to the add-on, as the signed-in person. Umbraco keeps the person's token in a cookie that no script can
 * read, and takes it from there when a request says "[redacted]" instead, as the backoffice does.
 */

/** From this file's address, so it holds for a site that lives in a folder too. */
const MANAGEMENT = new URL("../../../umbraco/management/api/v1/", import.meta.url);
const API = new URL("mcp/", MANAGEMENT);
const HIDDEN = "[redacted]";

/** `status` is 0 when the site could not be reached. */
export class ServerError extends Error {
  constructor(message, status) {
    super(message);
    this.status = status;
  }
}

const send = (method, path, body) => fetch(new URL(path, API), {
  method,
  credentials: "same-origin",
  headers: { Authorization: `Bearer ${HIDDEN}`, ...(body ? { "Content-Type": "application/json" } : {}) },
  body: body ? JSON.stringify(body) : undefined,
  signal: AbortSignal.timeout(30_000),
});

let renewing = null;

/**
 * The token lasts a quarter of the time somebody stays signed in, and only the backoffice renews it. Without an open
 * backoffice the chat does, under the lock the backoffice uses, so two tabs don't renew at once. Gives whether it worked.
 */
function renew() {
  const ask = async () => (await fetch(new URL("security/back-office/token", MANAGEMENT), {
    method: "POST",
    credentials: "same-origin",
    body: new URLSearchParams({ grant_type: "refresh_token", client_id: "umbraco-back-office", refresh_token: HIDDEN }),
    signal: AbortSignal.timeout(30_000),
  })).ok;
  // Browsers only have locks on a secure page.
  renewing ??= (navigator.locks ? navigator.locks.request("umb:token-refresh", ask) : ask()).finally(() => { renewing = null; });
  return renewing;
}

/** Gives the parsed answer, or null when there is none. Throws a `ServerError` with a sentence for the person. */
export async function call(method, path, body) {
  let response;
  try {
    response = await send(method, path, body);
    if (response.status === 401 && await renew()) response = await send(method, path, body);
  } catch {
    throw new ServerError("The site can't be reached right now.", 0);
  }
  if (response.ok) {
    const text = await response.text();
    return text ? JSON.parse(text) : null;
  }
  if (response.status === 401) throw new ServerError("You're signed out of Umbraco.", 401);
  if (response.status === 403) throw new ServerError("You don't have access to this page in Umbraco.", 403);
  const problem = await response.json().catch(() => null);
  throw new ServerError(problem?.detail ?? problem?.title ?? `Something went wrong (HTTP ${response.status}).`, response.status);
}
