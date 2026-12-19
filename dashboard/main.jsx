import React, { useEffect, useState } from "react";
import { createRoot } from "react-dom/client";
import { api, authenticate, current, save } from "./session";

function Brand() {
  return (
    <div className="brand">
      <span className="mark" aria-hidden="true">
        ↗
      </span>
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
function Keys() {
  const [keys, error, reload] = useLoad(() => api("api-keys"), []),
    [secret, setSecret] = useState("");
  return (
    <>
      <h1>API keys</h1>
      <section>
        <h2>Create a key</h2>
        <Form
          label="Create key"
          onSubmit={async (data, f) => {
            const key = await api("api-keys", data);
            setSecret(key.plaintextKey);
            f.reset();
            reload();
          }}
        >
          <Field title="Key name" name="name" placeholder="My test project" />
        </Form>
        {secret && (
          <div className="notice">
            <strong>Copy your key now</strong>
            <code>{secret}</code>
            <button onClick={() => setSecret("")}>Dismiss</button>
          </div>
        )}
      </section>
      <section>
        <h2>Try your API key</h2>
        <p>Set GATEWAY_KEY in your terminal, then list the instances your project can use.</p>
        <code>{`curl -H "Authorization: Bearer $GATEWAY_KEY" "${window.location.origin}/api/v1/instances"`}</code>
      </section>
      <section>
        <h2>Project keys</h2>
        {error && <p role="alert">{error}</p>}
        {keys?.length === 0 && <p>No keys created yet.</p>}
        {keys?.map((k) => (
          <div className="row" key={k.id}>
            <span>
              <strong>{k.name}</strong>
              <small>{k.keyPrefix}…</small>
            </span>
            {k.revokedAt ? (
              "Revoked"
            ) : (
              <Form
                label="Revoke"
                onSubmit={async () => {
                  await api("api-keys/" + k.id + "/revoke", {});
                  reload();
                }}
              />
            )}
          </div>
        ))}
      </section>
    </>
  );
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
        <h2>Add a WhatsApp instance</h2>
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
    [notice, setNotice] = useState("");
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
            setNotice("Message status · " + response.status);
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
        {notice && <p role="status">{notice}</p>}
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
          <Keys />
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
  return session ? (
    <Workspace key={session.user.id} user={session.user} />
  ) : (
    <SignIn />
  );
}
createRoot(document.getElementById("root")).render(<App />);
