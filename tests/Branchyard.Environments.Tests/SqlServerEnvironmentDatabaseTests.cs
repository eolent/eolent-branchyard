using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application.Database;
using Branchyard.Environments.Infrastructure.Database;
using Microsoft.Data.SqlClient;

namespace Branchyard.Environments.Tests;

/// <summary>A test that needs a real SQL Server: it runs when <c>BRANCHYARD_TEST_SQLSERVER</c> holds an administrator connection string (CI starts a server for it), and is skipped otherwise.</summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    /// <summary>The variable that holds the administrator connection string.</summary>
    public const string Variable = "BRANCHYARD_TEST_SQLSERVER";

    /// <summary>Creates the attribute.</summary>
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = "Set " + Variable + " to an administrator connection string of a SQL Server to run this test.";
        }
    }
}

/// <summary>The SQL Server adapter against a real server (PRD D6): the statements are the thing under test, so nothing here is replaced.</summary>
public sealed class SqlServerEnvironmentDatabaseTests
{
    private sealed class Source(string connectionString) : ISqlServerAdminSource
    {
        public Task<SqlServerAdminOptions> GetAsync(CancellationToken cancellationToken) => Task.FromResult(new SqlServerAdminOptions(connectionString));
    }

    private static string AdminConnection => System.Environment.GetEnvironmentVariable(SqlServerFactAttribute.Variable)!;

    private static SqlServerEnvironmentDatabase Adapter() => new(new Source(AdminConnection));

    private static string Unique() => "t" + Guid.NewGuid().ToString("N")[..10];

    private static DatabaseSpec Spec(string host, string password = "Aa1passwordOne", string collation = "") => new("shop_" + host, "by_" + host, password, collation);

    private static string LoginConnection(DatabaseSpec spec, string? database = null)
        => new SqlConnectionStringBuilder(AdminConnection) { UserID = spec.Login, Password = spec.Password, InitialCatalog = database ?? spec.Name }.ConnectionString;

