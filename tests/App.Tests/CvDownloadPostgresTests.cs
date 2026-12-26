using System.Security.Claims;
using App.Api.Endpoints;
using App.Core.Entities;
using App.Core.Interfaces;
using App.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace App.Tests;

/// <summary>
/// PostgreSQL-backed tests for the protected CV download endpoint
/// (owner access, foreign users, other-company recruiters, unknown files and path traversal).
/// </summary>
public class CvDownloadPostgresTests : IAsyncLifetime
{
    private readonly string _serverConn =
        Environment.GetEnvironmentVariable("TEST_POSTGRES")
        ?? "Host=localhost;Port=5432;Username=postgres;Password=postgres";

    private readonly FakeStorage _storage = new();
    private readonly Guid _jobId = Guid.NewGuid();
    private readonly Guid _owner = Guid.NewGuid();

    private string _dbName = "";
    private AppDbContext _db = null!;

    public async Task InitializeAsync()
    {
        _dbName = "app_cv_" + Guid.NewGuid().ToString("N");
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

        _db.Applications.Add(new Application(
            _jobId, _owner, "/api/applications/cv/owner.pdf",
            applicantName: "Nguyễn Văn An", applicantEmail: "an@example.test"));
        await _db.SaveChangesAsync();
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

    private sealed class FakeStorage : IFileStorageService
    {
        public string? LastRequested { get; private set; }

        public Task<string> SaveCvAsync(
            Stream fileStream, string originalFileName, string contentType,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<(Stream Stream, string ContentType, string FileName)?> GetCvAsync(
            string fileName, CancellationToken cancellationToken = default)
        {
            LastRequested = fileName;
            return Task.FromResult<(Stream, string, string)?>(
                fileName == "owner.pdf"
                    ? (new MemoryStream([1, 2, 3]), "application/pdf", fileName)
                    : null);
        }

        public Task<bool> DeleteCvAsync(string fileName, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static DefaultHttpContext CandidateContext(Guid userId)
    {
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(ClaimTypes.Role, "User"),
            ],
            "Test"));
        return context;
    }

    private static int Status(IResult result) =>
        ((IStatusCodeHttpResult)result).StatusCode ?? 200;

    private Task<IResult> Download(
        string fileName, HttpContext ctx, Guid? companyId = null) =>
        ApplicationEndpoints.DownloadCv(
            fileName,
            _db,
            _storage,
            ctx,
            companyId is null ? null : TestJobCompany.ForCompany(companyId.Value));

    [Fact]
    public async Task Owner_DownloadsTheFile()
    {
        var result = await Download("owner.pdf", CandidateContext(_owner));

        Assert.IsAssignableFrom<IFileHttpResult>(result);
        Assert.Equal("owner.pdf", _storage.LastRequested);
    }

    [Fact]
    public async Task AnotherCandidate_IsForbidden()
    {
        var result = await Download("owner.pdf", CandidateContext(Guid.NewGuid()));

        Assert.Equal(403, Status(result));
        Assert.Null(_storage.LastRequested);
    }

    [Fact]
    public async Task RecruiterOfTheOwningCompany_CanDownload()
    {
        var result = await Download(
            "owner.pdf", TestJobCompany.RecruiterContext(Guid.NewGuid(), TestJobCompany.CompanyId),
            TestJobCompany.CompanyId);

        Assert.IsAssignableFrom<IFileHttpResult>(result);
    }

    [Fact]
    public async Task RecruiterOfAnotherCompany_GetsNotFound()
    {
        var result = await Download(
            "owner.pdf", TestJobCompany.RecruiterContext(Guid.NewGuid(), TestJobCompany.OtherCompanyId),
            TestJobCompany.CompanyId);

        Assert.Equal(404, Status(result));
        Assert.Null(_storage.LastRequested);
    }

    [Fact]
    public async Task UnknownFile_IsNotFound()
    {
        var result = await Download("missing.pdf", CandidateContext(_owner));

        Assert.Equal(404, Status(result));
        Assert.Null(_storage.LastRequested);
    }

    [Fact]
    public async Task Traversal_IsReducedToTheBaseName()
    {
        var result = await Download("..\\..\\owner.pdf", CandidateContext(_owner));

        Assert.IsAssignableFrom<IFileHttpResult>(result);
        Assert.Equal("owner.pdf", _storage.LastRequested);

        var escape = await Download("../../etc/passwd", CandidateContext(_owner));
        Assert.Equal(404, Status(escape));
        Assert.Equal("owner.pdf", _storage.LastRequested);
    }
}
