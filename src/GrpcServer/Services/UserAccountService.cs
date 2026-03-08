using Grpc.Core;
using Google.Protobuf.WellKnownTypes;
using GrpcServices.UserAccount;
using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;

namespace GrpcServer.Services;

/// <summary>
/// Implementation of the UserAccount gRPC service.
///
/// KEY CONCEPTS DEMONSTRATED:
///   - mTLS certificate inspection for caller identity (WhoAmI)
///   - Using Google.Protobuf.WellKnownTypes.Timestamp for dates
///   - Recording certificate identity alongside business data
///   - Proper gRPC error handling with status codes
/// </summary>
public class UserAccountService : UserAccount.UserAccountBase
{
    private readonly ILogger<UserAccountService> _logger;

    private static readonly ConcurrentDictionary<string, UserResponse> Users = new();

    public UserAccountService(ILogger<UserAccountService> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// GetUser: Simple lookup by ID.
    ///
    /// gRPC Status Codes (commonly used):
    ///   OK             - Success (default)
    ///   NOT_FOUND      - Resource doesn't exist (HTTP 404)
    ///   INVALID_ARGUMENT - Bad input (HTTP 400)
    ///   PERMISSION_DENIED - Not allowed (HTTP 403)
    ///   UNAUTHENTICATED  - No/invalid credentials (HTTP 401)
    ///   INTERNAL        - Server error (HTTP 500)
    /// </summary>
    public override Task<UserResponse> GetUser(
        GetUserRequest request,
        ServerCallContext context)
    {
        var clientCn = GetClientCertInfo(context).CommonName;
        _logger.LogInformation("GetUser called by '{ClientCN}' for user '{UserId}'",
            clientCn, request.Id);

        if (string.IsNullOrEmpty(request.Id))
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "User ID is required"));
        }

        if (!Users.TryGetValue(request.Id, out var user))
        {
            throw new RpcException(new Status(
                StatusCode.NotFound,
                $"User with ID '{request.Id}' not found"));
        }

        return Task.FromResult(user);
    }

    /// <summary>
    /// CreateUser: Creates a new user, recording the mTLS client identity.
    ///
    /// This demonstrates a key mTLS pattern:
    ///   The transport layer (TLS) authenticates the caller.
    ///   The application layer records that identity for audit/tracing.
    ///   No API keys, no JWT tokens, no OAuth dance needed.
    /// </summary>
    public override Task<UserResponse> CreateUser(
        CreateUserRequest request,
        ServerCallContext context)
    {
        var certInfo = GetClientCertInfo(context);
        _logger.LogInformation(
            "CreateUser called by '{ClientCN}': username={Username}, email={Email}",
            certInfo.CommonName, request.Username, request.Email);

        if (string.IsNullOrEmpty(request.Username))
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "Username is required"));
        }

        var user = new UserResponse
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Username = request.Username,
            Email = request.Email,
            Role = request.Role == UserRole.Unspecified ? UserRole.Member : request.Role,
            CreatedAt = Timestamp.FromDateTime(DateTime.UtcNow),
            CreatedByCertificate = certInfo.CommonName
        };

        Users[user.Id] = user;

        _logger.LogInformation("User '{UserId}' created by certificate '{CertCN}'",
            user.Id, certInfo.CommonName);

        return Task.FromResult(user);
    }

    /// <summary>
    /// WhoAmI: Returns the caller's identity as seen by the server.
    ///
    /// THIS IS THE KEY mTLS DEMONSTRATION METHOD.
    ///
    /// It shows exactly what the server knows about the client based purely
    /// on the TLS handshake - no application-level auth needed.
    ///
    /// In production, this pattern is used for:
    ///   - Service-to-service authentication in microservices
    ///   - Zero-trust network architectures
    ///   - Audit logging of which service performed which action
    /// </summary>
    public override Task<CallerIdentityResponse> WhoAmI(
        WhoAmIRequest request,
        ServerCallContext context)
    {
        var certInfo = GetClientCertInfo(context);

        _logger.LogInformation("WhoAmI called - Client identified as: {Subject}",
            certInfo.Subject);

        return Task.FromResult(new CallerIdentityResponse
        {
            CertificateSubject = certInfo.Subject,
            CommonName = certInfo.CommonName,
            CertificateThumbprint = certInfo.Thumbprint,
            IsAuthenticated = certInfo.IsAuthenticated
        });
    }

    /// <summary>
    /// Extract detailed certificate information from the mTLS connection.
    ///
    /// ARCHITECTURE NOTE:
    ///   In a production system, you'd extract this into middleware or an
    ///   interceptor (gRPC's equivalent of middleware) so every service
    ///   method has access to caller identity without repeating this code.
    /// </summary>
    private static ClientCertInfo GetClientCertInfo(ServerCallContext context)
    {
        var httpContext = context.GetHttpContext();
        var clientCert = httpContext.Connection.ClientCertificate;

        if (clientCert == null)
        {
            return new ClientCertInfo
            {
                Subject = "none",
                CommonName = "anonymous",
                Thumbprint = "none",
                IsAuthenticated = false
            };
        }

        var cn = clientCert.Subject.Split(',')
            .Select(s => s.Trim())
            .FirstOrDefault(s => s.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
            ?.Substring(3) ?? clientCert.Subject;

        return new ClientCertInfo
        {
            Subject = clientCert.Subject,
            CommonName = cn,
            Thumbprint = clientCert.Thumbprint,
            IsAuthenticated = true
        };
    }

    private record ClientCertInfo
    {
        public required string Subject { get; init; }
        public required string CommonName { get; init; }
        public required string Thumbprint { get; init; }
        public required bool IsAuthenticated { get; init; }
    }
}
