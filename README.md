# aiflow-server

Server for aiflow nodes: ASP.NET Core (.NET 10) minimal API with SQLite storage.
Done so far: settings, database schema, `GET /healthz`, Docker image and CI (S1); user sign-in through OIDC,
group policy, antiforgery and the audit log (S2); node authentication (S3).

## Node protocol v1

The contract lives in the plugin repository (`plugins/aiflow/protocol/` of `claude-plugins`) and is vendored
into [`vendor/aiflow-plugin/`](vendor/aiflow-plugin) from a plugin tag; `VERSION` records the tag and commit:

```
scripts/fetch-plugin.sh v0.2.196
```

Commit the result. Tests validate every vendored example and every server response against the schemas.

Every node request carries `X-Aiflow-Protocol: 1`; without it, or with another version, the server answers
`426 {"error":"unsupported_protocol","supported":[1]}`. Errors are `{"error","message"}`.

| Endpoint | Auth | Answers |
| --- | --- | --- |
| `POST /node/v1/challenge` `{"node_id"}` | none | `200 {"challenge","expires_at"}`: 32 random bytes, valid 60 s, one use, only for this `node_id` |
| `POST /node/v1/enroll` `{"public_key","name","plugin_version","challenge","signature"}` | signature, `purpose=enroll` | `202 {"node_id","status":"pending"}` (also for a repeat), `409 {"status":"approved"}`, `403 {"status":"revoked"}`, `429 too_many_pending` (20 pending) |
| `POST /node/v1/token` `{"node_id","challenge","signature"}` | signature, `purpose=token` | `200 {"token","expires_at"}` (1 hour), `403 {"status":"pending"\|"revoked"}`, `401 unknown_node` |
| `GET /node/v1/ping` | `Authorization: Bearer <token>` | `204`: lets a node check its token |

- The key is ECDSA P-256 (SPKI PEM). `node_id` is base64url (no padding) of SHA-256 over the SPKI DER.
- The signature is `openssl dgst -sha256 -sign` (DER, base64url) over
  `aiflow-node-v1\n<purpose>\n<Aiflow:PublicOrigin>\n<node_id>\n<challenge>` (no trailing newline).
  Without `Aiflow__PublicOrigin` the three endpoints answer `503 not_configured`.
- All other `/node/v1/*` endpoints use the `NodeBearer` scheme only: cookies are ignored; an unknown,
  expired or revoked token gets `401 {"error":"invalid_token"}` with `WWW-Authenticate: Bearer`.
  The server stores only SHA-256 of tokens; revoking a node deletes all its tokens at once.
- Rate limits (fixed window of one minute, `429 rate_limited` with `Retry-After`): per client IP —
  challenge 30, enroll 10, token 20; per `node_id` — challenge 6, enroll 3, token 6. Bodies are capped at 16 KB.
- A background service deletes expired tokens and pending requests older than 24 hours every 5 minutes.
- Audit actions: `node.enroll`, `node.enroll_expired`, `node.approve`, `node.revoke`, `node.auth_failed`,
  `node.rate_limited` (once per limit and window).

## Build and test

```
dotnet build -warnaserror
dotnet format --verify-no-changes
dotnet test
```

## Deployment

### Settings (environment variables)

| Variable | Default | Meaning |
| --- | --- | --- |
| `Aiflow__PublicOrigin` | none | Public origin, `https://host` without path and trailing `/`. Validated at start when set. |
| `Aiflow__KnownProxies` | empty | Comma-separated IPs or CIDRs of reverse proxies whose `X-Forwarded-For` / `X-Forwarded-Proto` are trusted. Empty: only loopback is trusted. An invalid entry stops the start. |
| `Aiflow__DataDir` | `/data` in the image, `./data` otherwise | Folder with the SQLite file `aiflow.db` and the DataProtection keys in `keys/`. |
| `ConnectionStrings__Aiflow` | `Data Source=<DataDir>/aiflow.db` | Overrides the database connection string. |
| `Oidc__Authority` | none, **required** | OIDC issuer URL (Authelia), absolute `https://` URI. |
| `Oidc__ClientId` | none, **required** | OIDC client id. |
| `Oidc__ClientSecretFile` | none, **required** | Path to a readable file with the client secret, never the secret itself. Read once at start, surrounding whitespace trimmed. |
| `Oidc__AllowedGroups` | `aiflow` | Comma-separated groups; a user needs at least one of them. Compared case-sensitively. |
| `Oidc__GroupsClaim` | `groups` | Claim with the user's groups (ID token or userinfo). |
| `ASPNETCORE_URLS` | `http://+:8080` (image) | Listen address. |