    private static async Task<object?> ScalarAsync(string connection, string sql)
    {
        await using var c = new SqlConnection(connection);
        await c.OpenAsync();
        await using var command = c.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    private static async Task<bool> CanConnectAsync(string connection)
    {
        try
        {
            await using var c = new SqlConnection(connection);
            await c.OpenAsync();
            return true;
        }
        catch (SqlException)
        {
            return false;
        }
    }

    [SqlServerFact]
    [Trait("requirement", "D6")]
    public async Task The_login_owns_its_own_database_and_can_build_a_schema_in_it()
    {
        var spec = Spec(Unique());
        try
        {
            await Adapter().EnsureAsync(spec, CancellationToken.None);

            await ScalarAsync(LoginConnection(spec), "CREATE TABLE dbo.Probe (Id int); INSERT dbo.Probe VALUES (7); SELECT 1");
            Assert.Equal(7, await ScalarAsync(LoginConnection(spec), "SELECT Id FROM dbo.Probe"));
            Assert.Equal(1, await ScalarAsync(LoginConnection(spec), "SELECT IS_MEMBER('db_owner')"));
        }
        finally
        {
            await Adapter().DropAsync(spec.Name, spec.Login, CancellationToken.None);
        }
    }

    [SqlServerFact]
    [Trait("requirement", "D6")]
    public async Task One_environments_login_cannot_open_another_environments_database()
    {
        var a = Spec(Unique());
        var b = Spec(Unique());
        try
        {
            await Adapter().EnsureAsync(a, CancellationToken.None);
            await Adapter().EnsureAsync(b, CancellationToken.None);

            Assert.False(await CanConnectAsync(LoginConnection(a, b.Name)));
            Assert.False(await CanConnectAsync(LoginConnection(b, a.Name)));
            Assert.True(await CanConnectAsync(LoginConnection(a)));
        }
        finally
        {
            await Adapter().DropAsync(a.Name, a.Login, CancellationToken.None);
            await Adapter().DropAsync(b.Name, b.Login, CancellationToken.None);
        }
    }

    [SqlServerFact]
    [Trait("requirement", "D6")]
    public async Task Making_it_again_is_safe_and_sets_the_new_password()
    {
        var host = Unique();
        var first = Spec(host, "Aa1passwordOne");
        var second = Spec(host, "Aa1passwordTwo");
        try
        {
            await Adapter().EnsureAsync(first, CancellationToken.None);
            await ScalarAsync(LoginConnection(first), "CREATE TABLE dbo.Keep (Id int); SELECT 1");

            await Adapter().EnsureAsync(second, CancellationToken.None);
            SqlConnection.ClearAllPools(); // a pooled connection made with the old password would still be open

            Assert.True(await CanConnectAsync(LoginConnection(second)));
            Assert.False(await CanConnectAsync(LoginConnection(first)));
            Assert.Equal(1, await ScalarAsync(LoginConnection(second), "SELECT COUNT(*) FROM sys.tables WHERE name = 'Keep'"));
        }
        finally
        {
            await Adapter().DropAsync(first.Name, first.Login, CancellationToken.None);
        }
    }

    [SqlServerFact]
    [Trait("requirement", "D6")]
    public async Task The_collation_of_a_new_database_is_the_one_asked_for()
    {
        var spec = Spec(Unique(), collation: "Czech_CI_AS");
        try
        {
            await Adapter().EnsureAsync(spec, CancellationToken.None);

            Assert.Equal("Czech_CI_AS", await ScalarAsync(AdminConnection, $"SELECT CONVERT(nvarchar(128), DATABASEPROPERTYEX('{spec.Name}', 'Collation'))"));
        }
        finally
        {
            await Adapter().DropAsync(spec.Name, spec.Login, CancellationToken.None);
        }
    }

    [SqlServerFact]
    [Trait("requirement", "D6")]
    public async Task Dropping_removes_the_database_and_the_login_even_while_it_is_connected_and_repeats_safely()
    {
        var spec = Spec(Unique());
        await Adapter().EnsureAsync(spec, CancellationToken.None);
        await using var open = new SqlConnection(LoginConnection(spec));
        await open.OpenAsync();

        await Adapter().DropAsync(spec.Name, spec.Login, CancellationToken.None);
        await Adapter().DropAsync(spec.Name, spec.Login, CancellationToken.None);

        Assert.Equal(0, await ScalarAsync(AdminConnection, $"SELECT COUNT(*) FROM sys.databases WHERE name = '{spec.Name}'"));
        Assert.Equal(0, await ScalarAsync(AdminConnection, $"SELECT COUNT(*) FROM sys.server_principals WHERE name = '{spec.Login}'"));
    }

    [SqlServerFact]
    [Trait("requirement", "D6")]
    public async Task A_name_or_password_that_is_not_plain_is_refused_before_anything_is_sent()
    {
        var host = Unique();
        var good = Spec(host);
        var bad = new List<DatabaseSpec>
        {
            good with { Name = "x]; DROP DATABASE master;--" },
            good with { Login = "a b" },
            good with { Password = "p'; DROP LOGIN sa;--" },
            good with { Collation = "x; y" },
        };
        foreach (var spec in bad)
        {
            await Assert.ThrowsAsync<DatabaseAdminException>(() => Adapter().EnsureAsync(spec, CancellationToken.None));
        }

        await Assert.ThrowsAsync<DatabaseAdminException>(() => Adapter().DropAsync("a;b", "ok", CancellationToken.None));
        Assert.Equal(0, await ScalarAsync(AdminConnection, $"SELECT COUNT(*) FROM sys.databases WHERE name = 'shop_{host}'"));
    }

    [SqlServerFact]
    [Trait("requirement", "D6")]
    public async Task A_server_that_cannot_be_reached_is_a_database_admin_failure_without_the_password()
    {
        var spec = Spec(Unique());
        var unreachable = new SqlServerEnvironmentDatabase(new Source(new SqlConnectionStringBuilder(AdminConnection) { DataSource = "127.0.0.1,1", ConnectTimeout = 2 }.ConnectionString));

        var failure = await Assert.ThrowsAsync<DatabaseAdminException>(() => unreachable.EnsureAsync(spec, CancellationToken.None));

        Assert.DoesNotContain(spec.Password, failure.Message, StringComparison.Ordinal);
    }
}
