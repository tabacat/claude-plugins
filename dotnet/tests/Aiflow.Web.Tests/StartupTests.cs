using System.Net;
using Aiflow.Server.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests;

public sealed class StartupTests : IDisposable
{
    private readonly AiflowFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Healthz_returns_200_with_fresh_database()
    {
        var response = await _factory.CreateClient().GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public void Migration_creates_all_tables_and_history()
    {
        _ = _factory.CreateClient();

        using var connection = new SqliteConnection($"Data Source={_factory.DbPath};Pooling=False");
        connection.Open();

        var tables = Query(connection, "SELECT name FROM sqlite_master WHERE type = 'table'");
        foreach (var table in new[] { "Nodes", "Tokens", "Snapshots", "Commands", "Audit" })
        {
            Assert.Contains(table, tables);
        }

        var migrations = Query(connection, "SELECT MigrationId FROM \"__EFMigrationsHistory\"");
        Assert.Contains(migrations, m => m.EndsWith("_Initial", StringComparison.Ordinal));
    }

    [Fact]
    public void Model_has_no_pending_changes()
    {
        _ = _factory.CreateClient();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AiflowDbContext>();

        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Theory]
    [InlineData("Oidc:Authority", "", "Oidc:Authority")]
    [InlineData("Oidc:Authority", "http://auth.test", "Oidc:Authority")]
    [InlineData("Oidc:ClientId", "", "Oidc:ClientId")]
    [InlineData("Oidc:ClientSecretFile", "", "Oidc:ClientSecretFile")]
    [InlineData("Oidc:ClientSecretFile", "/no/such/dir/secret", "Oidc:ClientSecretFile")]
    [InlineData("Oidc:AllowedGroups", " , ", "Oidc:AllowedGroups")]
    public void Start_fails_without_valid_oidc_settings(string key, string value, string expected)
    {
        using var factory = new AiflowFactory(new Dictionary<string, string> { [key] = value });

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(expected, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Start_fails_with_empty_secret_file()
    {
        using var factory = new AiflowFactory();
        File.WriteAllText(factory.SecretPath, " \n");

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("is empty", error.ToString(), StringComparison.Ordinal);
    }

    private static List<string> Query(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }
}
