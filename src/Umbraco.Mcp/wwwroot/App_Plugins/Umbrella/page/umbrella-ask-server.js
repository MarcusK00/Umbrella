/** The chat's calls to the add-on, as the signed-in person, by Umbraco's own sign-in cookie. */

/** From this file's address, so it holds for a site that lives in a folder too. */
const API = new URL("../../../umbraco/management/api/v1/mcp/", import.meta.url);

/** `status` is 0 when the site could not be reached. */
export class ServerError extends Error {
  constructor(message, status) {
    super(message);
    this.status = status;
  }
}

/** Gives the parsed answer, or null when there is none. Throws a `ServerError` with a sentence for the person. */
export async function call(method, path, body) {
  let response;
  try {
    response = await fetch(new URL(path, API), {
      method,
      credentials: "same-origin",
      headers: body ? { "Content-Type": "application/json" } : {},
      body: body ? JSON.stringify(body) : undefined,
      signal: AbortSignal.timeout(30_000),
    });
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
