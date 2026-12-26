using App.Api.Services;
using App.Infrastructure.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace App.Tests;

/// <summary>
/// Same host as <see cref="ApplicationApiFactory"/>, but the database is a throwaway
/// PostgreSQL database (TEST_POSTGRES or localhost:5432) instead of the in-memory provider,
/// so endpoint tests exercise the real Npgsql model and migrations.
/// </summary>
public sealed class PostgresApplicationApiFactory : ApplicationApiFactory
{
    private readonly string _dbName = "app_api_pg_" + Guid.NewGuid().ToString("N");
    private readonly string _server =
        Environment.GetEnvironmentVariable("TEST_POSTGRES")
        ?? "Host=localhost;Port=5432;Username=postgres;Password=postgres";

    public FakeNotif Notif { get; } = new();

    public string ConnectionString =>
        new NpgsqlConnectionStringBuilder(_server) { Database = _dbName }.ToString();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options => options.UseNpgsql(ConnectionString));

            services.RemoveAll<NotifEmailClient>();
            services.AddSingleton(_ => new NotifEmailClient(
                new HttpClient(Notif),
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["NOTIF_SERVICE_URL"] = "https://notif.test",
                    ["NOTIF_INTERNAL_TOKEN"] = "test-notif-token",
                }).Build(),
                NullLogger<NotifEmailClient>.Instance));
        });
    }

    public async Task InitializeAsync()
    {
        var maintenance = new NpgsqlConnectionStringBuilder(_server) { Database = "postgres" };
        await using (var connection = new NpgsqlConnection(maintenance.ToString()))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{_dbName}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;

        var maintenance = new NpgsqlConnectionStringBuilder(_server) { Database = "postgres" };
        using var connection = new NpgsqlConnection(maintenance.ToString());
        connection.Open();
        using var command = new NpgsqlCommand(
            $"DROP DATABASE IF EXISTS \"{_dbName}\" WITH (FORCE)", connection);
        command.ExecuteNonQuery();
    }
}
