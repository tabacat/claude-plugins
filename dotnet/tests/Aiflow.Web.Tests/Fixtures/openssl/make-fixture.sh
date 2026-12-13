#!/usr/bin/env bash
# Regenerates the openssl fixture used by NodeKeyTests (writes into the folder of this script).
# The private key is made in a temporary folder and deleted: only public data is committed.
set -euo pipefail
cd "$(dirname "$0")"

ORIGIN="https://aiflow.example.com"
OTHER_ORIGIN="https://evil.example.com"

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out "$TMP/key.pem"
openssl pkey -in "$TMP/key.pem" -pubout -out public.pem

ID="$(openssl pkey -pubin -in public.pem -outform DER | openssl dgst -sha256 -binary | base64 | tr '+/' '-_' | tr -d '=')"
CH="$(openssl rand 32 | base64 | tr '+/' '-_' | tr -d '=')"

printf '%s' "$ID" > node_id.txt
printf '%s' "$CH" > challenge.txt
printf '%s' "$ORIGIN" > origin.txt

# The signing string has no trailing newline.
printf 'aiflow-node-v1\ntoken\n%s\n%s\n%s' "$ORIGIN" "$ID" "$CH" | openssl dgst -sha256 -sign "$TMP/key.pem" -out token.sig.der
printf 'aiflow-node-v1\ntoken\n%s\n%s\n%s' "$OTHER_ORIGIN" "$ID" "$CH" | openssl dgst -sha256 -sign "$TMP/key.pem" -out other-origin.sig.der

# Self-check with openssl itself.
printf 'aiflow-node-v1\ntoken\n%s\n%s\n%s' "$ORIGIN" "$ID" "$CH" | openssl dgst -sha256 -verify public.pem -signature token.sig.der
