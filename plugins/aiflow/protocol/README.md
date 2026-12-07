# aiflow node ↔ server protocol v1

The contract between an aiflow node (the plugin) and aiflow-server. The server pins a release tag
and downloads this folder from `https://codeload.github.com/tabacat/claude-plugins/tar.gz/v<version>`
to test its parsing, responses and signature check.

Only the enroll, challenge and token messages are defined. `state` and `commands` come later.

## Files

- `<message>.<kind>.json` — JSON Schema (draft 2020-12) of one message. `kind` is `request`,
  `response` or the HTTP status of a non-200 shape (`node-status.403.json`).
- `examples/<schema name>.example.json` (or `.example-<case>.json`) — valid examples of each schema.
- `examples/signature/` — a P-256 test vector: `public.pem` and `vector.json`. No private key is kept.
- Schemas use only the keywords `type, properties, required, additionalProperties, const, enum,
  pattern, minLength, maxLength, format, items, minItems, contains, title, description, $schema, $id`.
  All objects have `additionalProperties: false`: the schema describes v1 exactly. Clients ignore
  unknown fields in responses; a new field in v1 comes with a schema update.

## Rules

- Paths are under `/node/v1/`. Bodies are JSON, UTF-8. Every request has the header
  `X-Aiflow-Protocol: 1`; otherwise the server answers 426 (`unsupported-protocol.426.json`).
- Key: ECDSA P-256 (`openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256`); the public part
  is SPKI PEM. `node_id` = base64url without `=` of SHA-256 of the SPKI DER (43 chars, not hex).
- `challenge`, `token`: base64url without `=` of 32 bytes (43 chars). `signature`: base64url without
  `=` of the DER `SEQUENCE{r,s}` (11–96 chars). `name`: 1–64 chars. `plugin_version`: `MAJOR.MINOR.PATCH`.
- Signing string (UTF-8, `\n` separators, no trailing newline):
  `aiflow-node-v1\n<purpose>\n<origin>\n<node_id>\n<challenge>`.
  `purpose` is `enroll` or `token`; `origin` is `scheme://host[:port]`, no path, no trailing `/`.
  The signature is `openssl dgst -sha256 -sign` over it, DER, then base64url.
- Endpoints:
  - `POST /node/v1/challenge` — 200 `challenge.response` (valid 60 s, one use).
  - `POST /node/v1/enroll` — 202 `enroll.response` (an already pending node gets 202 again);
    409 `node-status.409` (already approved); 403 `node-status.403` (revoked).
  - `POST /node/v1/token` — 200 `token.response` (the token lives one hour); 403 `node-status.403`
    (pending or revoked); 401 `unknown_node`.
- Errors (`error.json`) and statuses: 400 `bad_request`, `invalid_public_key`, `invalid_challenge`,
  `invalid_signature`; 401 `unknown_node` (token for an unknown node), `invalid_token`;
  429 `too_many_pending`, `rate_limited`; 503 `not_configured`; 426 `unsupported_protocol`
  (own schema with `supported`).
- Other node requests carry `Authorization: Bearer <token>`. All times are ISO 8601 UTC, ending with `Z`.
- Releases: the tag is `v<plugin version>`, made by `.github/workflows/release.yml`. The protocol
  version changes only with a new `/node/vN/` set of rules.

## The test vector

`examples/signature/vector.json` has `public_key`, `node_id`, `origin`, `purpose`, `challenge`,
`message` (the exact signing string) and `signature`. It was made like this:

```
openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out k.pem
openssl pkey -in k.pem -pubout -out public.pem
printf '%s' "$MESSAGE" > message.txt
openssl dgst -sha256 -sign k.pem -out sig.der message.txt
```

Check it: `openssl dgst -sha256 -verify public.pem -signature sig.der message.txt`
(`sig.der` is the base64url-decoded `signature`).
