using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace CenterRuntime.Host;

public static class SimulationControlAccess
{
    public const int MinimumTokenLength = 32;
    public const int MaximumTokenLength = 256;

    public static void ValidateConfiguration(
        string listenUrl,
        string controlToken,
        bool allowNonLoopback)
    {
        if (!Uri.TryCreate(listenUrl, UriKind.Absolute, out var listen) ||
            listen.Scheme != Uri.UriSchemeHttp)
        {
            throw new ArgumentException("CPL_LISTEN_URL must be an absolute HTTP URL.");
        }
        if (controlToken.Length is < MinimumTokenLength or > MaximumTokenLength)
        {
            throw new ArgumentException(
                $"CPL_SIMULATION_CONTROL_TOKEN must contain between {MinimumTokenLength} and {MaximumTokenLength} characters.");
        }
        if (!listen.IsLoopback && !allowNonLoopback)
        {
            throw new InvalidOperationException(
                "A non-loopback simulation listener requires CPL_ALLOW_NON_LOOPBACK_SIMULATION=true.");
        }
    }

    public static bool IsAuthorized(string? authorizationHeader, string expectedToken)
    {
        if (!AuthenticationHeaderValue.TryParse(authorizationHeader, out var authorization) ||
            !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrEmpty(authorization.Parameter))
        {
            return false;
        }

        var expected = Encoding.UTF8.GetBytes(expectedToken);
        var provided = Encoding.UTF8.GetBytes(authorization.Parameter);
        return expected.Length == provided.Length &&
            CryptographicOperations.FixedTimeEquals(expected, provided);
    }
}

internal sealed class SimulationControlEndpointFilter(string expectedToken) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var request = context.HttpContext.Request;
        if (!SimulationControlAccess.IsAuthorized(request.Headers.Authorization, expectedToken))
        {
            context.HttpContext.Response.Headers.WWWAuthenticate = "Bearer";
            return Results.Unauthorized();
        }

        return await next(context).ConfigureAwait(false);
    }
}
