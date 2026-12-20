#!/bin/sh
# Makes the TLS certificate SQL Server presents, signed by a private CA that the API trusts, so the API can verify
# the database server instead of trusting any certificate. Runs once per start and only acts when something is
# missing or close to expiring. Layout of the volume:
#   /certs/ca/ca.crt            public CA certificate (mounted into the API, migrate and seed-demo)
#   /certs/server/mssql.crt|key the server certificate and key (mounted into SQL Server only)
#   /certs/private/ca.key       the CA key (root only, never mounted anywhere else)
set -eu
d=/certs
mkdir -p "$d/ca" "$d/server" "$d/private"
chmod 700 "$d/private"

if [ ! -f "$d/ca/ca.crt" ] || [ ! -f "$d/private/ca.key" ] || ! openssl x509 -checkend 2592000 -noout -in "$d/ca/ca.crt" >/dev/null; then
  openssl req -x509 -newkey rsa:4096 -nodes -sha256 -days 3650 -subj "/CN=DevTree internal CA" \
    -keyout "$d/private/ca.key" -out "$d/ca/ca.crt"
  rm -f "$d/server/mssql.crt"   # signed by the old CA: reissue
fi

if [ ! -f "$d/server/mssql.crt" ] || ! openssl x509 -checkend 2592000 -noout -in "$d/server/mssql.crt" >/dev/null; then
  cat > /tmp/server.ext <<EXT
basicConstraints=CA:FALSE
keyUsage=digitalSignature,keyEncipherment
extendedKeyUsage=serverAuth
subjectAltName=DNS:mssql,DNS:localhost
EXT
  openssl req -newkey rsa:2048 -nodes -sha256 -subj "/CN=mssql" -keyout "$d/server/mssql.key" -out /tmp/server.csr
  openssl x509 -req -sha256 -days 825 -in /tmp/server.csr -CA "$d/ca/ca.crt" -CAkey "$d/private/ca.key" \
    -CAcreateserial -CAserial "$d/private/ca.srl" -extfile /tmp/server.ext -out "$d/server/mssql.crt"
fi

# SQL Server runs as uid 10001.
chown -R 10001:0 "$d/server"
chmod 600 "$d/server/mssql.key"
chmod 644 "$d/server/mssql.crt" "$d/ca/ca.crt"
chmod 755 "$d" "$d/ca" "$d/server"
echo "SQL Server TLS certificates are ready."
