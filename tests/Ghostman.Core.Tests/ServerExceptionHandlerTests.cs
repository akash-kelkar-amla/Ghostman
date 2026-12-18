using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;

namespace Ghostman.Tests;

public class ServerExceptionHandlerTests
{
    [Fact]
    public async Task Unhandled_exception_returns_sanitized_500_problem_json_and_logs_error_without_request_body()
    {
        var loggerProvider = new MemoryLoggerProvider();
        var store = new ThrowingStore(new IOException("Internal disk failure at /var/lib/secret-path"));

        await using var app = ServerApp.Build(
            new[] { "--urls=http://127.0.0.1:0" },
            store,
            TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            configureLogging: logging =>
            {
                logging.ClearProviders();
                logging.AddProvider(loggerProvider);
                logging.SetMinimumLevel(LogLevel.Information);
            });
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "a|alice@x.com");

        const string canaryBodySecret = "CANARY_BODY_SECRET_500_TEST";
        var res = await client.PostAsJsonAsync("/v1/collections/col-1/push", new[]
        {
            new ItemChange("req-1", 0, new RequestDef
            {
                Id = "req-1",
                Name = "Secret Request",
                Url = "https://example.com/api",
                Body = canaryBodySecret
            })
        });

        Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);

        var body = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(500, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("An unexpected error occurred.", doc.RootElement.GetProperty("title").GetString());
        Assert.DoesNotContain("secret-path", body);
        Assert.DoesNotContain(nameof(IOException), body);
        Assert.DoesNotContain(canaryBodySecret, body);

        var errorLogs = loggerProvider.Snapshot(LogLevel.Error);
        Assert.NotEmpty(errorLogs);
        Assert.Contains(errorLogs, e => e.Message.Contains("/v1/collections/col-1/push") && e.Exception is IOException);

        foreach (var entry in loggerProvider.Snapshot())
            Assert.DoesNotContain(canaryBodySecret, entry.Message);
    }

    sealed class ThrowingStore(Exception toThrow) : ISharedStore
    {
        public Task<string> Create(User user, string name, CancellationToken ct = default) => Task.FromException<string>(toThrow);
        public Task<IReadOnlyList<SharedCollectionInfo>> List(User user, CancellationToken ct = default) => Task.FromException<IReadOnlyList<SharedCollectionInfo>>(toThrow);
        public Task Invite(User user, string id, string email, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task<IReadOnlyList<Member>> Members(User user, string id, CancellationToken ct = default) => Task.FromException<IReadOnlyList<Member>>(toThrow);
        public Task<IReadOnlyList<Invitation>> Invitations(User user, CancellationToken ct = default) => Task.FromException<IReadOnlyList<Invitation>>(toThrow);
        public Task Accept(User user, string id, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task Decline(User user, string id, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task RemoveMember(User user, string id, string? email, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task Delete(User user, string id, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task<ChangeSet> Pull(User user, string id, long since, CancellationToken ct = default) => Task.FromException<ChangeSet>(toThrow);
        public Task<PushResult> Push(User user, string id, IReadOnlyList<ItemChange> changes, string? key = null, CancellationToken ct = default) => Task.FromException<PushResult>(toThrow);
        public Task<PushResult?> Receipt(User user, string id, string key, CancellationToken ct = default) => Task.FromException<PushResult?>(toThrow);
        public Task Backup(string filePath, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task Restore(string filePath, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task<AccountExport> ExportAccount(User user, CancellationToken ct = default) => Task.FromException<AccountExport>(toThrow);
        public Task DeleteAccount(User user, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task<int> CompactTombstones(TimeSpan retention, CancellationToken ct = default) => Task.FromException<int>(toThrow);
        public Task<ScopeInfo> EnsurePersonalScope(User user, CancellationToken ct = default) => Task.FromException<ScopeInfo>(toThrow);
        public Task<TeamInfo> CreateTeam(User user, string name, CancellationToken ct = default) => Task.FromException<TeamInfo>(toThrow);
        public Task<IReadOnlyList<TeamInfo>> ListTeams(User user, CancellationToken ct = default) => Task.FromException<IReadOnlyList<TeamInfo>>(toThrow);
        public Task RenameTeam(User user, string teamId, string name, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task DeleteTeam(User user, string teamId, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task<IReadOnlyList<TeamMember>> TeamMembers(User user, string teamId, CancellationToken ct = default) => Task.FromException<IReadOnlyList<TeamMember>>(toThrow);
        public Task InviteTeamMember(User user, string teamId, string email, string? role = null, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task UpdateTeamMemberRole(User user, string teamId, string email, string role, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task TransferTeamOwnership(User user, string teamId, string newOwnerEmail, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task RemoveTeamMember(User user, string teamId, string? email, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task<IReadOnlyList<TeamInvitation>> TeamInvitations(User user, CancellationToken ct = default) => Task.FromException<IReadOnlyList<TeamInvitation>>(toThrow);
        public Task AcceptTeamInvitation(User user, string teamId, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task DeclineTeamInvitation(User user, string teamId, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task<IReadOnlyList<CollectionTeamShare>> CollectionTeams(User user, string collectionId, CancellationToken ct = default) => Task.FromException<IReadOnlyList<CollectionTeamShare>>(toThrow);
        public Task ShareCollectionWithTeam(User user, string collectionId, string teamId, string role = "editor", CancellationToken ct = default) => Task.FromException(toThrow);
        public Task UnshareCollectionWithTeam(User user, string collectionId, string teamId, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task<IReadOnlyList<TeamRoleInfo>> TeamRoles(User user, string teamId, CancellationToken ct = default) => Task.FromException<IReadOnlyList<TeamRoleInfo>>(toThrow);
        public Task UpsertTeamRole(User user, string teamId, string roleName, IReadOnlyList<string> permissions, CancellationToken ct = default) => Task.FromException(toThrow);
        public Task DeleteTeamRole(User user, string teamId, string roleName, CancellationToken ct = default) => Task.FromException(toThrow);
    }

    sealed class MemoryLoggerProvider : ILoggerProvider
    {
        readonly List<(LogLevel Level, string Message, Exception? Exception)> logs = new();

        public IReadOnlyList<(LogLevel Level, string Message, Exception? Exception)> Snapshot(LogLevel? level = null)
        {
            lock (logs)
                return level is null ? logs.ToList() : logs.Where(l => l.Level == level).ToList();
        }

        public ILogger CreateLogger(string categoryName) => new MemoryLogger(this);
        public void Dispose() { }

        sealed class MemoryLogger(MemoryLoggerProvider provider) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var msg = formatter(state, exception);
                lock (provider.logs) provider.logs.Add((logLevel, msg, exception));
            }
        }
    }
}
