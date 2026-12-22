// © José Martínez - ITIA DIGITAL. All rights reserved.

using System.Reflection;
using ItiaMX.Api;
using ItiaMX.ArchitectureRules;
using ItiaMX.ArchitectureRules.Internal;
using ItiaMX.Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Billing.FiscalInventory.Architecture.Tests.Support;

/// <summary>
/// Maps endpoints with ASP.NET Core, or reads the routes a host mapped, and describes every route
/// as plain data, which is what a module does to feed <see cref="EndpointRules"/>.
/// </summary>
internal static class MappedRoutes
{
    /// <summary>
    /// Describes the routes a host mapped for the endpoints declared in one Api assembly. The
    /// endpoint of a route is the class that declares its route handler: the lambda written in
    /// <see cref="IEndpoint.Map"/>, which the compiler puts in a class nested in the endpoint.
    /// </summary>
    /// <param name="routes">Every endpoint the host mapped.</param>
    /// <param name="api">The Api assembly of a module.</param>
    /// <returns>One descriptor per route and HTTP method of the endpoints of that assembly.</returns>
    public static IReadOnlyList<EndpointDescriptor> OfHost(EndpointDataSource routes, Assembly api)
    {
        List<EndpointDescriptor> descriptors = [];

        foreach (RouteEndpoint route in routes.Endpoints.OfType<RouteEndpoint>())
        {
            // The health checks are mapped as a plain request delegate, without a route handler.
            if (route.Metadata.GetMetadata<MethodInfo>()?.DeclaringType is not { } declaringType)
            {
                continue;
            }

            Type endpointType = declaringType;

            while (endpointType.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false) && endpointType.DeclaringType is { } outer)
            {
                endpointType = outer;
            }

            if (endpointType.Assembly != api || !typeof(IEndpoint).IsAssignableFrom(endpointType))
            {
                continue;
            }

            foreach (string method in route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
            {
                descriptors.Add(EndpointDescriptor.Create(method, route.RoutePattern.RawText ?? string.Empty, endpointType) with { AllowsAnonymous = route.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null });
            }
        }

        return descriptors;
    }

}
