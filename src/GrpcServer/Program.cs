// =============================================================================
// gRPC Server with mTLS (Mutual TLS) Configuration
// =============================================================================
//
// WHAT HAPPENS DURING AN mTLS HANDSHAKE:
//
//   1. Client connects to server on port 5001
//   2. Server sends its certificate (server.crt) to the client
//   3. Client verifies server cert against the CA (ca.crt) ← standard TLS
//   4. Server REQUESTS client's certificate ← this is the "mutual" part
//   5. Client sends its certificate (client.crt) to the server
//   6. Server verifies client cert against the CA (ca.crt)
//   7. Both sides now trust each other → encrypted channel established
//
// If any step fails, the connection is rejected BEFORE any gRPC data flows.
//
// =============================================================================

using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using GrpcServer.Services;
using Microsoft.AspNetCore.Authentication.Certificate;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------------------
// STEP 1: Configure Kestrel (the web server) for mTLS
// ---------------------------------------------------------------------------
// Kestrel is ASP.NET Core's built-in HTTP server.
// We configure it to:
//   a) Listen on HTTPS with our server certificate
//   b) Require client certificates (the "m" in mTLS)
//   c) Validate client certs against our CA
// ---------------------------------------------------------------------------

var certPath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "certs", "generated");

// Resolve to absolute path for clarity in logs
certPath = Path.GetFullPath(certPath);

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenLocalhost(5001, listenOptions =>
    {
        listenOptions.Protocols = HttpProtocols.Http2; // gRPC requires HTTP/2

        listenOptions.UseHttps(httpsOptions =>
        {
            // Load the server's PFX (certificate + private key bundle)
            httpsOptions.ServerCertificate = new X509Certificate2(
                Path.Combine(certPath, "server.pfx"),
                "ServerP@ss123");

            // THIS IS THE KEY mTLS SETTING:
            // RequireCertificate = client MUST present a valid certificate
            // AllowCertificate  = client MAY present a certificate (optional)
            // NoCertificate     = don't ask for client certs (standard TLS)
            httpsOptions.ClientCertificateMode =
                Microsoft.AspNetCore.Server.Kestrel.Https.ClientCertificateMode.RequireCertificate;

            // Validate client certificates against our CA
            httpsOptions.ClientCertificateValidation = (certificate, chain, errors) =>
            {
                // In production, you might also check:
                //   - Certificate revocation lists (CRL)
                //   - Specific CN patterns
                //   - Organization (O) field matches expected value
                //   - Certificate is not expired

                if (errors == System.Net.Security.SslPolicyErrors.None)
                    return true;

                // Build a custom chain that trusts our CA
                var customChain = new X509Chain();
                customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                customChain.ChainPolicy.CustomTrustStore.Add(
                    new X509Certificate2(Path.Combine(certPath, "ca.crt")));

                var isValid = customChain.Build(certificate);

                if (!isValid)
                {
                    Console.WriteLine($"[mTLS] Client certificate validation FAILED for: {certificate.Subject}");
                    foreach (var status in customChain.ChainStatus)
                    {
                        Console.WriteLine($"  Chain error: {status.StatusInformation}");
                    }
                }
                else
                {
                    Console.WriteLine($"[mTLS] Client certificate validated: {certificate.Subject}");
                }

                return isValid;
            };
        });
    });
});

// ---------------------------------------------------------------------------
// STEP 2: Register gRPC services with DI container
// ---------------------------------------------------------------------------
// AddGrpc() registers the gRPC infrastructure.
// Options can be configured here (max message size, interceptors, etc.)
// ---------------------------------------------------------------------------

builder.Services.AddGrpc(options =>
{
    // Enable detailed errors in development (disable in production!)
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();

    // Max message size (default is 4MB). Increase if needed for large payloads.
    options.MaxReceiveMessageSize = 16 * 1024 * 1024; // 16MB
    options.MaxSendMessageSize = 16 * 1024 * 1024;    // 16MB
});

// Add certificate authentication (ASP.NET Core middleware)
builder.Services.AddAuthentication(CertificateAuthenticationDefaults.AuthenticationScheme)
    .AddCertificate(options =>
    {
        options.AllowedCertificateTypes = CertificateTypes.All;
        options.RevocationMode = X509RevocationMode.NoCheck; // No CRL check for dev certs
    });

builder.Services.AddAuthorization();

var app = builder.Build();

// ---------------------------------------------------------------------------
// STEP 3: Map gRPC service endpoints
// ---------------------------------------------------------------------------
// Each MapGrpcService<T>() call registers a service implementation.
// gRPC uses HTTP/2 POST with paths like:
//   /product_catalog.ProductCatalog/GetProduct
//   /user_account.UserAccount/WhoAmI
//
// These paths are derived from the package + service + method names in the proto files.
// ---------------------------------------------------------------------------

app.UseAuthentication();
app.UseAuthorization();

app.MapGrpcService<ProductCatalogService>();
app.MapGrpcService<UserAccountService>();

// Health check endpoint (plain HTTP for load balancers)
app.MapGet("/", () => "gRPC server is running with mTLS. Use a gRPC client to connect.");

Console.WriteLine("============================================");
Console.WriteLine("  gRPC Server starting with mTLS");
Console.WriteLine("  Listening on: https://localhost:5001");
Console.WriteLine("  Services:");
Console.WriteLine("    - ProductCatalog (GetProduct, CreateProduct, ListProducts)");
Console.WriteLine("    - UserAccount (GetUser, CreateUser, WhoAmI)");
Console.WriteLine("  mTLS: Client certificate REQUIRED");
Console.WriteLine($"  Certs from: {certPath}");
Console.WriteLine("============================================");

app.Run();
