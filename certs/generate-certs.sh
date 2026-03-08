#!/bin/bash
# =============================================================================
# Certificate Generation Script for mTLS gRPC Services
# =============================================================================
#
# This script simulates a Let's Encrypt-like PKI workflow:
#
#   1. Root CA        - Acts as the Certificate Authority (like Let's Encrypt root)
#   2. Server Cert    - Issued by CA, used by gRPC server to prove its identity
#   3. Client Cert    - Issued by CA, used by gRPC client to prove its identity
#
# In production with real Let's Encrypt:
#   - You'd use certbot or acme.sh to obtain server certs
#   - Client certs would come from your organization's internal CA
#   - Let's Encrypt doesn't issue client certs (you'd use your own CA for that)
#
# WHY mTLS?
#   Regular TLS: Client verifies server identity (one-way)
#   mTLS:        Both sides verify each other (mutual authentication)
#
# =============================================================================

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
CERT_DIR="${SCRIPT_DIR}/generated"
DAYS_VALID=365

echo "============================================"
echo "  gRPC mTLS Certificate Generator"
echo "============================================"
echo ""

# Clean previous certs
rm -rf "${CERT_DIR}"
mkdir -p "${CERT_DIR}"

# ---------------------------------------------------------
# STEP 1: Generate Root CA (Certificate Authority)
# ---------------------------------------------------------
# The CA is the trust anchor. Both server and client trust
# certificates signed by this CA.
#
# In Let's Encrypt terms: This is equivalent to the ISRG Root X1
# certificate that browsers and systems trust.
# ---------------------------------------------------------
echo "[Step 1/5] Generating Root CA private key..."
openssl genrsa -out "${CERT_DIR}/ca.key" 4096

echo "[Step 2/5] Generating Root CA certificate..."
openssl req -x509 -new -nodes \
    -key "${CERT_DIR}/ca.key" \
    -sha256 \
    -days ${DAYS_VALID} \
    -out "${CERT_DIR}/ca.crt" \
    -subj "/C=US/ST=California/L=San Francisco/O=MyOrg Development CA/OU=Engineering/CN=MyOrg Root CA"

echo "  -> CA certificate created: ${CERT_DIR}/ca.crt"

# ---------------------------------------------------------
# STEP 2: Generate Server Certificate
# ---------------------------------------------------------
# The server certificate proves the gRPC server's identity.
# It's signed by our CA so clients can verify it.
#
# SAN (Subject Alternative Name) is critical:
#   - DNS:localhost    -> for local development
#   - IP:127.0.0.1    -> for direct IP connections
#   - DNS:grpc-server  -> for Docker/K8s service discovery
#
# Let's Encrypt Equivalent:
#   certbot certonly --standalone -d yourdomain.com
#   This would give you fullchain.pem (cert) and privkey.pem (key)
# ---------------------------------------------------------
echo ""
echo "[Step 3/5] Generating Server certificate..."

# Create server key
openssl genrsa -out "${CERT_DIR}/server.key" 2048

# Create Certificate Signing Request (CSR)
openssl req -new \
    -key "${CERT_DIR}/server.key" \
    -out "${CERT_DIR}/server.csr" \
    -subj "/C=US/ST=California/L=San Francisco/O=MyOrg/OU=Backend Services/CN=grpc-server"

# Create extensions file for SAN (Subject Alternative Name)
cat > "${CERT_DIR}/server-ext.cnf" <<EOF
authorityKeyIdentifier=keyid,issuer
basicConstraints=CA:FALSE
keyUsage = digitalSignature, nonRepudiation, keyEncipherment, dataEncipherment
extendedKeyUsage = serverAuth
subjectAltName = @alt_names

[alt_names]
DNS.1 = localhost
DNS.2 = grpc-server
DNS.3 = *.grpc-server.local
IP.1 = 127.0.0.1
IP.2 = ::1
EOF

# Sign server certificate with CA
openssl x509 -req \
    -in "${CERT_DIR}/server.csr" \
    -CA "${CERT_DIR}/ca.crt" \
    -CAkey "${CERT_DIR}/ca.key" \
    -CAcreateserial \
    -out "${CERT_DIR}/server.crt" \
    -days ${DAYS_VALID} \
    -sha256 \
    -extfile "${CERT_DIR}/server-ext.cnf"

