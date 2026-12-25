using System.Net;
using System.Text.Json;
using App.Api.Auth;
using App.Api.Endpoints;
using App.Core.Entities;
using App.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace App.Tests;

/// <summary>
/// PostgreSQL-backed test for the token-authenticated internal stats endpoint used by auth-svc.
/// Needs PostgreSQL: set TEST_POSTGRES or run one on localhost:5432.
/// </summary>
public class InternalStatsPostgresTests : IAsyncLifetime
{
    private const string Token = "test-internal-token";

    private readonly string _serverConn =
        Environment.GetEnvironmentVariable("TEST_POSTGRES")
        ?? "Host=localhost;Port=5432;Username=postgres;Password=postgres";

    private string _dbName = "";
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        _dbName = "app_stats_" + Guid.NewGuid().ToString("N");
        var maintenance = new NpgsqlConnectionStringBuilder(_serverConn) { Database = "postgres" };

        await using (var connection = new NpgsqlConnection(maintenance.ToString()))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{_dbName}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        var target = new NpgsqlConnectionStringBuilder(_serverConn) { Database = _dbName };
        _db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(target.ToString()).Options);
        await _db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();

        var maintenance = new NpgsqlConnectionStringBuilder(_serverConn) { Database = "postgres" };
        await using var connection = new NpgsqlConnection(maintenance.ToString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"DROP DATABASE IF EXISTS \"{_dbName}\" WITH (FORCE)", connection);
        await command.ExecuteNonQueryAsync();
    }

    private static Application NewApplication(ApplicationStatus status)
    {
        var application = new Application(Guid.NewGuid(), Guid.NewGuid(), "cv/test.pdf");
        typeof(Application).GetProperty(nameof(Application.Status))!.SetValue(application, status);
        return application;
    }

    private static IConfiguration BuildConfig(string? token) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [InternalStatsEndpoints.AuthCallerTokenKey] = token,
            })
            .Build();

    private static HttpContext Context(string authorization)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = authorization;
        return context;
    }

    [Fact]
    public async Task Stats_AreComputedOnPostgres()
    {
        _db.Applications.AddRange(
            NewApplication(ApplicationStatus.Pending),
            NewApplication(ApplicationStatus.Reviewed),
            NewApplication(ApplicationStatus.Accepted),
            NewApplication(ApplicationStatus.Rejected),
            NewApplication(ApplicationStatus.Rejected));
        await _db.SaveChangesAsync();

        var result = await InternalStatsEndpointInvoker.GetStats(
            Context($"Bearer {Token}"), _db, BuildConfig(Token), NullLoggerFactory.Instance);

        Assert.Equal(200, ((IStatusCodeHttpResult)result).StatusCode);

        var value = ((IValueHttpResult)result).Value;
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(
            value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var root = json.RootElement;

        Assert.Equal(5, root.GetProperty("total").GetInt32());
        Assert.Equal(1, root.GetProperty("pending").GetInt32());
        Assert.Equal(1, root.GetProperty("accepted").GetInt32());
        Assert.Equal(2, root.GetProperty("rejected").GetInt32());
        Assert.Equal(5, root.GetProperty("newThisMonth").GetInt32());
    }

    [Fact]
    public async Task Stats_WithoutToken_AreRejectedOnPostgres()
    {
        var result = await InternalStatsEndpointInvoker.GetStats(
            new DefaultHttpContext(), _db, BuildConfig(Token), NullLoggerFactory.Instance);

        Assert.Equal(401, ((IStatusCodeHttpResult)result).StatusCode);
    }
}