On start the app creates the data folder and applies all pending EF Core migrations. If a migration fails, the process exits.
The app also refuses to start when an OIDC setting marked required is missing or the secret file cannot be read.

Persist `/data`: it holds the database and the DataProtection keys (`/data/keys`). The container runs as the non-root user `app` (UID 1654).

### docker compose

```
printf '%s' '<client secret>' > oidc_client_secret.txt   # readable by UID 1654 in the container; do not commit it
docker compose up --build -d
curl http://127.0.0.1:8080/healthz
```

See [`docker-compose.yml`](docker-compose.yml). It publishes the port on `127.0.0.1` only: put a reverse proxy in front. `AIFLOW_PORT` changes the host port.
The image has no shell and no curl, so the compose file has no `healthcheck`; use `/healthz` from the proxy or a monitor.

### nginx

```nginx
server {
    listen 443 ssl;
    server_name aiflow.example.com;

    # ssl_certificate ...; ssl_certificate_key ...;

    client_max_body_size 11m;

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $remote_addr;
        proxy_set_header X-Forwarded-Proto $scheme;
    }
}
```

Set `Aiflow__KnownProxies` to the address nginx connects from (for nginx on the host and a published port, the Docker bridge gateway, for example `172.16.0.0/12`). Headers from other addresses are ignored.

### Authelia OIDC client

Add a client to the Authelia configuration (`identity_providers.oidc.clients`):

```yaml
- client_id: aiflow
  client_name: aiflow
  client_secret: '$pbkdf2-sha512$...'   # hash of the secret stored in Oidc__ClientSecretFile
  public: false
  authorization_policy: two_factor
  redirect_uris:
    - https://aiflow.example.com/signin-oidc
  scopes: [openid, profile, email, groups]
```

Users in a group listed in `Oidc__AllowedGroups` (default `aiflow`) are allowed in.

The cookies are `Secure`: sign-in works only over HTTPS (behind nginx with `X-Forwarded-Proto: https` from a known proxy),
not on a plain `http://` local run.

## Sign-in and the user API

- Sign-in: OIDC authorization code with PKCE (`S256`), callback `/signin-oidc`. Claims come from the ID token and the
  userinfo endpoint; tokens are not stored. The session is the cookie `__Host-aiflow` (`HttpOnly`, `Secure`,
  `SameSite=Lax`), 12 hours with sliding renewal. Group membership is read at sign-in only: a user removed from the
  group in Authelia keeps access until the session ends.
- Access: policy `user` — signed in and at least one group from `Oidc__AllowedGroups`. On `/api/*` without a session:
  `401 {"error":"unauthorized"}` (no redirect); without an allowed group: `403 {"error":"forbidden"}`. Pages without a
  session redirect to Authelia; without a group they answer `403`.
- Path split: `/node/v1/*` never reads the user cookie; `/api/*` and pages accept only the cookie session.
  `/healthz` is anonymous.
- Antiforgery: every `/api/*` request other than `GET`, `HEAD`, `OPTIONS` needs the header `X-Aiflow-Token` with the
  token from `GET /api/session` (bound to the user and to the cookie `__Host-aiflow-af`); otherwise
  `400 {"error":"antiforgery"}`.

| Endpoint | Answer |
| --- | --- |
| `GET /api/session` | `{"user": "<preferred_username>", "name": "<name or null>", "token": "<antiforgery token>"}`. The panel calls it at load and sends `token` as `X-Aiflow-Token` on every `POST`. |
| `POST /api/logout` | `200 {}`; ends the session. |
| `GET /api/audit?before=<id>&limit=<n>` | `{"entries": [{"id", "at", "actor", "ip", "action", "details"}], "next": <id or null>}`. Newest first; `before` is an exclusive entry-id cursor; `limit` defaults to 50 and is clamped to 1..200; pass `next` as `before` for the next page. Invalid values: `400`. |

Errors of the user API: `{"error": "<code>", "message": "<text>"}`.

The audit log records `login` (details `{"allowed": true|false}`, also for users without a group) and `logout`;
the actor is `preferred_username` (or `sub`), the IP is the client address after the forwarded headers.

> **Warning:** do not put Authelia forward-auth (`auth_request`) on the aiflow host. The server authenticates users through OIDC and nodes through their own tokens; a forward-auth gate in front would block the node requests.
