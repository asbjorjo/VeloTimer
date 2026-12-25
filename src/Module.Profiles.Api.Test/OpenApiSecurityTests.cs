using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;

namespace VeloTime.Module.Profiles.Api.Test;

/// <summary>The reference site shows which endpoints need sign-in from the document's security requirements.</summary>
public sealed class OpenApiSecurityTests
{
    [Fact]
    public async Task Document_marks_exactly_the_endpoints_that_require_authorization()
    {
        using var factory = new ProfilesApiFactory();
        var expected = factory.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items
            .SelectMany(group => group.Items)
            .Count(api => api.ActionDescriptor.EndpointMetadata.OfType<IAuthorizeData>().Any()
                && !api.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any());

        using var scope = factory.Services.CreateScope();
        var document = await scope.ServiceProvider.GetRequiredKeyedService<IOpenApiDocumentProvider>("v1").GetOpenApiDocumentAsync();
        var marked = document.Paths.SelectMany(path => path.Value.Operations!.Values).Count(operation => operation.Security is { Count: > 0 });

        Assert.True(expected > 0);
        Assert.Equal(expected, marked);
        Assert.Contains("Bearer", document.Components!.SecuritySchemes!.Keys);
    }
}
