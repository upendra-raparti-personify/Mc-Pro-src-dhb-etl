using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using System.Reflection;
using System.Text.Json;
using MCProHistoryMigration.API;
using MCProHistoryMigration.API.Controllers;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigrations.UnitTests.ApiTests.Authorization;

public class ApiKeyAuthorizeTests
{
    private sealed class ActionExecutionTracker
    {
        public bool Executed { get; set; }
    }

    private static IServiceProvider CreateServiceProviderWithApiKeyOptions(ApiKeyOptions options)
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<ApiKeyOptions>>(Options.Create(options));
        return services.BuildServiceProvider();
    }

    private static ActionExecutingContext CreateActionExecutingContext(IServiceProvider services, IHeaderDictionary? requestHeaders = null)
    {
        // Arrange
        var httpContext = new DefaultHttpContext
        {
            RequestServices = services
        };

        if (requestHeaders != null)
        {
            foreach (var kvp in requestHeaders)
            {
                httpContext.Request.Headers[kvp.Key] = kvp.Value;
            }
        }

        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());

        return new ActionExecutingContext(
            actionContext,
            filters: new List<IFilterMetadata>(),
            actionArguments: new Dictionary<string, object?>(),
            controller: new object());
    }

    private static ActionExecutionDelegate CreateNextDelegate(ActionExecutionTracker tracker)
    {
        // Arrange
        return () =>
        {
            tracker.Executed = true;

            var executedContext = new ActionExecutedContext(
                new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()),
                new List<IFilterMetadata>(),
                new object())
            {
                Result = new OkResult()
            };

            return Task.FromResult(executedContext);
        };
    }

    private static ApiKeyOptions LoadApiKeyOptionsFromAppSettingsDevelopment()
    {
        // Arrange
        // Prefer the repo's src/appsettings.Development.json since src/appsettings.json is blank for ApiKeys.
        var appSettingsPath = FindFileUpTree("src", "appsettings.Development.json");
        var json = File.ReadAllText(appSettingsPath);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (!root.TryGetProperty("ApiKeys", out var apiKeysElement) ||
            !apiKeysElement.TryGetProperty("Keys", out var keysElement) ||
            keysElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("ApiKeys:Keys section was not found in appsettings.Development.json");
        }

        var options = new ApiKeyOptions();

        foreach (var entryElement in keysElement.EnumerateArray())
        {
            var entry = new ApiKeyEntry
            {
                Name = entryElement.TryGetProperty("Name", out var nameEl) ? nameEl.GetString() : null,
                Key = entryElement.TryGetProperty("Key", out var keyEl) ? (keyEl.GetString() ?? string.Empty) : string.Empty,
                Permissions = entryElement.TryGetProperty("Permissions", out var permEl) && permEl.ValueKind == JsonValueKind.Array
                    ? permEl.EnumerateArray().Select(p => p.GetString() ?? string.Empty).Where(p => !string.IsNullOrWhiteSpace(p)).ToList()
                    : new List<string>()
            };

            options.Keys.Add(entry);
        }

        return options;
    }

    private static string FindFileUpTree(string requiredDirectoryName, string fileName)
    {
        // Arrange
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            var requiredDir = Path.Combine(current.FullName, requiredDirectoryName);
            var candidate = Path.Combine(requiredDir, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException($"Could not find {requiredDirectoryName}/{fileName} by walking up from {AppContext.BaseDirectory}");
    }

    private static string GetConfiguredApiKeyByNameOrThrow(ApiKeyOptions options, string name)
    {
        // Arrange
        var entry = options.Keys.FirstOrDefault(k => string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase));
        if (entry == null || string.IsNullOrWhiteSpace(entry.Key))
        {
            throw new InvalidOperationException($"Api key named '{name}' was not found (or has empty Key) in appsettings.Development.json");
        }

        return entry.Key;
    }

    [Fact]
    public async Task MissingApiKeyHeader_ShouldBeUnauthorized()
    {
        // Arrange
        var apiKeyOptions = LoadApiKeyOptionsFromAppSettingsDevelopment();
        var services = CreateServiceProviderWithApiKeyOptions(apiKeyOptions);

        var context = CreateActionExecutingContext(services);
        var attribute = new ApiKeyAuthorizeAttribute("initiate");
        var tracker = new ActionExecutionTracker();
        var next = CreateNextDelegate(tracker);

        // Act
        await attribute.OnActionExecutionAsync(context, next);

        // Assert
        Assert.False(tracker.Executed);
        var unauthorized = Assert.IsType<UnauthorizedObjectResult>(context.Result);
        Assert.Equal("Missing X-API-KEY header", unauthorized.Value);
    }

    [Fact]
    public async Task InvalidApiKey_ShouldBeUnauthorized()
    {
        // Arrange
        var apiKeyOptions = LoadApiKeyOptionsFromAppSettingsDevelopment();
        var services = CreateServiceProviderWithApiKeyOptions(apiKeyOptions);

        var requestHeaders = new HeaderDictionary
        {
            [ApiKeyAuthorizeAttribute.HeaderName] = "definitely-not-a-real-key"
        };

        var context = CreateActionExecutingContext(services, requestHeaders);
        var attribute = new ApiKeyAuthorizeAttribute("initiate");
        var tracker = new ActionExecutionTracker();
        var next = CreateNextDelegate(tracker);

        // Act
        await attribute.OnActionExecutionAsync(context, next);

        // Assert
        Assert.False(tracker.Executed);
        var unauthorized = Assert.IsType<UnauthorizedObjectResult>(context.Result);
        Assert.Equal("Invalid API key", unauthorized.Value);
    }

    [Fact]
    public async Task ValidApiKey_WithoutPermission_ShouldBeForbidden()
    {
        // Arrange
        var apiKeyOptions = LoadApiKeyOptionsFromAppSettingsDevelopment();
        var ymAdminKey = GetConfiguredApiKeyByNameOrThrow(apiKeyOptions, "YmAdmin");
        var services = CreateServiceProviderWithApiKeyOptions(apiKeyOptions);

        var requestHeaders = new HeaderDictionary
        {
            [ApiKeyAuthorizeAttribute.HeaderName] = ymAdminKey
        };

        var context = CreateActionExecutingContext(services, requestHeaders);
        var attribute = new ApiKeyAuthorizeAttribute("some-nonexistent-permission");
        var tracker = new ActionExecutionTracker();
        var next = CreateNextDelegate(tracker);

        // Act
        await attribute.OnActionExecutionAsync(context, next);

        // Assert
        Assert.False(tracker.Executed);
        Assert.IsType<ForbidResult>(context.Result);
    }

    [Fact]
    public async Task ValidApiKey_WithPermission_ShouldSucceed()
    {
        // Arrange
        var apiKeyOptions = LoadApiKeyOptionsFromAppSettingsDevelopment();
        var ymAdminKey = GetConfiguredApiKeyByNameOrThrow(apiKeyOptions, "YmAdmin");
        var services = CreateServiceProviderWithApiKeyOptions(apiKeyOptions);

        var requestHeaders = new HeaderDictionary
        {
            [ApiKeyAuthorizeAttribute.HeaderName] = ymAdminKey
        };

        var context = CreateActionExecutingContext(services, requestHeaders);
        var attribute = new ApiKeyAuthorizeAttribute("initiate");
        var tracker = new ActionExecutionTracker();
        var next = CreateNextDelegate(tracker);

        // Act
        await attribute.OnActionExecutionAsync(context, next);

        // Assert
        Assert.True(tracker.Executed);
        Assert.Null(context.Result);
    }

    [Fact]
    public void Controllers_ShouldHaveApiKeyAuthorizeInitiate_OnUpdatedActions()
    {
        // Arrange
        static string? GetRequiredPermission(ApiKeyAuthorizeAttribute attr)
        {
            var field = typeof(ApiKeyAuthorizeAttribute)
                .GetField("_requiredPermission", BindingFlags.Instance | BindingFlags.NonPublic);
            return field?.GetValue(attr) as string;
        }

        var clientInitiate = typeof(ClientMigrationController).GetMethod(nameof(ClientMigrationController.Initiate))!;
        var clientInitiateById = typeof(ClientMigrationController).GetMethod(nameof(ClientMigrationController.InitiateByIdAsync))!;
        var getActive = typeof(MigrationsController).GetMethod(nameof(MigrationsController.GetActiveMigrations))!;
        var getStatus = typeof(MigrationsController).GetMethod(nameof(MigrationsController.GetMigrationStatus))!;

        // Act
        var methods = new[] { clientInitiate, clientInitiateById, getActive, getStatus };
        var attrs = methods.Select(m => m.GetCustomAttributes(typeof(ApiKeyAuthorizeAttribute), inherit: true)
                .Cast<ApiKeyAuthorizeAttribute>()
                .SingleOrDefault())
            .ToList();

        // Assert
        Assert.All(attrs, a => Assert.NotNull(a));
        Assert.All(attrs, a => Assert.Equal("initiate", GetRequiredPermission(a!)));
    }
}
