# aiflow-server

Server for aiflow nodes: ASP.NET Core (.NET 10) minimal API with SQLite storage.
This is the skeleton (S1): settings, database schema, `GET /healthz`, Docker image and CI.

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
| `Oidc__Authority` | none | OIDC issuer URL (bound only, not used yet). |
| `Oidc__ClientId` | none | OIDC client id (bound only). |
| `Oidc__ClientSecretFile` | none | Path to a file with the client secret, never the secret itself (bound only). |
| `Oidc__AllowedGroups` | `aiflow` | Comma-separated groups allowed to sign in (bound only). |
| `ASPNETCORE_URLS` | `http://+:8080` (image) | Listen address. |

On start the app creates the data folder and applies all pending EF Core migrations. If a migration fails, the process exits.

Persist `/data`: it holds the database and the DataProtection keys (`/data/keys`). The container runs as the non-root user `app` (UID 1654).

### docker compose

```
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

Users in the group listed in `Oidc__AllowedGroups` (default `aiflow`) will be allowed in. The sign-in itself comes in a later task.

> **Warning:** do not put Authelia forward-auth (`auth_request`) on the aiflow host. The server authenticates users through OIDC and nodes through their own tokens; a forward-auth gate in front would block the node requests.
