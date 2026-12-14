using System;
using System.Threading;
using System.Threading.Tasks;

namespace Branchyard.Environments.Application.Database;

/// <summary>The database and login an environment gets before its first deployment (PRD D6).</summary>
/// <param name="Name">The database name, from the template's pattern with the host name in place of <c>{{env}}</c>.</param>
/// <param name="Login">The environment's own login: it owns this database and nothing else.</param>
/// <param name="Password">The login's password, a generated secret (PRD D5).</param>
/// <param name="Collation">The collation of a new database, or empty for the server's default.</param>
public sealed record DatabaseSpec(string Name, string Login, string Password, string Collation);

/// <summary>A refusal or failure of the database server: a stable code and a text that never holds a password.</summary>
public sealed class DatabaseAdminException : Exception
{
    /// <summary>Creates the exception.</summary>
    public DatabaseAdminException(string code, string message)
        : base(message) => Code = code;

    /// <summary>Creates the exception with the default code.</summary>
    public DatabaseAdminException()
        : this("Environments.Database.Failed", "The database server failed.")
    {
    }

    /// <summary>Creates the exception with the default code.</summary>
    public DatabaseAdminException(string message)
        : this("Environments.Database.Failed", message)
    {
    }

    /// <summary>Creates the exception with the default code.</summary>
    public DatabaseAdminException(string message, Exception innerException)
        : base(message, innerException) => Code = "Environments.Database.Failed";

    /// <summary>Creates the exception with a code and the failure that caused it.</summary>
    public DatabaseAdminException(string code, string message, Exception innerException)
        : base(message, innerException) => Code = code;

    /// <summary>A stable code, <c>Environments.Database.NotConfigured</c> when a setting is missing.</summary>
    public string Code { get; } = "Environments.Database.Failed";
}

/// <summary>
/// What Branchyard does at the shared database server (PRD D6; the server's administrator login stays in Branchyard, never in a rendered file). Both calls are safe to repeat:
/// an interrupted deployment or destroy runs them again.
/// </summary>
public interface IEnvironmentDatabase
{
    /// <summary>Makes the database and the login exist, sets the login's password and makes it the owner of that database only.</summary>
    /// <exception cref="DatabaseAdminException">The server refused or cannot be reached.</exception>
    Task EnsureAsync(DatabaseSpec spec, CancellationToken cancellationToken);

    /// <summary>Drops the database and the login; one that does not exist is not an error.</summary>
    /// <exception cref="DatabaseAdminException">The server refused or cannot be reached.</exception>
    Task DropAsync(string name, string login, CancellationToken cancellationToken);
}

/// <summary>Where environments find the database server, as seen from their containers.</summary>
/// <param name="Server">The server address for a connection string, for example <c>sqlserver,1433</c>.</param>
/// <param name="Network">The Docker network that reaches the server; components that use the database join it.</param>
public sealed record DatabaseSettings(string Server, string Network);
