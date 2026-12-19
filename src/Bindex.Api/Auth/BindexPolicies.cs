using Bindex.Data.Store;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Metadata;

namespace Bindex.Api.Auth;

/// <summary>Authorisation policies. Every role can read; the other policies add to that.</summary>
public static class BindexPolicies
{
    public const string Read = "bindex.read";
    public const string Map = "bindex.map";
    public const string Audit = "bindex.audit";
    public const string Admin = "bindex.admin";

    public static void Register(AuthorizationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.AddPolicy(Read, p => p.RequireAuthenticatedUser());
        options.AddPolicy(Map, p => p.RequireRole(nameof(PlatformRole.Admin), nameof(PlatformRole.Mapper)));
        options.AddPolicy(Audit, p => p.RequireRole(nameof(PlatformRole.Admin), nameof(PlatformRole.Auditor)));
        options.AddPolicy(Admin, p => p.RequireRole(nameof(PlatformRole.Admin)));
    }

    /// <summary>
    /// Safe by default: every endpoint in the group needs a signed-in user, and every endpoint that is not a
    /// GET or HEAD also needs the <see cref="Map"/> policy unless it declares a stricter one itself.
    /// </summary>
    public static TBuilder RequireReadAndMapperForWrites<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireAuthorization(Read);
        builder.Add(endpoint =>
        {
            var methods = endpoint.Metadata.OfType<IHttpMethodMetadata>().SelectMany(m => m.HttpMethods);
            if (methods.Any(m => m is not ("GET" or "HEAD")))
            {
                endpoint.Metadata.Add(new AuthorizeAttribute(Map));
            }
        });
        return builder;
    }
}
