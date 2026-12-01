using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WcsDemo.Infrastructure.Persistence;
using WcsDemoWebApi.Common;

namespace WcsDemoWebApi.Tests;

public sealed class StartupAndSecurityTests
{
    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public StubHttpMessageHandler(HttpStatusCode statusCode, string body)
            : this(_ => new HttpResponseMessage(statusCode) { Content = new StringContent(body) })
        {
        }

        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            return Task.FromResult(responder(request));
        }
    }

    [Fact]
    public async Task DatabaseInitializer_SkipsMigrationForInMemoryDatabase()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<WcsDbContext>(o => o.UseInMemoryDatabase($"init-{Guid.NewGuid():N}"));
        await using var sp = services.BuildServiceProvider();

        var migrated = await DatabaseInitializer.MigrateAsync(
            sp,
            maxRetries: 1,
            initialDelay: TimeSpan.FromMilliseconds(10));

        Assert.False(migrated);
    }

    [Fact]
    public void RuntimeSecurityValidator_RejectsPlaceholderKeyInProduction_AllowsInDevelopment()
    {
        var placeholder = RuntimeSecurityValidator.DefaultPlaceholderSigningKey;

        // Development 与 Testing 环境允许开发默认占位密钥
        RuntimeSecurityValidator.ValidateJwtSigningKey(placeholder, "Development");
        RuntimeSecurityValidator.ValidateJwtSigningKey(placeholder, "Testing");

        // Production / Staging 环境必须拒绝默认占位密钥、空密钥与过短密钥
        Assert.Throws<InvalidOperationException>(() =>
            RuntimeSecurityValidator.ValidateJwtSigningKey(placeholder, "Production"));
        Assert.Throws<InvalidOperationException>(() =>
            RuntimeSecurityValidator.ValidateJwtSigningKey(placeholder, "Staging"));
        Assert.Throws<InvalidOperationException>(() =>
            RuntimeSecurityValidator.ValidateJwtSigningKey("short-key", "Production"));
        Assert.Throws<InvalidOperationException>(() =>
            RuntimeSecurityValidator.ValidateJwtSigningKey("   ", "Development"));
        Assert.Throws<InvalidOperationException>(() =>
            RuntimeSecurityValidator.ValidateJwtSigningKey(null, "Production"));

        // Production 环境使用强密钥时校验通过
        RuntimeSecurityValidator.ValidateJwtSigningKey(
            "Prod-Strong-Signing-Key-With-More-Than-32-Bytes-2026!",
            "Production");
    }

    [Fact]
    public async Task HealthCheckProbe_ReturnsZeroOnHttp200AndOneOn503()
    {
        Assert.True(HealthCheckProbe.IsProbeCommand(["--healthcheck"]));
        Assert.False(HealthCheckProbe.IsProbeCommand(["--urls", "http://0.0.0.0:8080"]));
        Assert.False(HealthCheckProbe.IsProbeCommand([]));

        using var okHandler = new StubHttpMessageHandler(HttpStatusCode.OK, "Degraded");
        var okCode = await HealthCheckProbe.RunAsync(
            ["--healthcheck", "http://127.0.0.1:8080/health"],
            okHandler);
        Assert.Equal(0, okCode);
        Assert.Equal("http://127.0.0.1:8080/health", okHandler.LastRequestUri?.ToString());

        using var failHandler = new StubHttpMessageHandler(HttpStatusCode.ServiceUnavailable, "Unhealthy");
        var failCode = await HealthCheckProbe.RunAsync(["--healthcheck"], failHandler);
        Assert.Equal(1, failCode);
        Assert.Equal(HealthCheckProbe.DefaultHealthUrl, failHandler.LastRequestUri?.ToString());

        using var errorHandler = new StubHttpMessageHandler(_ => throw new HttpRequestException("connection refused"));
        var errorCode = await HealthCheckProbe.RunAsync(["--healthcheck"], errorHandler);
        Assert.Equal(1, errorCode);
    }

    [Fact]
    public async Task HealthEndpoint_ReturnsHttp200EvenWhenLayoutNotYetPublished()
    {
        using var factory = new WcsWebApiFactory(enableWcsEngine: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
