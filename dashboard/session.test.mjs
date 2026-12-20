import test from "node:test";
import assert from "node:assert/strict";

test("reveal posts the password once and never persists the result", async (t) => {
  const session = { accessToken: "jwt", refreshToken: "refresh", user: { id: "owner" } };
  const writes = [];
  globalThis.window = {
    sessionStorage: {
      getItem: () => JSON.stringify(session),
      setItem: (...args) => writes.push(args),
    },
    dispatchEvent() {},
  };
  const { revealKey, current } = await import("./session.js");
  const fetch = t.mock.method(globalThis, "fetch", async (url, options) => {
    assert.equal(url, "/api/v1/api-keys/id/reveal");
    assert.equal(options.method, "POST");
    assert.equal(options.headers.Authorization, "Bearer jwt");
    assert.equal(options.cache, "no-store");
    const { password } = JSON.parse(options.body);
    if (password === "wrong")
      return Response.json({ error: { message: "Denied" } }, { status: 403 });
    assert.equal(password, "current");
    return Response.json({ data: { plaintextKey: "example" } });
  });
  await assert.rejects(revealKey("id", "wrong"), /Denied/);
  assert.equal((await revealKey("id", "current")).plaintextKey, "example");
  assert.equal(fetch.mock.callCount(), 2);
  assert.deepEqual(writes, []);
  assert.deepEqual(current(), session);
  delete globalThis.window;
});
