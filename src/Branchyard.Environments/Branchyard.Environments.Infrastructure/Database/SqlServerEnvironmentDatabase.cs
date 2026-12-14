using System;
using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Environments.Application;
using Branchyard.Environments.Application.Database;
using Eolent.Kernel.Settings;
using Microsoft.Data.SqlClient;

namespace Branchyard.Environments.Infrastructure.Database;

/// <summary>The administrator connection of the shared database server (PRD D6).</summary>
/// <param name="ConnectionString">A connection string to the server's <c>master</c> database, with the administrator login.</param>
public sealed record SqlServerAdminOptions(string ConnectionString);

/// <summary>Where the administrator connection comes from; replaced in tests.</summary>
public interface ISqlServerAdminSource
{
    /// <summary>The options, or a <see cref="DatabaseAdminException"/> with <c>Environments.Database.NotConfigured</c> naming what is missing.</summary>
    Task<SqlServerAdminOptions> GetAsync(CancellationToken cancellationToken);
}

/// <summary>The settings module as the source of the administrator connection: an address, a login and its password (a secret setting).</summary>
public sealed class SettingsSqlServerAdminSource : ISqlServerAdminSource
{
    private readonly ISettings _settings;

    /// <summary>Creates the source.</summary>
    public SettingsSqlServerAdminSource(ISettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <inheritdoc />
    public async Task<SqlServerAdminOptions> GetAsync(CancellationToken cancellationToken)
    {
        var address = await Text(EnvironmentsSettings.DatabaseAddress, cancellationToken).ConfigureAwait(false);
        var user = await Text(EnvironmentsSettings.DatabaseAdminUser, cancellationToken).ConfigureAwait(false);
        var password = await Text(EnvironmentsSettings.DatabaseAdminPassword, cancellationToken).ConfigureAwait(false);
        if (address.Length == 0 || user.Length == 0 || password.Length == 0)
        {
            throw new DatabaseAdminException("Environments.Database.NotConfigured", "Set the settings " + EnvironmentsSettings.DatabaseAddress + ", " + EnvironmentsSettings.DatabaseAdminUser + " and " + EnvironmentsSettings.DatabaseAdminPassword + ".");
        }

        var builder = new SqlConnectionStringBuilder
        {
            DataSource = address,
            UserID = user,
            Password = password,
            InitialCatalog = "master",
            TrustServerCertificate = true,
            ConnectTimeout = 30,
            ApplicationName = "Branchyard",
        };
        return new SqlServerAdminOptions(builder.ConnectionString);
    }

    // The settings are tenant-scoped (module.json): read in the current tenant's context, never SettingContext.Global.
    private async Task<string> Text(string name, CancellationToken cancellationToken)
        => (await _settings.GetAsync<string>(name, null, cancellationToken).ConfigureAwait(false)).Trim();
}

/// <summary>
/// <see cref="IEnvironmentDatabase"/> for SQL Server (PRD D6). Every statement is built from identifiers and a password that were checked to be plain (letters, digits, underscore),
/// quoted with <c>QUOTENAME</c>, and run as one batch; nothing a person typed reaches it. Failures carry the server's message, which never holds the password the statements set.
/// </summary>
public sealed partial class SqlServerEnvironmentDatabase : IEnvironmentDatabase
{
    private readonly ISqlServerAdminSource _admin;

    /// <summary>Creates the adapter.</summary>
    public SqlServerEnvironmentDatabase(ISqlServerAdminSource admin)
    {
        ArgumentNullException.ThrowIfNull(admin);
        _admin = admin;
    }

    /// <inheritdoc />
    public async Task EnsureAsync(DatabaseSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        Plain(spec.Name, "database name");
        Plain(spec.Login, "login");
        Plain(spec.Password, "password");
        if (spec.Collation.Length > 0)
        {
            Plain(spec.Collation, "collation");
        }

        // Database and login first, then (in the database) the user and its owner role. EXEC takes a variable, not an expression, so each statement is built in @sql first.
        // The password is a literal made of letters and digits, so quoting it needs no escaping.
        var collate = spec.Collation.Length == 0 ? string.Empty : " + N' COLLATE " + spec.Collation + "'";
        var server = $"""
            DECLARE @sql nvarchar(max);
            IF DB_ID(@name) IS NULL
            BEGIN
                SET @sql = N'CREATE DATABASE ' + QUOTENAME(@name){collate};
                EXEC(@sql);
            END;
            IF SUSER_ID(@login) IS NULL
                SET @sql = N'CREATE LOGIN ' + QUOTENAME(@login) + N' WITH PASSWORD = ''{spec.Password}'', CHECK_POLICY = OFF';
            ELSE
                SET @sql = N'ALTER LOGIN ' + QUOTENAME(@login) + N' WITH PASSWORD = ''{spec.Password}''';
            EXEC(@sql);
            """;
        var inDatabase = """
            DECLARE @sql nvarchar(max);
            IF USER_ID(@login) IS NULL
            BEGIN
                SET @sql = N'CREATE USER ' + QUOTENAME(@login) + N' FOR LOGIN ' + QUOTENAME(@login);
                EXEC(@sql);
            END;
            SET @sql = N'ALTER ROLE db_owner ADD MEMBER ' + QUOTENAME(@login);
            EXEC(@sql);
            """;
        await RunAsync(spec.Name, spec.Login, server, inDatabase, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DropAsync(string name, string login, CancellationToken cancellationToken)
    {
        Plain(name, "database name");
        Plain(login, "login");
        var server = """
            DECLARE @sql nvarchar(max);
            IF DB_ID(@name) IS NOT NULL
            BEGIN
                SET @sql = N'ALTER DATABASE ' + QUOTENAME(@name) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(@name);
                EXEC(@sql);
            END;
            IF SUSER_ID(@login) IS NOT NULL
            BEGIN
                SET @sql = N'DROP LOGIN ' + QUOTENAME(@login);
                EXEC(@sql);
            END;
            """;
        await RunAsync(name, login, server, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task RunAsync(string name, string login, string serverBatch, string? databaseBatch, CancellationToken cancellationToken)
    {
        var options = await _admin.GetAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = new SqlConnection(options.ConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, serverBatch, name, login, cancellationToken).ConfigureAwait(false);
            if (databaseBatch is not null)
            {
                await connection.ChangeDatabaseAsync(name, cancellationToken).ConfigureAwait(false);
                await ExecuteAsync(connection, databaseBatch, name, login, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (SqlException failure)
        {
            throw new DatabaseAdminException("Environments.Database.Failed", "The database server refused: " + failure.Message, failure);
        }
        catch (InvalidOperationException failure)
        {
            throw new DatabaseAdminException("Environments.Database.Failed", "The database server cannot be used: " + failure.Message, failure);
        }
    }

    private static async Task ExecuteAsync(SqlConnection connection, string text, string name, string login, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = text;
        command.CommandTimeout = 120;
        command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 128) { Value = name });
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = login });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void Plain(string value, string what)
    {
        if (!PlainPattern().IsMatch(value))
        {
            throw new DatabaseAdminException("Environments.Database.Failed", string.Create(CultureInfo.InvariantCulture, $"The {what} is not made of letters, digits and underscores only."));
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9_]{1,128}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlainPattern();
}
