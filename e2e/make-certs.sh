#!/bin/sh
# A throwaway CA and a server certificate for the end-to-end test (aiflow.test, localhost and the proxy address
# in the test network, E2E_PROXY_IP), valid 2 days.
set -eu
cd /certs
if [ -f server.crt ] && [ -f ca.crt ]; then
    echo "certificates exist"
    exit 0
fi

openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 2 \
    -keyout ca.key -out ca.crt -subj "/CN=aiflow e2e CA" \
    -addext "basicConstraints=critical,CA:TRUE" \
    -addext "keyUsage=critical,keyCertSign,cRLSign" \
    -addext "subjectKeyIdentifier=hash"

openssl req -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes \
    -keyout server.key -out server.csr -subj "/CN=aiflow.test"

cat > server.ext <<EOF
subjectAltName=DNS:aiflow.test,DNS:localhost,IP:127.0.0.1${E2E_PROXY_IP:+,IP:$E2E_PROXY_IP}
basicConstraints=critical,CA:FALSE
keyUsage=critical,digitalSignature
extendedKeyUsage=serverAuth
subjectKeyIdentifier=hash
authorityKeyIdentifier=keyid,issuer
EOF

openssl x509 -req -in server.csr -CA ca.crt -CAkey ca.key -CAcreateserial -days 2 \
    -out server.crt -extfile server.ext

chmod 644 ca.crt server.crt
rm -f server.csr server.ext ca.srl
echo "certificates made"
