using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Branchyard.Sources.Application;
using Branchyard.Sources.Domain;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Branchyard.Sources.Tests;

public sealed class FakeCodeHost : ICodeHostClient
{
    public CodeHostException? Failure { get; set; }

    public string Version { get; set; } = "4.4.1";

    public List<CodeHostConnection> Connections { get; } = [];

    private void Enter(CodeHostConnection connection)
    {
        Connections.Add(connection);
        if (Failure is not null)
        {
            throw Failure;
        }
    }

    public Task<string> TestConnectionAsync(CodeHostConnection connection, CancellationToken cancellationToken)
    {
        Enter(connection);
        return Task.FromResult(Version);
    }

    public Task<HostPage<HostRepository>> ListRepositoriesAsync(CodeHostConnection connection, string? hostKey, int start, CancellationToken cancellationToken)
    {
        Enter(connection);
        return Task.FromResult(new HostPage<HostRepository>([new HostRepository(hostKey ?? "APP", "shop", "Shop", null, null, null)], null));
    }

    public Task<HostRepository> GetRepositoryAsync(CodeHostConnection connection, string hostKey, string repoKey, CancellationToken cancellationToken)
    {
        Enter(connection);
        return Task.FromResult(new HostRepository(hostKey, repoKey, repoKey, null, null, null));
    }

    public Task<string?> GetDefaultBranchAsync(CodeHostConnection connection, string hostKey, string repoKey, CancellationToken cancellationToken)
    {
        Enter(connection);
        return Task.FromResult<string?>("main");
    }

    public Task<HostPage<HostPullRequest>> ListOpenPullRequestsAsync(CodeHostConnection connection, string hostKey, string repoKey, int start, CancellationToken cancellationToken)
    {
        Enter(connection);
        return Task.FromResult(new HostPage<HostPullRequest>([], null));
    }

