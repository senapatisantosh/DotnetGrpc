// =============================================================================
// gRPC Client with mTLS (Mutual TLS) Configuration
// =============================================================================
//
// This client demonstrates:
//   1. Configuring mTLS on the client side (presenting client certificate)
//   2. Calling Unary RPCs (simple request/response)
//   3. Consuming Server Streaming RPCs (reading a stream of responses)
//   4. Proper error handling with gRPC status codes
//   5. How the server sees the client's certificate identity
//
// THE CLIENT'S ROLE IN mTLS:
//   - Load its own certificate (client.pfx) to prove its identity
//   - Load the CA certificate (ca.crt) to verify the server's identity
//   - Both happen during the TLS handshake, before any gRPC data flows
//
// =============================================================================

using System.Security.Cryptography.X509Certificates;
using Grpc.Core;
using Grpc.Net.Client;
using GrpcServices.ProductCatalog;
using GrpcServices.UserAccount;

Console.WriteLine("============================================");
Console.WriteLine("  gRPC Client with mTLS");
Console.WriteLine("============================================\n");

// ---------------------------------------------------------------------------
// STEP 1: Load certificates for mTLS
// ---------------------------------------------------------------------------
// Client needs TWO things:
//   1. Its own cert (client.pfx) - to prove identity to the server
//   2. The CA cert (ca.crt) - to verify the server's certificate
// ---------------------------------------------------------------------------

var certPath = Path.GetFullPath(Path.Combine(
    AppContext.BaseDirectory, "..", "..", "..", "..", "..", "certs", "generated"));

Console.WriteLine($"Loading certificates from: {certPath}\n");

// Load client certificate (this is what the client presents to the server)
var clientCert = new X509Certificate2(
    Path.Combine(certPath, "client.pfx"),
    "ClientP@ss123");
Console.WriteLine($"  Client cert loaded: {clientCert.Subject}");

// Load CA certificate (to verify the server's identity)
var caCert = new X509Certificate2(Path.Combine(certPath, "ca.crt"));
Console.WriteLine($"  CA cert loaded:     {caCert.Subject}");

// ---------------------------------------------------------------------------
// STEP 2: Configure HttpClient with mTLS
// ---------------------------------------------------------------------------
// gRPC in .NET uses HttpClient under the hood.
// We configure the HttpClientHandler with:
//   - Client certificate for mutual authentication
//   - Custom server certificate validation using our CA
// ---------------------------------------------------------------------------

var handler = new HttpClientHandler();

// Add the client certificate - this is sent to the server during TLS handshake
handler.ClientCertificates.Add(clientCert);

// Custom server certificate validation
// In production with Let's Encrypt, you wouldn't need this because
// the system already trusts Let's Encrypt's root CA.
// We need it here because our CA is self-signed (not in the system trust store).
handler.ServerCertificateCustomValidationCallback = (message, cert, chain, errors) =>
{
    if (errors == System.Net.Security.SslPolicyErrors.None)
        return true;

    // Build a custom trust chain using our CA
    var customChain = new X509Chain();
    customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
    customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
    customChain.ChainPolicy.CustomTrustStore.Add(caCert);

    return cert != null && customChain.Build(cert);
};

// ---------------------------------------------------------------------------
// STEP 3: Create gRPC channel with mTLS-configured HttpClient
// ---------------------------------------------------------------------------
// The GrpcChannel is the connection to the server.
// All service clients share this channel (connection pooling).
// ---------------------------------------------------------------------------

using var channel = GrpcChannel.ForAddress("https://localhost:5001", new GrpcChannelOptions
{
    HttpHandler = handler,
    // Optional: configure max message sizes
    MaxReceiveMessageSize = 16 * 1024 * 1024,
    MaxSendMessageSize = 16 * 1024 * 1024,
});

// Create typed service clients from the generated proto stubs
var productClient = new ProductCatalog.ProductCatalogClient(channel);
var userClient = new UserAccount.UserAccountClient(channel);

Console.WriteLine("\n  gRPC channel created: https://localhost:5001");
Console.WriteLine("  mTLS: Client certificate will be presented\n");

// ---------------------------------------------------------------------------
// DEMO 1: UserAccount.WhoAmI - See how the server identifies us
// ---------------------------------------------------------------------------
Console.WriteLine("============================================");
Console.WriteLine("  DEMO 1: WhoAmI (mTLS Identity Check)");
Console.WriteLine("============================================\n");

try
{
    var identity = await userClient.WhoAmIAsync(new WhoAmIRequest());

    Console.WriteLine("  Server sees us as:");
    Console.WriteLine($"    Subject:        {identity.CertificateSubject}");
    Console.WriteLine($"    Common Name:    {identity.CommonName}");
    Console.WriteLine($"    Thumbprint:     {identity.CertificateThumbprint}");
    Console.WriteLine($"    Authenticated:  {identity.IsAuthenticated}");
}
catch (RpcException ex)
{
    Console.WriteLine($"  ERROR: {ex.StatusCode} - {ex.Message}");
    Console.WriteLine("  Make sure the gRPC server is running!");
    return;
}

// ---------------------------------------------------------------------------
// DEMO 2: ProductCatalog.CreateProduct - Create with mTLS identity
// ---------------------------------------------------------------------------
Console.WriteLine("\n============================================");
Console.WriteLine("  DEMO 2: CreateProduct");
Console.WriteLine("============================================\n");