echo "  -> Server certificate created: ${CERT_DIR}/server.crt"

# ---------------------------------------------------------
# STEP 3: Generate Client Certificate
# ---------------------------------------------------------
# The client certificate proves the gRPC client's identity.
# This is the "mutual" part of mTLS.
#
# Key difference from Let's Encrypt:
#   Let's Encrypt does NOT issue client certificates.
#   In production, you'd use:
#     - Your organization's internal CA
#     - A service like HashiCorp Vault
#     - SPIFFE/SPIRE for workload identity
# ---------------------------------------------------------
echo ""
echo "[Step 4/5] Generating Client certificate..."

# Create client key
openssl genrsa -out "${CERT_DIR}/client.key" 2048

# Create CSR
openssl req -new \
    -key "${CERT_DIR}/client.key" \
    -out "${CERT_DIR}/client.csr" \
    -subj "/C=US/ST=California/L=San Francisco/O=MyOrg/OU=Client Applications/CN=grpc-client"

# Create extensions file for client auth
cat > "${CERT_DIR}/client-ext.cnf" <<EOF
authorityKeyIdentifier=keyid,issuer
basicConstraints=CA:FALSE
keyUsage = digitalSignature, nonRepudiation, keyEncipherment, dataEncipherment
extendedKeyUsage = clientAuth
EOF

# Sign client certificate with CA
openssl x509 -req \
    -in "${CERT_DIR}/client.csr" \
    -CA "${CERT_DIR}/ca.crt" \
    -CAkey "${CERT_DIR}/ca.key" \
    -CAcreateserial \
    -out "${CERT_DIR}/client.crt" \
    -days ${DAYS_VALID} \
    -sha256 \
    -extfile "${CERT_DIR}/client-ext.cnf"

echo "  -> Client certificate created: ${CERT_DIR}/client.crt"

# ---------------------------------------------------------
# STEP 4: Generate PFX files for .NET
# ---------------------------------------------------------
# .NET's Kestrel and HttpClient prefer PFX/PKCS12 format
# which bundles the certificate + private key into one file.
# ---------------------------------------------------------
echo ""
echo "[Step 5/5] Generating PFX bundles for .NET..."

openssl pkcs12 -export \
    -out "${CERT_DIR}/server.pfx" \
    -inkey "${CERT_DIR}/server.key" \
    -in "${CERT_DIR}/server.crt" \
    -certfile "${CERT_DIR}/ca.crt" \
    -passout pass:ServerP@ss123

openssl pkcs12 -export \
    -out "${CERT_DIR}/client.pfx" \
    -inkey "${CERT_DIR}/client.key" \
    -in "${CERT_DIR}/client.crt" \
    -certfile "${CERT_DIR}/ca.crt" \
    -passout pass:ClientP@ss123

echo "  -> PFX bundles created"

# ---------------------------------------------------------
# Summary & Verification
# ---------------------------------------------------------
echo ""
echo "============================================"
echo "  Certificate Generation Complete!"
echo "============================================"
echo ""
echo "Files generated in: ${CERT_DIR}/"
echo ""
echo "  CA (Trust Anchor):"
echo "    ca.crt          - CA certificate (distribute to all services)"
echo "    ca.key          - CA private key (keep secure, offline in prod)"
echo ""
echo "  Server:"
echo "    server.crt      - Server certificate"
echo "    server.key      - Server private key"
echo "    server.pfx      - Server PKCS12 bundle (pass: ServerP@ss123)"
echo ""
echo "  Client:"
echo "    client.crt      - Client certificate"
echo "    client.key      - Client private key"
echo "    client.pfx      - Client PKCS12 bundle (pass: ClientP@ss123)"
echo ""

# Verify the chain
echo "Verifying certificate chain..."
echo -n "  Server cert -> CA: "
openssl verify -CAfile "${CERT_DIR}/ca.crt" "${CERT_DIR}/server.crt" 2>&1 | tail -1
echo -n "  Client cert -> CA: "
openssl verify -CAfile "${CERT_DIR}/ca.crt" "${CERT_DIR}/client.crt" 2>&1 | tail -1

echo ""
echo "Done! Use these certificates with the gRPC server and client."
