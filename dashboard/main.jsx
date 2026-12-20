import { examples } from "./integrationExamples";
import React, { useEffect, useState } from "react";
import { createRoot } from "react-dom/client";
import { api, authenticate, current, revealKey, save } from "./session";

function Brand() {
  return (
    <div className="brand">
      <img
        className="brand-logo"
        src="/whatsapp-gateway-logo.svg"
        width="34"
        height="34"
        alt=""
      />
      WhatsApp Gateway
    </div>
  );
}
function Form({ onSubmit, children, label }) {
  const [busy, setBusy] = useState(false),
    [error, setError] = useState("");
  return (
    <form
      onSubmit={async (e) => {
        e.preventDefault();
        const form = e.currentTarget;
        setBusy(true);
        setError("");
        try {
          await onSubmit(Object.fromEntries(new FormData(form)), form);
        } catch (err) {
          setError(err.message);
        } finally {
          setBusy(false);
        }
      }}
    >
      {children}
      {error && <p role="alert">{error}</p>}
      <button disabled={busy}>{busy ? "Working…" : label}</button>
    </form>
  );
}
function Field({ title, ...props }) {
  return (
    <label>
      {title}
      <input required {...props} />
    </label>
  );
}
function SignIn() {
  const [register, setRegister] = useState(false);
  return (
    <main className="auth">
      <aside>
        <Brand />
        <div>
          <p className="eyebrow">Developer workspace</p>
          <h1>
            Your WhatsApp,
            <br />
            connected.
          </h1>
          <p>
            Pair your phone, create an API key and schedule messages from one
            workspace.
          </p>
        </div>
        <div className="illustration" aria-hidden="true">
          <i />
          <i />
          <i />
          <b>↗</b>
        </div>
      </aside>
      <section>
        <h2>{register ? "Create an account" : "Welcome back"}</h2>
        <p>
          {register
            ? "Set up your developer workspace."
            : "Sign in to your gateway workspace."}
        </p>
        <Form
          key={register}
          label={register ? "Create account" : "Sign in"}
          onSubmit={async (data) =>
            save(await authenticate(register ? "register" : "login", data))
          }
        >
          {register && (
            <Field
              title="Display name"
              name="displayName"
              autoComplete="name"
              maxLength={100}
            />
          )}
          <Field
            title="Email address"
            name="email"
            type="email"
            autoComplete="email"
          />
          <Field
            title={register ? "Password (12 characters minimum)" : "Password"}
            name="password"
            type="password"
            minLength={register ? 12 : 1}
            autoComplete={register ? "new-password" : "current-password"}
          />
          {register && (
            <Field
              title="Invite code (if required)"
              name="inviteCode"
              required={false}
            />
          )}
        </Form>
        <button className="link" onClick={() => setRegister(!register)}>
          {register
            ? "Already registered? Sign in"
            : "New here? Create an account"}
        </button>
        <p><a href="/developer-guide">Developer guide</a> · <a href="/test-key">Test an API key</a></p>
      </section>
    </main>
  );
}
function useLoad(load, deps) {
  const [data, setData] = useState(null),
    [error, setError] = useState(""),
    [revision, update] = useState(0);
  useEffect(() => {
    let live = true;
    setError("");
    load()
      .then((v) => {
        if (live) setData(v);
      })
      .catch((e) => {
        if (live) setError(e.message);
      });
    return () => {
      live = false;
    };
  }, [...deps, revision]);
  return [data, error, () => update((i) => i + 1)];
}
function CopyButton({ value, label }) {
  const [status, setStatus] = useState("");
  return <>
    <button type="button" onClick={async () => {
      try {
        await navigator.clipboard.writeText(value);
        setStatus("Copied");
      } catch {
        setStatus("Select the value and copy it manually.");
      }
    }}>{label}</button>
    {status && <small role="status">{status}</small>}
  </>;
}

function Keys({ devices }) {
  const [keys, error, reload] = useLoad(() => api("api-keys"), []);
  const legacy = keys?.filter(key => !key.instanceId) || [];
  return <>
    <h1>API keys</h1>
    <p>Each instance can have two active keys.</p>
    <div className="actions">
      <a href="/test-key" target="_blank" rel="noreferrer">Test a key in your browser</a>
      <a href="/developer-guide">Integration examples</a>
      <CopyButton value={window.location.origin + "/test-key"} label="Copy browser test URL" />
    </div>
    {error && <p role="alert">{error}</p>}
    {!devices.length && <p>Create an instance under Connections to generate a key.</p>}
    {devices.map(device =>
      <InstanceKeys key={device.id} device={device} keys={keys?.filter(key => key.instanceId === device.id)} reload={reload} />)}
    {legacy.length > 0 && <section>
      <h2>Legacy workspace keys</h2>
      <p>Save a copy of each new key when you create it.</p>
      {legacy.map(key => <KeyRow key={key.id} item={key} reload={reload} />)}
    </section>}
  </>;
}

