using System.Text.Json.Nodes;

namespace VeloTime.Platform.Test.ApiContracts;

/// <summary>
/// The specifications in <c>api/specs</c> are the APIs' contracts and the clients are generated from them. These tests
/// hold each running host to its specification, through the document the host writes about itself when it is built.
/// </summary>
public sealed class ApiContractTests
{
    private static readonly string[] Names =
        [.. Directory.GetDirectories(Path.Combine(RepositoryRoot(), "src"), "Module.*.Api")
            .Select(path => Path.GetFileName(path).Split('.')[1]).Order(StringComparer.Ordinal)];

    public static TheoryData<string> Services { get; } = [.. Names];

    [Theory]
    [MemberData(nameof(Services))]
    public void Host_MatchesItsSpecification(string service)
    {
        var specification = Path.Combine(RepositoryRoot(), "api", "specs", $"{service.ToLowerInvariant()}.yaml");
        var host = Path.Combine(RepositoryRoot(), "artifacts", "openapi", $"VeloTime.Module.{service}.Api.json");
        Assert.True(File.Exists(specification), $"{specification} is missing: every API needs a specification.");
        Assert.True(File.Exists(host), $"{host} is missing: build src/Module.{service}.Api, which writes it.");

        var differences = OpenApiContract.Differences(OpenApiContract.Read(specification), OpenApiContract.Read(host));

        Assert.True(differences.Count == 0,
            $"The {service} API does not match api/specs/{service.ToLowerInvariant()}.yaml:\n{string.Join('\n', differences)}");
    }

    [Fact]
    public void EverySpecification_BelongsToAnApi() =>
        Assert.Equal(Names.Select(service => service.ToLowerInvariant()),
            Directory.GetFiles(Path.Combine(RepositoryRoot(), "api", "specs")).Select(Path.GetFileNameWithoutExtension)
                .Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("security", "paths > /things/{id} > get > security: in the specification, missing from the host")]
    [InlineData("operationId", "paths > /things/{id} > get > operationId: in the specification, missing from the host")]
    public void Differences_FindsWhatTheHostLacks(string keyword, string expected)
    {
        var host = Sample();
        host["paths"]!["/things/{id}"]!["get"]!.AsObject().Remove(keyword);

        Assert.Equal([expected], OpenApiContract.Differences(Sample(), host));
    }

    [Fact]
    public void Differences_FindsAChangedPropertyEvenWhenItIsNamedLikeAKeyword()
    {
        var host = Sample();
        host["components"]!["schemas"]!["Thing"]!["properties"]!["description"]!["type"] = "integer";

        Assert.Equal(["schemas > Thing > properties > description > type: the specification says \"string\", the host \"integer\""],
            OpenApiContract.Differences(Sample(), host));
    }

    [Fact]
    public void Differences_FindsAnExtraRouteAndAnExtraStatus()
    {
        var host = Sample();
        host["paths"]!["/hidden"] = new JsonObject();
        host["paths"]!["/things/{id}"]!["get"]!["responses"]!["409"] = new JsonObject { ["description"] = "Conflict" };

        Assert.Equal(["paths > /things/{id} > get > responses > 409: in the host, missing from the specification",
            "paths > /hidden: in the host, missing from the specification"], OpenApiContract.Differences(Sample(), host));
    }

    [Fact]
    public void Differences_FindsSecurityForTheWholeApi()
    {
        var specification = Sample();
        specification["security"] = JsonNode.Parse("""[{ "Bearer": [] }]""");

        Assert.Equal(["security for the whole API: the specification says [{\"Bearer\":[]}], the host []"],
            OpenApiContract.Differences(specification, Sample()));
    }

    [Fact]
    public void Differences_IgnoresProseOrderAndSharedResponses()
    {
        var host = Sample();
        var get = host["paths"]!["/things/{id}"]!["get"]!;
        get["summary"] = "Something else";
        get["parameters"] = new JsonArray([.. get["parameters"]!.AsArray().Reverse().Select(parameter => parameter!.DeepClone())]);
        get["responses"]!["404"] = new JsonObject { ["description"] = "Written out by the host" };
        host["components"]!.AsObject().Remove("responses");
        host["components"]!["schemas"]!["Thing"]!["required"] = new JsonArray("id", "description");

        Assert.Empty(OpenApiContract.Differences(Sample(), host));
    }

    private static JsonObject Sample() => (JsonObject)JsonNode.Parse("""
        {
          "paths": { "/things/{id}": { "get": {
            "operationId": "GetThing", "summary": "One thing", "security": [{ "Bearer": [] }],
            "parameters": [
              { "name": "id", "in": "path", "required": true, "schema": { "type": "string" } },
              { "name": "at", "in": "query", "required": false, "schema": { "type": "string" } }
            ],
            "responses": { "404": { "$ref": "#/components/responses/NotFound" } }
          } } },
          "components": {
            "responses": { "NotFound": { "description": "Not Found" } },
            "schemas": { "Thing": { "type": "object", "required": ["description", "id"],
              "properties": { "id": { "type": "string" }, "description": { "type": "string" } } } }
          }
        }
        """)!;

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VeloTimer.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("VeloTimer.sln not found above the test output.");
    }
}
