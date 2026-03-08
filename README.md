# .NET gRPC with mTLS Authentication

A comprehensive reference implementation of gRPC services in .NET 8 with mutual TLS (mTLS) authentication. Built for staff engineers who want a deep, practical understanding of gRPC and mTLS.

## Table of Contents

- [Architecture Overview](#architecture-overview)
- [What is gRPC?](#what-is-grpc)
- [What is mTLS?](#what-is-mtls)
- [Certificate Chain of Trust](#certificate-chain-of-trust)
- [Let's Encrypt and Production Certificates](#lets-encrypt-and-production-certificates)
- [Project Structure](#project-structure)
- [The Two gRPC Services](#the-two-grpc-services)
- [Quick Start](#quick-start)
- [How the Code Works](#how-the-code-works)
- [gRPC Communication Patterns](#grpc-communication-patterns)
- [mTLS Deep Dive](#mtls-deep-dive)
- [Production Considerations](#production-considerations)

---

## Architecture Overview

```
┌─────────────────────┐         mTLS (mutual TLS)         ┌─────────────────────┐
│                     │  ◄──────────────────────────────►  │                     │
│    gRPC Client      │     1. Client presents cert        │    gRPC Server      │
│                     │     2. Server presents cert        │                     │
│  - client.pfx       │     3. Both verify via CA          │  - server.pfx       │
│  - ca.crt           │     4. Encrypted channel           │  - ca.crt           │
│                     │                                    │                     │
│  Services used:     │         HTTP/2 + TLS 1.2+          │  Services hosted:   │
│  - ProductCatalog   │  ◄──────────────────────────────►  │  - ProductCatalog   │
│  - UserAccount      │                                    │  - UserAccount      │
└─────────────────────┘                                    └─────────────────────┘
                                     ▲
                                     │
                              ┌──────┴──────┐
                              │   Root CA    │
                              │   (ca.crt)   │
                              │             │
                              │ Signs both   │
                              │ server and   │
                              │ client certs │
                              └─────────────┘
```

## What is gRPC?

gRPC (Google Remote Procedure Call) is a high-performance RPC framework that uses:

| Feature | gRPC | REST |
|---------|------|------|
| **Protocol** | HTTP/2 | HTTP/1.1 (typically) |
| **Serialization** | Protocol Buffers (binary) | JSON (text) |
| **Contract** | `.proto` files (strongly typed) | OpenAPI/Swagger (optional) |
| **Streaming** | Bidirectional native | WebSockets (bolt-on) |
| **Code Generation** | Built-in (all languages) | Third-party tools |
| **Performance** | ~10x faster serialization | Human-readable |

### When to Use gRPC

- **Service-to-service** communication (microservices)
- **Low-latency** high-throughput scenarios
- **Polyglot** environments (proto files generate code for any language)
- **Streaming** requirements (real-time feeds, large datasets)

### When NOT to Use gRPC

- **Browser clients** (limited browser gRPC support; use gRPC-Web or REST gateway)
- **Simple CRUD** with few clients (REST is simpler)
- **Human-readable** debugging needed (binary format harder to inspect)

## What is mTLS?

### Standard TLS (One-Way)

```
Client                          Server
  │                               │
  │  ──── "Hello, connect" ────►  │
  │  ◄─── Server Certificate ──  │  Server proves identity
  │                               │
  │  Client verifies server cert  │
  │  against trusted CAs          │
  │                               │
  │  ════ Encrypted Channel ════  │  Only server is authenticated
```

### Mutual TLS (Two-Way) — What This Project Uses

```
Client                          Server
  │                               │
  │  ──── "Hello, connect" ────►  │
  │  ◄─── Server Certificate ──  │  Server proves identity
  │  ──── Client Certificate ──►  │  Client proves identity ← THE DIFFERENCE
  │                               │
  │  Both verify against CA       │
  │                               │
  │  ════ Encrypted Channel ════  │  BOTH sides authenticated
```

### Why mTLS Matters for Staff Engineers

1. **Zero Trust Architecture**: Don't trust the network. Verify every connection.
2. **No Shared Secrets**: Unlike API keys, certificates can't be accidentally logged or leaked in URLs.
3. **Identity at Transport Layer**: Authentication happens before any application code runs.
4. **Mutual Verification**: Both sides prove who they are — critical for service meshes.
5. **Automatic Expiration**: Certificates have built-in expiry, forcing rotation.

## Certificate Chain of Trust

```
┌─────────────────────────────────────────────────────┐
│                   ROOT CA                            │
│              (Self-signed cert)                      │
│                                                      │
│  In production: Let's Encrypt ISRG Root X1          │
│  In this project: Our own generated CA               │
│                                                      │
│  ca.crt  = public certificate (shared everywhere)   │
│  ca.key  = private key (NEVER share, offline in prod)│
└────────────────────┬────────────────────────────────┘
                     │ Signs
          ┌──────────┴──────────┐
          ▼                     ▼
┌─────────────────┐   ┌─────────────────┐
│  Server Cert    │   │  Client Cert    │
│  server.crt     │   │  client.crt     │
│  server.key     │   │  client.key     │
│                 │   │                 │
│  SAN:           │   │  extKeyUsage:   │
│  - localhost    │   │  - clientAuth   │
│  - 127.0.0.1   │   │                 │
│  extKeyUsage:   │   │  CN=grpc-client │
│  - serverAuth   │   │                 │
└─────────────────┘   └─────────────────┘
```

### Key Certificate Fields Explained

| Field | Purpose | Example |
|-------|---------|---------|
| **CN (Common Name)** | Identifies the entity | `grpc-server`, `grpc-client` |
| **SAN (Subject Alt Name)** | Valid hostnames/IPs | `DNS:localhost`, `IP:127.0.0.1` |
| **extendedKeyUsage** | What the cert can do | `serverAuth`, `clientAuth` |
| **Issuer** | Who signed this cert | Our Root CA |
| **Validity** | When it expires | 365 days from generation |

## Let's Encrypt and Production Certificates

### How Let's Encrypt Works

```
1. You run certbot on your server
2. Let's Encrypt challenges you to prove domain ownership
   (HTTP-01: place a file at /.well-known/acme-challenge/...)
3. You pass the challenge
4. Let's Encrypt signs your certificate with their trusted CA
5. Browsers/systems already trust Let's Encrypt's root CA
6. Your server is now trusted by everyone — no custom CA needed
```

### Let's Encrypt vs. This Project's Approach

| Aspect | Let's Encrypt (Production) | This Project (Development) |
|--------|---------------------------|---------------------------|
| **CA Trust** | Globally trusted | Self-signed (custom trust) |
| **Server Certs** | Yes (via certbot/acme) | Yes (via openssl) |
| **Client Certs** | No — they don't issue these | Yes (via openssl) |
| **Cost** | Free | Free |
| **Automation** | certbot auto-renewal | Manual script |
| **Domain Required** | Yes | No (uses localhost) |

### Production mTLS Certificate Strategy

```
Server Certificate:
  └── Get from Let's Encrypt (certbot) or your cloud provider
      - AWS: ACM (Certificate Manager)
      - Azure: Key Vault
      - GCP: Certificate Authority Service

Client Certificate:
  └── Issue from your OWN internal CA
      - HashiCorp Vault PKI engine
      - SPIFFE/SPIRE (for Kubernetes workload identity)
      - cfssl (Cloudflare's PKI toolkit)
      - step-ca (Smallstep's open-source CA)
```

## Project Structure

```
DotnetGrpc/
├── DotnetGrpc.sln              # Solution file
├── README.md                   # This documentation
├── .gitignore
│
├── protos/                     # Shared Protocol Buffer definitions
│   ├── product_catalog.proto   # Service 1: Product management
│   └── user_account.proto      # Service 2: User management
│
├── certs/                      # Certificate infrastructure
│   ├── generate-certs.sh       # Certificate generation script
│   └── generated/              # Generated certs (gitignored)
│       ├── ca.crt / ca.key     # Root Certificate Authority
│       ├── server.crt/key/pfx  # Server certificate bundle
│       └── client.crt/key/pfx  # Client certificate bundle
│
└── src/
    ├── GrpcServer/             # ASP.NET Core gRPC server
    │   ├── GrpcServer.csproj
    │   ├── Program.cs          # mTLS + Kestrel configuration
    │   ├── appsettings.json
    │   └── Services/
    │       ├── ProductCatalogService.cs  # Service 1 implementation
    │       └── UserAccountService.cs     # Service 2 implementation
    │
    └── GrpcClient/             # Console gRPC client
        ├── GrpcClient.csproj
        └── Program.cs          # mTLS client + demo calls
```

## The Two gRPC Services

### Service 1: ProductCatalog

Manages a product inventory. Demonstrates unary and server-streaming RPCs.

| RPC | Type | Description |
|-----|------|-------------|
| `GetProduct` | Unary | Fetch a single product by ID |
| `CreateProduct` | Unary | Create a product (records mTLS caller CN) |
| `ListProducts` | Server Streaming | Stream filtered products to client |

### Service 2: UserAccount

Manages user accounts. Demonstrates mTLS identity inspection.

| RPC | Type | Description |
|-----|------|-------------|
| `GetUser` | Unary | Fetch a user by ID |
| `CreateUser` | Unary | Create a user (records mTLS caller CN) |
| `WhoAmI` | Unary | Returns caller's certificate identity |

## Quick Start

### Prerequisites

- .NET 8 SDK
- OpenSSL (for certificate generation)
- bash shell (for the cert script)

### Step 1: Generate Certificates

```bash
cd certs
chmod +x generate-certs.sh
./generate-certs.sh
```

This creates CA, server, and client certificates in `certs/generated/`.

### Step 2: Build the Solution

```bash
dotnet build
```

### Step 3: Run the Server

```bash
dotnet run --project src/GrpcServer
```

You should see:
```
============================================
  gRPC Server starting with mTLS
  Listening on: https://localhost:5001
  Services:
    - ProductCatalog (GetProduct, CreateProduct, ListProducts)
    - UserAccount (GetUser, CreateUser, WhoAmI)
  mTLS: Client certificate REQUIRED
============================================
```

### Step 4: Run the Client (in another terminal)

```bash
dotnet run --project src/GrpcClient
```

The client runs 6 demos showing all RPC patterns and mTLS identity verification.

## How the Code Works

### Proto File → Generated Code

```
product_catalog.proto
        │
        ▼ (dotnet build triggers protoc compiler)
        │
   ┌────┴─────────────────────────────────────────┐
   │  Generated C# Code (in obj/ folder)          │
   │                                               │
   │  Server gets: ProductCatalog.ProductCatalogBase │
   │    - Override methods to implement logic       │
   │                                               │
   │  Client gets: ProductCatalog.ProductCatalogClient │
   │    - Call methods to invoke remote procedures  │
   └───────────────────────────────────────────────┘
```

### Server-Side mTLS Configuration (Program.cs)

```csharp
// The 3 critical lines for mTLS on the server:

// 1. Load server's own certificate
httpsOptions.ServerCertificate = new X509Certificate2("server.pfx", password);

// 2. REQUIRE client to present a certificate
httpsOptions.ClientCertificateMode = ClientCertificateMode.RequireCertificate;

// 3. Validate client cert against your CA
httpsOptions.ClientCertificateValidation = (cert, chain, errors) => {
    // Build custom chain with your CA as trust anchor
    // Return true if valid, false to reject
};
```

### Client-Side mTLS Configuration (Program.cs)

```csharp
// The 3 critical lines for mTLS on the client:

// 1. Load client's own certificate
handler.ClientCertificates.Add(new X509Certificate2("client.pfx", password));

// 2. Validate server cert against your CA
handler.ServerCertificateCustomValidationCallback = (msg, cert, chain, errors) => {
    // Build custom chain with your CA as trust anchor
    // Return true if valid, false to reject
};

// 3. Create gRPC channel with the mTLS-configured handler
var channel = GrpcChannel.ForAddress("https://...", new GrpcChannelOptions {
    HttpHandler = handler
});
```

### Extracting Client Identity from mTLS

```csharp
// In any gRPC service method, access the client's certificate:
var httpContext = context.GetHttpContext();
var clientCert = httpContext.Connection.ClientCertificate;

// Now you have:
//   clientCert.Subject     → "CN=grpc-client, OU=Client Applications, O=MyOrg, ..."
//   clientCert.Thumbprint  → SHA256 fingerprint
//   clientCert.NotAfter    → Expiration date
```

## gRPC Communication Patterns

### 1. Unary RPC (Used: GetProduct, CreateProduct, GetUser, CreateUser, WhoAmI)

```
Client ──── Request ────► Server
Client ◄─── Response ──── Server
```

Most common pattern. Like a function call.

### 2. Server Streaming (Used: ListProducts)

```
Client ──── Request ────► Server
Client ◄─── Response 1 ── Server
Client ◄─── Response 2 ── Server
Client ◄─── Response N ── Server
Client ◄─── (stream end) ─ Server
```

Server sends multiple messages in response to one request.

### 3. Client Streaming (Not implemented — for reference)

```
Client ──── Request 1 ──► Server
Client ──── Request 2 ──► Server
Client ──── Request N ──► Server
Client ──── (stream end) ► Server
Client ◄─── Response ──── Server
```

### 4. Bidirectional Streaming (Not implemented — for reference)

```
Client ──── Request 1 ──► Server
Client ◄─── Response 1 ── Server
Client ──── Request 2 ──► Server
Client ◄─── Response 2 ── Server
       (both sides send/receive independently)
```

## mTLS Deep Dive

### The Full mTLS Handshake (What Happens on Port 5001)

```
Step  Client                                     Server
────  ──────                                     ──────
  1   ClientHello (supported ciphers, TLS ver)  ────►
  2                                    ◄────  ServerHello (chosen cipher)
  3                                    ◄────  Server Certificate (server.crt)
  4                                    ◄────  CertificateRequest ← mTLS!
  5   Verify server.crt against ca.crt
  6   Client Certificate (client.crt)  ────►
  7                                           Verify client.crt against ca.crt
  8   Key Exchange                     ◄───►  Key Exchange
  9   ═══════════ Encrypted Channel Established ═══════════
 10   gRPC requests flow over HTTP/2   ◄───►  gRPC responses
```

### What Happens When mTLS Fails

| Scenario | What Happens | Error You'll See |
|----------|-------------|-----------------|
| Client has no certificate | TLS handshake fails | `Connection reset` |
| Client cert expired | Server rejects | `SSL certificate problem` |
| Client cert signed by wrong CA | Server rejects | `Certificate chain validation failed` |
| Server cert signed by wrong CA | Client rejects | `SSL certificate problem` |
| Wrong hostname in server SAN | Client rejects | `Name mismatch` |

## Production Considerations

### Certificate Rotation

```
Problem: Certificates expire. You need zero-downtime rotation.

Strategy:
  1. Generate new cert BEFORE old one expires (e.g., at 75% lifetime)
  2. Configure server to accept BOTH old and new CA during transition
  3. Roll out new certs to all clients
  4. Remove old CA trust after all clients updated

Tools:
  - cert-manager (Kubernetes) — automatic rotation
  - HashiCorp Vault — dynamic short-lived certs
  - Let's Encrypt — auto-renewal via certbot timer
```

### Service Mesh Alternative

```
Instead of managing mTLS yourself, consider a service mesh:

  Istio / Linkerd / Consul Connect
    ├── Automatic mTLS between all services
    ├── Certificate rotation handled for you
    ├── No code changes needed (sidecar proxy)
    └── But: adds operational complexity

Rule of thumb:
  < 10 services → manage mTLS yourself (like this project)
  > 10 services → consider a service mesh
```

### Security Best Practices

1. **Short-lived certificates**: 90 days max (Let's Encrypt default), 24h for automated systems
2. **Private key protection**: Never commit keys to git. Use secret managers.
3. **Certificate pinning**: For extra security, pin specific cert fingerprints
4. **Revocation**: Implement CRL or OCSP for emergency cert revocation
5. **Monitoring**: Alert on certificates expiring within 30 days
6. **Least privilege**: Issue separate certs per service, not one shared cert

### Configuration for Production

```csharp
// Production server configuration differences:

// 1. Load certs from secret manager, not filesystem
var cert = await secretManager.GetCertificateAsync("grpc-server-cert");

// 2. Enable revocation checking
httpsOptions.ClientCertificateValidation = (cert, chain, errors) => {
    chain.ChainPolicy.RevocationMode = X509RevocationMode.Online; // Check CRL
    return chain.Build(cert);
};

// 3. Restrict to specific client CNs
if (!allowedClients.Contains(cert.GetNameInfo(X509NameType.SimpleName, false)))
    return false;

// 4. Use environment-specific certificates
var certPath = Environment.GetEnvironmentVariable("GRPC_CERT_PATH");
```

---

## Key Takeaways

1. **gRPC** gives you type-safe, high-performance service communication with code generation
2. **mTLS** provides mutual authentication at the transport layer — both sides prove identity
3. **Certificates** form a chain of trust: CA → signs → server cert + client cert
4. **Let's Encrypt** handles server certs in production; use an internal CA for client certs
5. **The code is the documentation**: Every file in this project is heavily commented explaining the "why"

## Further Reading

- [gRPC Official Documentation](https://grpc.io/docs/)
- [ASP.NET Core gRPC](https://learn.microsoft.com/en-us/aspnet/core/grpc/)
- [Let's Encrypt How It Works](https://letsencrypt.org/how-it-works/)
- [mTLS Explained (Cloudflare)](https://www.cloudflare.com/learning/access-management/what-is-mutual-tls/)
- [SPIFFE/SPIRE](https://spiffe.io/) — workload identity for mTLS at scale