    public Task<HostPullRequest> GetPullRequestAsync(CodeHostConnection connection, string hostKey, string repoKey, int number, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<string> GetBranchHeadAsync(CodeHostConnection connection, string hostKey, string repoKey, string branch, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>The connection test (PRD S3) and the discovery (PRD P1) over a fake client.</summary>
public sealed class CodeHostServiceTests
{
    private static async Task<(Fixture Fixture, FakeCodeHost Host, CodeHostService Service, Source Source)> StartAsync()
    {
        var fixture = new Fixture();
        var source = await fixture.SourceService().CreateAsync(new CreateSource(null, "Main forge", "https://forge.example.test", null, "ci", "s3cret-value"), default);
        var host = new FakeCodeHost();
        var service = new CodeHostService(new SourceStore(fixture.Sources), new ProjectStore(fixture.Projects), host, new RecordSecret(fixture.Protector, NullLogger<RecordSecret>.Instance), fixture.Unit, fixture.Time);
        return (fixture, host, service, source);
    }

    [Fact]
    [Trait("requirement", "S3")]
    public async Task A_connection_test_decrypts_the_credential_for_the_call_and_records_the_version()
    {
        var (fixture, host, service, source) = await StartAsync();
        var result = await service.TestConnectionAsync(source.Id, default);
        Assert.Equal(new ConnectionTestResult(true, "4.4.1", null), result);
        var connection = Assert.Single(host.Connections);
        Assert.Equal(("https://forge.example.test", AuthSchemes.Basic, "ci", "s3cret-value"), (connection.BaseUrl, connection.AuthScheme, connection.Username, connection.Password));
        Assert.Equal("4.4.1", fixture.Sources[0].ServerVersion);
        Assert.DoesNotContain("s3cret-value", result.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CodeHostFailures.Unreachable)]
    [InlineData(CodeHostFailures.Unauthorised)]
    [InlineData(CodeHostFailures.UnsupportedAnswer)]
    [Trait("requirement", "S3")]
    public async Task A_failed_connection_test_answers_the_stable_code_and_changes_nothing(string code)
    {
        var (fixture, host, service, source) = await StartAsync();
        var commits = fixture.Unit.Commits;
        host.Failure = new CodeHostException(code);
        Assert.Equal(new ConnectionTestResult(false, null, code), await service.TestConnectionAsync(source.Id, default));
        Assert.Equal(commits, fixture.Unit.Commits);
        Assert.Null(fixture.Sources[0].ServerVersion);
    }

    [Fact]
    [Trait("requirement", "S3")]
    public async Task A_source_without_a_credential_is_unauthorised_without_a_call()
    {
        var (fixture, host, service, source) = await StartAsync();
        fixture.Sources[0].ClearCredential();
        Assert.Equal(new ConnectionTestResult(false, null, CodeHostFailures.Unauthorised), await service.TestConnectionAsync(source.Id, default));
        Assert.Empty(host.Connections);
        var failure = await Assert.ThrowsAsync<EolentException>(() => service.ListRepositoriesAsync(source.Id, null, 0, default));
        Assert.Equal("Sources.CodeHost.Unauthorised", failure.Code);
        Assert.Empty(host.Connections);
    }

    [Fact]
    [Trait("requirement", "S3")]
    public async Task A_credential_that_cannot_be_revealed_is_unauthorised_in_both_operations_and_no_call_is_made()
    {
        var (fixture, host, service, source) = await StartAsync();
        fixture.Sources[0].Password = "damaged";
        Assert.Equal(new ConnectionTestResult(false, null, CodeHostFailures.Unauthorised), await service.TestConnectionAsync(source.Id, default));
        Assert.Equal("Sources.CodeHost.Unauthorised", (await Assert.ThrowsAsync<EolentException>(() => service.ListRepositoriesAsync(source.Id, null, 0, default))).Code);
        Assert.Empty(host.Connections);
    }

    [Fact]
    [Trait("requirement", "H6")]
    public async Task A_host_that_became_unsupported_no_longer_keeps_the_version_recorded_before()
    {
        var (fixture, host, service, source) = await StartAsync();
        await service.TestConnectionAsync(source.Id, default);
        Assert.Equal("4.4.1", fixture.Sources[0].ServerVersion);
        host.Failure = new CodeHostException(CodeHostFailures.Unreachable);
        await service.TestConnectionAsync(source.Id, default);
        Assert.Equal("4.4.1", fixture.Sources[0].ServerVersion); // it is only unreachable
        host.Failure = new CodeHostException(CodeHostFailures.UnsupportedAnswer);
        await service.TestConnectionAsync(source.Id, default);
        Assert.Null(fixture.Sources[0].ServerVersion);
    }

    [Fact]
    [Trait("requirement", "S3")]
    public async Task An_unknown_source_is_not_found()
    {
        var (_, _, service, _) = await StartAsync();
        await Assert.ThrowsAsync<EolentException>(() => service.TestConnectionAsync(Guid.NewGuid(), default));
        await Assert.ThrowsAsync<EolentException>(() => service.ListRepositoriesAsync(Guid.NewGuid(), null, 0, default));
    }

    [Fact]
    [Trait("requirement", "P1")]
    public async Task Discovery_passes_the_host_key_and_offset_and_stores_nothing()
    {
        var (fixture, host, service, source) = await StartAsync();
        var commits = fixture.Unit.Commits;
        var page = await service.ListRepositoriesAsync(source.Id, " OPS ", -3, default);
        Assert.Equal("OPS", page.Items[0].HostKey);
        Assert.Empty(fixture.Projects);
        Assert.Equal(commits, fixture.Unit.Commits);
        Assert.Single(host.Connections);
        Assert.Equal("APP", (await service.ListRepositoriesAsync(source.Id, "  ", 0, default)).Items[0].HostKey);
    }

    [Theory]
    [InlineData(CodeHostFailures.Unreachable, 502)]
    [InlineData(CodeHostFailures.NotFound, 404)]
    [InlineData(CodeHostFailures.RateLimited, 502)]
    [Trait("requirement", "H5")]
    public async Task A_failed_discovery_is_an_error_named_by_the_failure(string code, int status)
    {
        var (_, host, service, source) = await StartAsync();
        host.Failure = new CodeHostException(code);
        var failure = await Assert.ThrowsAsync<EolentException>(() => service.ListRepositoriesAsync(source.Id, null, 0, default));
        Assert.Equal("Sources.CodeHost." + char.ToUpperInvariant(code[0]) + code[1..], failure.Code);
        Assert.Equal(status, failure.Status);
    }
}
