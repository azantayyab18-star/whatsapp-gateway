const sessionKey = "gateway.session";

function readSession() {
  try {
    const saved = JSON.parse(window.sessionStorage.getItem(sessionKey));
    return typeof saved?.accessToken === "string" &&
      typeof saved?.refreshToken === "string" &&
      typeof saved?.user?.id === "string"
      ? saved
      : null;
  } catch {
    return null;
  }
}

let session = readSession();
let refreshing;
export function current() {
  return session;
}
export function save(value) {
  session = value;
  try {
    if (value) window.sessionStorage.setItem(sessionKey, JSON.stringify(value));
    else window.sessionStorage.removeItem(sessionKey);
  } catch {
    // Keep the current session in memory when the browser blocks storage.
  }
  window.dispatchEvent(new Event("gateway-session"));
}

async function request(path, body, token) {
  const response = await fetch("/api/v1/" + path, {
    method: body === undefined ? "GET" : "POST",
    headers: {
      ...(token && { Authorization: "Bearer " + token }),
      ...(body !== undefined && { "Content-Type": "application/json" }),
    },
    body: body === undefined ? undefined : JSON.stringify(body),
    cache: "no-store",
  });
  const json = await response.json().catch(() => ({}));
  if (!response.ok)
    throw Object.assign(
      new Error(
        json.error?.message ||
          json.title ||
          "Request failed (" + response.status + ")",
      ),
      { status: response.status },
    );
  return json.data;
}

export const authenticate = (path, body) => request("auth/" + path, body);
export function revealKey(id, password) {
  return api("api-keys/" + id + "/reveal", { password });
}

export async function api(path, body) {
  const original = session;
  try {
    return await request(path, body, original?.accessToken);
  } catch (error) {
    if (error.status !== 401 || !original || !session) throw error;
    if (session === original) {
      refreshing ??= authenticate("refresh", {
        refreshToken: original.refreshToken,
      })
        .then((next) => {
          if (session === original) save(next);
        })
        .catch((e) => {
          if (session === original && e.status === 401) save(null);
          throw e;
        })
        .finally(() => {
          refreshing = null;
        });
      await refreshing;
    }
    if (session?.user.id !== original.user.id) throw error;
    return request(path, body, session.accessToken);
  }
}
