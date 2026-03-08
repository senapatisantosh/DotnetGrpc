using Grpc.Core;
using GrpcServices.ProductCatalog;
using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;

namespace GrpcServer.Services;

/// <summary>
/// Implementation of the ProductCatalog gRPC service.
///
/// KEY CONCEPTS:
///   - Inherits from the auto-generated ProductCatalog.ProductCatalogBase class
///   - Each method corresponds to an rpc defined in product_catalog.proto
///   - ServerCallContext gives access to metadata, deadlines, and client certificates
///   - The in-memory store is for demo purposes; production would use a database
/// </summary>
public class ProductCatalogService : ProductCatalog.ProductCatalogBase
{
    private readonly ILogger<ProductCatalogService> _logger;

    // Thread-safe in-memory store (replace with DB in production)
    private static readonly ConcurrentDictionary<string, ProductResponse> Products = new();

    public ProductCatalogService(ILogger<ProductCatalogService> logger)
    {
        _logger = logger;

        // Seed some sample data
        if (Products.IsEmpty)
        {
            SeedData();
        }
    }

    /// <summary>
    /// Unary RPC: GetProduct
    ///
    /// Flow: Client sends GetProductRequest -> Server returns ProductResponse
    ///
    /// This is the simplest gRPC pattern. Equivalent to a REST GET endpoint.
    /// The ServerCallContext contains the mTLS client certificate info.
    /// </summary>
    public override Task<ProductResponse> GetProduct(
        GetProductRequest request,
        ServerCallContext context)
    {
        // Extract client identity from mTLS certificate
        var clientCn = GetClientCommonName(context);
        _logger.LogInformation(
            "GetProduct called by '{ClientCN}' for product '{ProductId}'",
            clientCn, request.Id);

        if (!Products.TryGetValue(request.Id, out var product))
        {
            // gRPC uses status codes instead of HTTP status codes
            // NOT_FOUND is the equivalent of HTTP 404
            throw new RpcException(new Status(
                StatusCode.NotFound,
                $"Product with ID '{request.Id}' not found"));
        }

        return Task.FromResult(product);
    }

    /// <summary>
    /// Unary RPC: CreateProduct
    ///
    /// Demonstrates how mTLS identity flows into business logic:
    /// The client certificate's Common Name (CN) is stored as "created_by"
    /// so we know which authenticated service created each product.
    /// </summary>
    public override Task<ProductResponse> CreateProduct(
        CreateProductRequest request,
        ServerCallContext context)
    {
        var clientCn = GetClientCommonName(context);
        _logger.LogInformation(
            "CreateProduct called by '{ClientCN}': {ProductName}",
            clientCn, request.Name);

        var product = new ProductResponse
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = request.Name,
            Description = request.Description,
            Price = request.Price,
            Category = request.Category,
            CreatedBy = clientCn  // Record WHO created this (from mTLS cert)
        };

        Products[product.Id] = product;
        return Task.FromResult(product);
    }

    /// <summary>
    /// Server Streaming RPC: ListProducts
    ///
    /// Flow: Client sends one request -> Server streams back multiple responses
    ///
    /// KEY DIFFERENCE from Unary:
    ///   - Return type is Task (not Task&lt;ProductResponse&gt;)
    ///   - We write to responseStream instead of returning a value
    ///   - Each WriteAsync sends one message to the client
    ///   - Client reads them one at a time using an async enumerator
    ///
    /// Use cases: search results, real-time feeds, paginated data
    /// </summary>
    public override async Task ListProducts(
        ListProductsRequest request,
        IServerStreamWriter<ProductResponse> responseStream,
        ServerCallContext context)
    {
        var clientCn = GetClientCommonName(context);
        _logger.LogInformation(
            "ListProducts called by '{ClientCN}', category filter: {Category}",
            clientCn, request.Category);

        var products = Products.Values.AsEnumerable();

        // Apply category filter if specified
        if (request.Category != ProductCategory.Unspecified)
        {
            products = products.Where(p => p.Category == request.Category);
        }

        // Apply page size limit
        var pageSize = request.PageSize > 0 ? request.PageSize : 10;
        products = products.Take(pageSize);

        foreach (var product in products)
        {
            // Check if the client has cancelled the request
            if (context.CancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("Client cancelled ListProducts stream");
                break;
            }

            // Write each product to the response stream
            await responseStream.WriteAsync(product);

            // Small delay to demonstrate streaming behavior
            await Task.Delay(100, context.CancellationToken);
        }

        _logger.LogInformation("ListProducts stream completed for '{ClientCN}'", clientCn);
    }

    /// <summary>
    /// Extract the Common Name (CN) from the client's mTLS certificate.
    ///
    /// HOW THIS WORKS:
    ///   1. Kestrel validates the client cert during TLS handshake
    ///   2. If valid, the cert is available via HttpContext.Connection.ClientCertificate
    ///   3. We extract the CN to identify which service/client is calling us
    ///
    /// This is the power of mTLS: identity is established at the transport layer,
    /// not via tokens/API keys that can be stolen or shared.
    /// </summary>
    private static string GetClientCommonName(ServerCallContext context)
    {
        var httpContext = context.GetHttpContext();
        var clientCert = httpContext.Connection.ClientCertificate;

        if (clientCert == null)
            return "unknown (no client certificate)";

        // Parse CN from the Subject string: "CN=grpc-client, OU=..., O=..."
        var subject = clientCert.Subject;
        var cn = subject.Split(',')
            .Select(s => s.Trim())
            .FirstOrDefault(s => s.StartsWith("CN=", StringComparison.OrdinalIgnoreCase));

        return cn?.Substring(3) ?? subject;
    }

    private static void SeedData()
    {
        var seeds = new[]
        {
            new ProductResponse { Id = "prod0001", Name = "Mechanical Keyboard", Description = "Cherry MX Blue switches, RGB backlit", Price = 149.99, Category = ProductCategory.Electronics, CreatedBy = "system" },
            new ProductResponse { Id = "prod0002", Name = "Clean Code", Description = "A Handbook of Agile Software Craftsmanship by Robert C. Martin", Price = 39.99, Category = ProductCategory.Books, CreatedBy = "system" },
            new ProductResponse { Id = "prod0003", Name = "Designing Data-Intensive Applications", Description = "By Martin Kleppmann - distributed systems bible", Price = 44.99, Category = ProductCategory.Books, CreatedBy = "system" },
            new ProductResponse { Id = "prod0004", Name = "USB-C Hub", Description = "7-in-1 hub with HDMI, USB-A, SD card reader", Price = 59.99, Category = ProductCategory.Electronics, CreatedBy = "system" },
        };

        foreach (var product in seeds)
        {
            Products[product.Id] = product;
        }
    }
}