function keyStatus(key) {
  if (key.revokedAt) return "Revoked";
  if (key.expiresAt && Date.parse(key.expiresAt) <= Date.now()) return "Expired";
  return "Active";
}

function KeyRow({ item, reload }) {
  const [secret, setSecret] = useState("");
  useEffect(() => {
    if (!secret) return;
    const timeout = setTimeout(() => setSecret(""), 30000);
    return () => clearTimeout(timeout);
  }, [secret]);
  const status = keyStatus(item);
  return <div className="key-row">
    <div className="row">
      <span><strong>{item.name}</strong><small>{item.keyPrefix}… · {status}</small></span>
      {status === "Active" && <div className="actions">
        {item.canReveal && (secret
          ? <button type="button" onClick={() => setSecret("")}>Hide key</button>
          : <Form label="Reveal key" onSubmit={async ({ password }, form) => {
            form.reset();
            const result = await revealKey(item.id, password);
            setSecret(result.plaintextKey);
          }}>
            <Field title="Current password" type="password" name="password" autoComplete="current-password" />
          </Form>)}
        <Form label="Revoke" onSubmit={async () => {
          await api("api-keys/" + item.id + "/revoke", {});
          setSecret("");
          reload();
        }} />
      </div>}
    </div>
    {status === "Active" && secret && <>
      <code>{secret}</code><CopyButton value={secret} label="Copy API key" />
    </>}
  </div>;
}

function InstanceKeys({ device, keys, reload }) {
  const [created, setCreated] = useState(null);
  const active = keys?.filter(key => keyStatus(key) === "Active").length;
  return <section>
    <h2>{device.name}</h2>
    <code>{device.id}</code>
    <CopyButton value={device.id} label="Copy instance ID" />
    {keys && (active < 2
      ? <Form label="Create key" onSubmit={async (data, form) => {
          setCreated(await api("api-keys", { ...data, instanceId: device.id }));
          form.reset();
          reload();
        }}><Field title="Key name" name="name" maxLength={100} /></Form>
      : <p>2 active keys. Revoke a key to make room for another.</p>)}
    {created && <div className="notice">
      <strong>{created.name}</strong>
      <code>{created.plaintextKey}</code>
      <div className="actions">
        <CopyButton value={created.plaintextKey} label="Copy API key" />
        <button type="button" onClick={() => setCreated(null)}>Hide key</button>
      </div>
    </div>}
    {keys?.map(key => <KeyRow key={key.id} item={key} reload={() => {
      if (created?.id === key.id) setCreated(null);
      reload();
    }} />)}
  </section>;
}

function ApiKeyTest() {
  const [result, setResult] = useState(null);
  return <main className="standalone">
    <Brand />
    <h1>Test an API key</h1>
    <p>This checks your key and returns its instance without sending a message.</p>
    <Form label="Test key" onSubmit={async (data, form) => {
      setResult(null);
      const key = data.key.trim();
      form.reset();
      const response = await fetch("/api/v1/key-test", {
        headers: { Authorization: "Bearer " + key },
        cache: "no-store",
      });
      const body = await response.json();
      if (!response.ok) throw new Error(body.error?.message || "The key check failed.");
      setResult(body.data);
    }}>
      <Field title="API key" name="key" type="password" autoComplete="off" />
    </Form>
    {result && <div role="status">
      <h2>Key is valid</h2><p>{result.name} · {result.instanceName || "Legacy workspace"}</p>
      {result.instanceId && <><code>{result.instanceId}</code><CopyButton value={result.instanceId} label="Copy instance ID" /></>}
    </div>}
    <a href="/">Dashboard</a> · <a href="/developer-guide">Integration examples</a>
  </main>;
}

