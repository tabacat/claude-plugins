# aiflow node ↔ server protocol v1

The contract between an aiflow node (the plugin) and aiflow-server. The server pins a release tag
and downloads this folder from `https://codeload.github.com/tabacat/claude-plugins/tar.gz/v<version>`
to test its parsing, responses and signature check.

Messages: enroll, challenge and token (the node gets a token); state (the node sends its projects);
commands and command results (the server's actions run on the node).

## Files

- `<message>.<kind>.json` — JSON Schema (draft 2020-12) of one message. `kind` is `request`,
  `response` or the HTTP status of a non-200 shape (`node-status.403.json`).
- `examples/<schema name>.example.json` (or `.example-<case>.json`) — valid examples of each schema.
- `examples/signature/` — a P-256 test vector: `public.pem` and `vector.json`. No private key is kept.
- Schemas use only the keywords `type, properties, required, additionalProperties, const, enum,
  pattern, minLength, maxLength, format, items, minItems, contains, title, description, $schema, $id`.
  All objects have `additionalProperties: false`: the schema describes v1 exactly. Clients ignore
  unknown fields in responses; a new field in v1 comes with a schema update. The one exception is a
  project of `state.request` (and its tasks and events): it is the project object of the local panel,
  and v1 fixes only the fields its schema names.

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
- Other node requests carry `Authorization: Bearer <token>`. A 401 there means a new token is needed.
  All times are ISO 8601 UTC, ending with `Z`.
  - `PUT /node/v1/state` — `state.request` (gzip allowed, 10 MB after decompression) → 204. A stale
    `seq` is ignored. The node is online while its last request is under 90 s old.
  - `GET /node/v1/commands?wait=<s>` (wait ≤ 30) — 200 `commands.response` or 204 after the wait.
  - `POST /node/v1/commands/<id>/result` — `command-result.request` → 204.
- Commands run on the node as the local panel's actions with the origin `remote:<issued_by>`. Only the
  actions in the `action` enum of `commands.response` run; another action of the local panel gets
  `local_only`, an unknown action name or a malformed command gets `bad_command`. A command past
  `expires_at` gets `expired`; a project that is missing or has `"remote": false` gets `unknown_project`.
  `enqueue` takes `value = {title, text}` and answers `{ok, id}`; `get_settings` has no `test_command`.
  - `task`, when given, is one name: not `.` or `..`, no `/`, `\`, `:` or control character. Another value gets
    `bad_command`. Dependencies in `value` can still be `<project>/<id>`.
  - `get_project_config` leaves out the options that are changed only on the machine of the project (its commands and
    its rules of approval and merge). `set_project_config` with one of them in `set` or `reset` fails as a whole:
    `data.fields` names the option, nothing is written.
  - The result (`data` and `error`) is cleaned like the snapshot directly before each sending, also a stored result
    that is sent again: no path of a project or of the home folder, none of the keys that the snapshot leaves out.
- The limits of `challenge`, `enroll` and `token` (429 `rate_limited`) are counted per client address and per pair of
  `node_id` and client address.
- The protocol version changes only with a new `/node/vN/` set of rules.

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