try
{
    var newProduct = await productClient.CreateProductAsync(new CreateProductRequest
    {
        Name = "Ergonomic Mouse",
        Description = "Vertical ergonomic mouse, reduces wrist strain",
        Price = 79.99,
        Category = ProductCategory.Electronics
    });

    Console.WriteLine($"  Created product:");
    Console.WriteLine($"    ID:          {newProduct.Id}");
    Console.WriteLine($"    Name:        {newProduct.Name}");
    Console.WriteLine($"    Price:       ${newProduct.Price:F2}");
    Console.WriteLine($"    Category:    {newProduct.Category}");
    Console.WriteLine($"    Created By:  {newProduct.CreatedBy} (from mTLS cert!)");
}
catch (RpcException ex)
{
    Console.WriteLine($"  ERROR: {ex.StatusCode} - {ex.Message}");
}

// ---------------------------------------------------------------------------
// DEMO 3: ProductCatalog.GetProduct - Fetch a seeded product
// ---------------------------------------------------------------------------
Console.WriteLine("\n============================================");
Console.WriteLine("  DEMO 3: GetProduct (Unary RPC)");
Console.WriteLine("============================================\n");

try
{
    var product = await productClient.GetProductAsync(new GetProductRequest { Id = "prod0001" });
    Console.WriteLine($"  Found product:");
    Console.WriteLine($"    ID:          {product.Id}");
    Console.WriteLine($"    Name:        {product.Name}");
    Console.WriteLine($"    Description: {product.Description}");
    Console.WriteLine($"    Price:       ${product.Price:F2}");
}
catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
{
    Console.WriteLine($"  Product not found (expected if server just started)");
}
catch (RpcException ex)
{
    Console.WriteLine($"  ERROR: {ex.StatusCode} - {ex.Message}");
}

// ---------------------------------------------------------------------------
// DEMO 4: ProductCatalog.ListProducts - Server Streaming
// ---------------------------------------------------------------------------
Console.WriteLine("\n============================================");
Console.WriteLine("  DEMO 4: ListProducts (Server Streaming)");
Console.WriteLine("============================================\n");

try
{
    Console.WriteLine("  Streaming products (Electronics category)...\n");

    // Server streaming: we get an AsyncServerStreamingCall
    // The response stream delivers messages one at a time
    using var streamingCall = productClient.ListProducts(new ListProductsRequest
    {
        Category = ProductCategory.Electronics,
        PageSize = 10
    });

    int count = 0;
    // ReadAllAsync() is the idiomatic way to consume a server stream
    await foreach (var product in streamingCall.ResponseStream.ReadAllAsync())
    {
        count++;
        Console.WriteLine($"  [{count}] {product.Name} - ${product.Price:F2} ({product.Category})");
    }

    Console.WriteLine($"\n  Stream completed. Received {count} products.");
}
catch (RpcException ex)
{
    Console.WriteLine($"  ERROR: {ex.StatusCode} - {ex.Message}");
}

// ---------------------------------------------------------------------------
// DEMO 5: UserAccount.CreateUser - Full mTLS flow
// ---------------------------------------------------------------------------
Console.WriteLine("\n============================================");
Console.WriteLine("  DEMO 5: CreateUser + GetUser");
Console.WriteLine("============================================\n");

try
{
    var newUser = await userClient.CreateUserAsync(new CreateUserRequest
    {
        Username = "jane.doe",
        Email = "jane@example.com",
        Role = UserRole.Admin
    });

    Console.WriteLine($"  Created user:");
    Console.WriteLine($"    ID:              {newUser.Id}");
    Console.WriteLine($"    Username:        {newUser.Username}");
    Console.WriteLine($"    Email:           {newUser.Email}");
    Console.WriteLine($"    Role:            {newUser.Role}");
    Console.WriteLine($"    Created At:      {newUser.CreatedAt?.ToDateTime():u}");
    Console.WriteLine($"    Created By Cert: {newUser.CreatedByCertificate} (from mTLS!)");

    // Now fetch the user we just created
    var fetchedUser = await userClient.GetUserAsync(new GetUserRequest { Id = newUser.Id });
    Console.WriteLine($"\n  Fetched user '{fetchedUser.Username}' by ID '{fetchedUser.Id}' - OK");
}
catch (RpcException ex)
{
    Console.WriteLine($"  ERROR: {ex.StatusCode} - {ex.Message}");
}

// ---------------------------------------------------------------------------
// DEMO 6: Error Handling - Request a non-existent resource
// ---------------------------------------------------------------------------
Console.WriteLine("\n============================================");
Console.WriteLine("  DEMO 6: Error Handling");
Console.WriteLine("============================================\n");

try
{
    await productClient.GetProductAsync(new GetProductRequest { Id = "nonexistent" });
}
catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
{
    Console.WriteLine($"  Caught expected NOT_FOUND error:");
    Console.WriteLine($"    Status:  {ex.StatusCode}");
    Console.WriteLine($"    Message: {ex.Status.Detail}");
    Console.WriteLine("  (This is proper gRPC error handling!)");
}

Console.WriteLine("\n============================================");
Console.WriteLine("  All demos completed successfully!");
Console.WriteLine("============================================\n");