function DeveloperGuide() {
  const [language, setLanguage] = useState("curl");
  const origin = window.location.origin;
  const samples = examples(origin);
  return <main className="standalone">
    <Brand />
    <h1>Connect your project</h1>
    <ol>
      <li>Create an instance in Connections and pair WhatsApp using Linked devices.</li>
      <li>Open API keys, create a key under that instance, and copy the key and instance ID.</li>
      <li>Set <code className="inline-code">GATEWAY_URL</code>, <code className="inline-code">GATEWAY_INSTANCE_ID</code> and <code className="inline-code">GATEWAY_KEY</code> in your backend environment.</li>
      <li>Replace the recipient with your test number in international format using digits only.</li>
    </ol>
    <code>{origin}</code><CopyButton value={origin} label="Copy gateway URL" />
    <h2>Send a text message</h2>
    <label>Language<select value={language} onChange={event => setLanguage(event.target.value)}>
      {Object.keys(samples).map(name => <option key={name}>{name}</option>)}
    </select></label>
    <pre><code>{samples[language]}</code></pre>
    <CopyButton key={language} value={samples[language]} label="Copy example" />
    <h2>Schedule and check delivery</h2>
    <p>Add <code className="inline-code">scheduledAt</code> in ISO 8601 format with an offset to schedule a send. Save the returned <code className="inline-code">messageId</code> and retrieve it with the same Bearer header.</p>
    <code>{"GET /api/v1/instances/{instanceId}/messages/{messageId}"}</code>
    <p>Use the instance ID from the send request and read <code className="inline-code">data.status</code> in the response.</p>
    <h2>Which credential should I use?</h2>
    <p>An instance key can send, list and check messages only for its own instance. It also works with <code className="inline-code">GET /api/v1/key-test</code>.</p>
    <p>Use a full account key or dashboard access token (JWT) for other workspace routes. Sign in to create an instance key or reveal a stored key with your current password. Admin routes require an admin JWT.</p>
    <p>Keep your key on your backend. Use the browser tester to check credentials without sending a message.</p>
    <a href="/">Dashboard</a> · <a href="/test-key">Test an API key</a>
  </main>;
}
function Device({ device }) {
  const base = "instances/" + device.id;
  const [status, setStatus] = useState(device.status),
    [qr, setQr] = useState(null),
    [error, setError] = useState(""),
    [tick, refresh] = useState(0);
  useEffect(() => {
    let active = true,
      timer;
    async function poll() {
      try {
        const state = await api(base + "/status");
        if (!active) return;
        setStatus(state.status);
        setError("");
        if (["Connecting", "QrRequired"].includes(state.status)) {
          try {
            const code = await api(base + "/qr");
            if (active) setQr(code);
          } catch (e) {
            if (active) setQr(null);
            if (e.status !== 409) throw e;
          }
        } else setQr(null);
      } catch (e) {
        if (active) setError(e.message);
      } finally {
        if (active) timer = setTimeout(poll, 4000);
      }
    }
    poll();
    return () => {
      active = false;
      clearTimeout(timer);
    };
  }, [base, tick]);
  return (
    <section>
      <div className="row">
        <h2>{device.name}</h2>
        <span className="pill">{status}</span>
      </div>
      <small>Instance ID</small>
      <code>{device.id}</code>
      <CopyButton value={device.id} label="Copy instance ID" />
      {qr?.qrImage && (
        <>
          <img
            width="224"
            height="224"
            src={qr.qrImage}
            alt="WhatsApp pairing QR code"
          />
          <p>Open Linked devices in WhatsApp and scan this code.</p>
        </>
      )}
      {error && <p role="alert">{error}</p>}
      <Form
        label={status === "Connected" ? "Disconnect" : "Connect WhatsApp"}
        onSubmit={async () => {
          await api(
            base + (status === "Connected" ? "/logout" : "/connect"),
            {},
          );
          refresh((i) => i + 1);
        }}
      />
    </section>
  );
}
function Connections({ devices, reload }) {
  return (
    <>
      <h1>Connections</h1>
      <section>
        <h2>WhatsApp instances</h2>
        <Form
          label="Create instance"
          onSubmit={async (d, f) => {
            await api("instances", d);
            f.reset();
            reload();
          }}
        >
          <Field
            title="Instance name"
            name="name"
            placeholder="development"
            pattern="[a-zA-Z0-9_\-]+"
            maxLength={100}
          />
        </Form>
      </section>
      {devices.map((d) => (
        <Device key={d.id} device={d} />
      ))}
    </>
  );
}
function Composer({ id }) {
  const [when, setWhen] = useState(false),
    [notice, setNotice] = useState(null);
  const base = "instances/" + id + "/messages";
  const [messages, error, reload] = useLoad(() => api(base), [base]);
  useEffect(() => {
    const t = setInterval(reload, 10000);
    return () => clearInterval(t);
  }, [id]);
  return (
    <>
      <section>
        <h2>Compose message</h2>
        <Form
          label={when ? "Schedule message" : "Send message"}
          onSubmit={async (d, f) => {
            const body = { to: d.to, text: d.text };
            if (when) body.scheduledAt = new Date(d.time).toISOString();
            const response = await api(base + "/text", body);
            setNotice(response);
            f.reset();
            setWhen(false);
            reload();
          }}
        >
          <Field
            name="to"
            title="Recipient with country code"
            placeholder="923001234567"
            pattern="[0-9]{8,15}"
          />
          <label>
            Message
            <textarea required name="text" maxLength={4096} rows="3" />
          </label>
          <label className="inline">
            <input
              type="checkbox"
              checked={when}
              onChange={(e) => setWhen(e.target.checked)}
            />{" "}
            Schedule for later
          </label>
          {when && (
            <Field
              name="time"
              type="datetime-local"
              title={
                "Delivery time · " +
                Intl.DateTimeFormat().resolvedOptions().timeZone
              }
            />
          )}
        </Form>
        {notice && <>
          <p role="status">Message status · {notice.status}</p>
          <CopyButton value={notice.messageId} label="Copy message ID" />
        </>}
      </section>
      <section>
        <div className="row">
          <h2>Recent messages</h2>
          <button className="link" onClick={reload}>
            Refresh
          </button>
        </div>
        {error && <p role="alert">{error}</p>}
        {messages?.length === 0 && <p>Your messages will appear here.</p>}
        {messages?.map((m) => (
          <div className="row" key={m.id}>
            <span>
              <strong>{m.remoteJid}</strong>
              <small>{m.body || m.messageType}</small>
              {m.errorMessage && <small>{m.errorMessage}</small>}
            </span>
            <span>
              {m.status}
              <small>
                {new Date(m.nextAttemptAt || m.createdAt).toLocaleString()}
              </small>
            </span>
          </div>
        ))}
      </section>
    </>
  );
}
function Admin() {
  const [users, error, reload] = useLoad(() => api("admin/users"), []);
  return (
    <>
      <h1>Admin overview</h1>
      {error && <p role="alert">{error}</p>}
      {users && (
        <>
          <div className="metrics">
            {[
              ["Accounts", users.length],
              ["Instances", users.reduce((s, u) => s + u.instances, 0)],
              ["Queued messages", users.reduce((s, u) => s + u.queued, 0)],
            ].map(([k, v]) => (
              <section key={k}>
                <small>{k}</small>
                <h2>{v}</h2>
              </section>
            ))}
          </div>
          <section>
            <div className="row">
              <h2>Accounts</h2>
              <button className="link" onClick={reload}>
                Refresh
              </button>
            </div>
            {users.map((u) => (
              <div className="row" key={u.id}>
                <span>
                  <strong>{u.displayName}</strong>
                  <small>{u.email}</small>
                </span>
                <span>{u.isAdmin ? "Admin" : "Developer"}</span>
              </div>
            ))}
          </section>
        </>
      )}
    </>
  );
}
function Workspace({ user }) {
  const [page, setPage] = useState(
      user.isAdmin ? "Admin overview" : "Connections",
    ),
    [selected, select] = useState("");
  const [devices, error, reload] = useLoad(() => api("instances"), []);
  const id = selected || devices?.[0]?.id;
  return (
    <div className="layout">
      <nav>
        <Brand />
        {[
          ...(user.isAdmin ? ["Admin overview"] : []),
          "Connections",
          "Messages",
          "API keys",
          "Developer guide",
        ].map((p) => (
          <button
            className={p === page ? "selected" : ""}
            key={p}
            onClick={() => setPage(p)}
          >
            {p}
          </button>
        ))}
        <footer>
          <strong>{user.displayName}</strong>
          <small>{user.email}</small>
          <button
            className="link"
            onClick={async () => {
              try {
                await api("auth/logout", {
                  refreshToken: current().refreshToken,
                });
              } finally {
                save(null);
              }
            }}
          >
            Sign out
          </button>
        </footer>
      </nav>
      <main>
        <p className="eyebrow">
          {user.isAdmin ? "Administration" : "Developer workspace"}
        </p>
        {error && <p role="alert">{error}</p>}
        {page === "Admin overview" ? (
          <Admin />
        ) : page === "API keys" ? (
          <Keys devices={devices || []} />
        ) : page === "Developer guide" ? (
          <DeveloperGuide />
        ) : page === "Connections" ? (
          <Connections devices={devices || []} reload={reload} />
        ) : (
          <>
            <h1>Messages</h1>
            {id ? (
              <>
                <label>
                  Sending instance
                  <select value={id} onChange={(e) => select(e.target.value)}>
                    {devices.map((d) => (
                      <option key={d.id} value={d.id}>
                        {d.name}
                      </option>
                    ))}
                  </select>
                </label>
                <Composer key={id} id={id} />
              </>
            ) : (
              <section>
                <p>Create an instance to start messaging.</p>
                <button onClick={() => setPage("Connections")}>
                  Open connections
                </button>
              </section>
            )}
          </>
        )}
      </main>
    </div>
  );
}
function App() {
  const [session, setSession] = useState(current);
  useEffect(() => {
    const update = () => setSession(current());
    window.addEventListener("gateway-session", update);
    return () => window.removeEventListener("gateway-session", update);
  }, []);
  if (window.location.pathname.replace(/\/$/, "") === "/test-key") return <ApiKeyTest />;
  if (window.location.pathname.replace(/\/$/, "") === "/developer-guide") return <DeveloperGuide />;
  return session ? (
    <Workspace key={session.user.id} user={session.user} />
  ) : (
    <SignIn />
  );
}
createRoot(document.getElementById("root")).render(<App />);
