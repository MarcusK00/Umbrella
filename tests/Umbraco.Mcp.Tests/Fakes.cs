using System.Reflection;
using System.Security.Claims;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;
using Umbraco.Mcp.ApiUser;
using Umbraco.Mcp.Client;
using Umbraco.Mcp.Connections;
using Umbraco.Mcp.Detection;
using Umbraco.Mcp.Rewind;
using Umbraco.Mcp.ToolSettings;

namespace Umbraco.Mcp.Tests;

internal sealed class FakeAssemblies(params (string Name, Assembly Assembly)[] loaded) : ILoadedAssemblyProvider
{
    public Assembly? Find(string assemblyName) =>
        loaded.FirstOrDefault(x => string.Equals(x.Name, assemblyName, StringComparison.OrdinalIgnoreCase)).Assembly;
}

internal sealed class FakeApis(params string[] registered) : IRegisteredApiProvider
{
    public bool IsRegistered(string apiName) => registered.Contains(apiName, StringComparer.OrdinalIgnoreCase);
}

internal sealed class TestDetector(ILoadedAssemblyProvider a, IRegisteredApiProvider r, params string[] extraIssues)
    : ProductDetectorBase(a, r)
{
    public override string Id => "test";
    public override string DisplayName => "Test Product";
    protected override string AssemblyName => "Test.Product.Core";
    protected override string ApiName => "test-management";
    protected override IEnumerable<string> GetIssues() => extraIssues;
}

internal sealed class FakeKeyValueService : IKeyValueService
{
    public Dictionary<string, string?> Values { get; } = new();

    public string? GetValue(string key) => Values.GetValueOrDefault(key);

    public IReadOnlyDictionary<string, string?>? FindByKeyPrefix(string keyPrefix) =>
        Values.Where(x => x.Key.StartsWith(keyPrefix, StringComparison.Ordinal)).ToDictionary(x => x.Key, x => x.Value);

    public void SetValue(string key, string value) => Values[key] = value;

    public void SetValue(string key, string originValue, string newValue) => Values[key] = newValue;

    public bool TrySetValue(string key, string originValue, string newValue)
    {
        Values[key] = newValue;
        return true;
    }
}

internal sealed class FakeConnectionStore : IMcpConnectionStore
{
    public List<McpConnection> Recorded { get; } = [];

    public Exception? Throws { get; init; }

    public void Record(Guid userKey, DateTimeOffset at)
    {
        if (Throws is not null)
        {
            throw Throws;
        }

        Recorded.Add(new McpConnection(userKey, at));
    }

    public List<Guid> Removed { get; } = [];

    public IReadOnlyCollection<McpConnection> GetAll() => Recorded;

    public bool Remove(Guid userKey)
    {
        Removed.Add(userKey);
        return Recorded.RemoveAll(c => c.UserKey == userKey) > 0;
    }
}

internal sealed class FakeCreatedUserStore : IMcpCreatedUserStore
{
    public List<McpConnection> Recorded { get; } = [];

    public List<Guid> Removed { get; } = [];

    public Exception? Throws { get; init; }

    public void Record(Guid userKey, DateTimeOffset at)
    {
        if (Recorded.All(c => c.UserKey != userKey))
        {
            Recorded.Add(new McpConnection(userKey, at));
        }
    }

    public IReadOnlyCollection<McpConnection> GetAll() => Throws is null ? Recorded : throw Throws;

    public bool Remove(Guid userKey)
    {
        Removed.Add(userKey);
        return Recorded.RemoveAll(c => c.UserKey == userKey) > 0;
    }
}

internal sealed class FakeBackOfficeSecurityAccessor(IUser? currentUser) : IBackOfficeSecurityAccessor, IBackOfficeSecurity
{
    public IBackOfficeSecurity? BackOfficeSecurity => this;

    public IUser? CurrentUser => currentUser;

    public bool UserHasSectionAccess(string section, IUser user) => false;

    public bool IsAuthenticated() => currentUser is not null;
}

internal sealed class FakeToolSettingsStore : IMcpToolSettingsStore
{
    public Dictionary<string, IReadOnlyList<string>> Disabled { get; set; } = new();

    public Dictionary<string, IReadOnlyList<string>> DisabledTools { get; set; } = new();

    public List<string> ReadOnly { get; set; } = [];

    public List<string> NoDestructive { get; set; } = [];

    public List<string> Off { get; set; } = [];

    public McpToolCatalogue Catalogue { get; set; } = McpToolCatalogue.Empty;

    public List<(McpCatalogueReport Report, DateTimeOffset At)> Merged { get; } = [];

    public Dictionary<Guid, IReadOnlyDictionary<string, McpProductOverride>> UserOverrides { get; set; } = new();

    public Dictionary<Guid, McpToolCatalogue> UserCatalogues { get; set; } = new();

    public List<Guid> ClearedCatalogues { get; } = [];

    public Exception? Throws { get; init; }

    /// <summary>Makes only the per-user getters throw, so tests can check the defaults still read fine.</summary>
    public Exception? UserReadsThrow { get; init; }

    public IReadOnlyDictionary<string, IReadOnlyList<string>> GetDisabledCollections() => Throws is null ? Disabled : throw Throws;

    public void SetDisabledCollections(IReadOnlyDictionary<string, IReadOnlyList<string>> disabled) =>
        Disabled = new Dictionary<string, IReadOnlyList<string>>(disabled);

    public IReadOnlyDictionary<string, IReadOnlyList<string>> GetDisabledTools() => Throws is null ? DisabledTools : throw Throws;

    public void SetDisabledTools(IReadOnlyDictionary<string, IReadOnlyList<string>> disabled) =>
        DisabledTools = new Dictionary<string, IReadOnlyList<string>>(disabled);

    public IReadOnlyList<string> GetReadOnlyModules() => Throws is null ? ReadOnly : throw Throws;

    public void SetReadOnlyModules(IReadOnlyList<string> moduleIds) => ReadOnly = [.. moduleIds];

    public IReadOnlyList<string> GetNoDestructiveModules() => Throws is null ? NoDestructive : throw Throws;

    public void SetNoDestructiveModules(IReadOnlyList<string> moduleIds) => NoDestructive = [.. moduleIds];

    public IReadOnlyList<string> GetOffModules() => Throws is null ? Off : throw Throws;

    public void SetOffModules(IReadOnlyList<string> moduleIds) => Off = [.. moduleIds];

    public McpToolCatalogue GetCatalogue() => Throws is null ? Catalogue : throw Throws;

    public void MergeCatalogue(McpCatalogueReport report, DateTimeOffset at) => Merged.Add((report, at));

    public List<IReadOnlySet<string>> MergedKnownIds { get; } = [];

    public void MergeCatalogue(McpCatalogueReport report, DateTimeOffset at, IReadOnlySet<string> knownModuleIds)
    {
        MergedKnownIds.Add(knownModuleIds);
        MergeCatalogue(report, at);
    }

    public IReadOnlyDictionary<string, McpProductOverride> GetUserOverrides(Guid userKey) =>
        UserReadsThrow is not null
            ? throw UserReadsThrow
            : UserOverrides.GetValueOrDefault(userKey) ?? new Dictionary<string, McpProductOverride>();

    public void SetUserOverrides(Guid userKey, IReadOnlyDictionary<string, McpProductOverride> overrides)
    {
        if (overrides.Count == 0)
        {
            UserOverrides.Remove(userKey);
        }
        else
        {
            UserOverrides[userKey] = new Dictionary<string, McpProductOverride>(overrides);
        }
    }

    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, McpProductOverride>> GetAllUserOverrides() =>
        UserReadsThrow is not null ? throw UserReadsThrow : UserOverrides.Where(x => x.Value.Count > 0).ToDictionary(x => x.Key, x => x.Value);

    public McpToolCatalogue? GetUserCatalogue(Guid userKey) =>
        UserReadsThrow is not null ? throw UserReadsThrow : UserCatalogues.GetValueOrDefault(userKey);

    public void SetUserCatalogue(Guid userKey, McpCatalogueReport report, DateTimeOffset at) =>
        UserCatalogues[userKey] = new McpToolCatalogue(
            report.UmbrellaVersion,
            report.Modules.ToDictionary(m => m.Id, m => new McpModuleCatalogue(at, m.Collections)));

    public IReadOnlyDictionary<Guid, McpToolCatalogue> GetAllUserCatalogues() =>
        UserReadsThrow is not null ? throw UserReadsThrow : new Dictionary<Guid, McpToolCatalogue>(UserCatalogues);

    public void ClearUserCatalogue(Guid userKey)
    {
        UserCatalogues.Remove(userKey);
        ClearedCatalogues.Add(userKey);
    }
}

internal sealed class FakeApiUserProvider(params McpApiUser[] users) : IMcpApiUserProvider
{
    public Exception? Throws { get; init; }

    public Task<IReadOnlyList<McpApiUser>> GetConnectedAsync() =>
        Throws is null ? Task.FromResult<IReadOnlyList<McpApiUser>>(users) : throw Throws;
}

internal sealed class FakeApiUserDirectory(params McpApiUserInfo[] users) : IMcpApiUserDirectory
{
    public Exception? Throws { get; init; }

    public Task<IReadOnlyList<McpApiUserInfo>> GetAllAsync() =>
        Throws is null
            ? Task.FromResult<IReadOnlyList<McpApiUserInfo>>(users.OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList())
            : throw Throws;

    public Task<McpApiUserInfo?> GetAsync(Guid key) => Task.FromResult(users.FirstOrDefault(u => u.Key == key));
}

internal sealed class FakeRewindRepository : IRewindRepository
{
    public Dictionary<Guid, RewindSession> Sessions { get; } = new();

    public Dictionary<Guid, RewindChange> Changes { get; } = new();

    private bool _isReady = true;

    public bool IsReady
    {
        get
        {
            ReadyAsked++;
            return _isReady;
        }
        set => _isReady = value;
    }

    public int ReadyAsked { get; private set; }

    public bool ThrowOnSave { get; set; }

    /// <summary>Makes only the changes it matches fail, so the session can still be saved.</summary>
    public Func<RewindChange, bool>? FailChange { get; set; }

    /// <summary>Runs once, just before the next change is stored: what happens elsewhere in the meantime.</summary>
    public Action? BeforeSaveChange { get; set; }

    public RewindSession? GetSession(Guid id) => Sessions.GetValueOrDefault(id);

    public RewindSession? FindLatestSession(Guid userKey, Guid? clientSessionId, bool anyClient) =>
        Sessions.Values
            .Where(s => s.UserKey == userKey && (anyClient || s.ClientSessionId == clientSessionId))
            .OrderByDescending(s => s.LastChange)
            .ThenByDescending(s => s.Id)
            .FirstOrDefault();

    public void SaveSession(RewindSession session)
    {
        ThrowIfAsked();
        Sessions[session.Id] = session;
    }

    public RewindChange? FindChange(Guid sessionId, RewindItemType type, Guid itemKey) =>
        Changes.Values.FirstOrDefault(c => c.SessionId == sessionId && c.ItemType == type && c.ItemKey == itemKey);

    public int ChangeLists { get; private set; }

    public RewindChange? GetChange(Guid sessionId, Guid changeId) =>
        Changes.GetValueOrDefault(changeId) is { } change && change.SessionId == sessionId ? change : null;

    public IReadOnlyList<RewindChange> GetChanges(Guid sessionId)
    {
        ChangeLists++;
        return ListChanges(sessionId);
    }

    private IReadOnlyList<RewindChange> ListChanges(Guid sessionId) =>
        Changes.Values.Where(c => c.SessionId == sessionId).OrderBy(c => c.FirstAt).ThenBy(c => c.Id).ToList();

    public void SaveChange(RewindChange change)
    {
        (Action? meanwhile, BeforeSaveChange) = (BeforeSaveChange, null);
        meanwhile?.Invoke();
        ThrowIfAsked();
        if (FailChange?.Invoke(change) == true)
        {
            throw new InvalidOperationException("Saving the change failed.");
        }

        if (FindChange(change.SessionId, change.ItemType, change.ItemKey) is { } other && other.Id != change.Id)
        {
            throw new InvalidOperationException("The session already has a change for this item.");
        }

        Changes[change.Id] = change;
    }

    /// <summary>What the last list was asked for.</summary>
    public RewindSessionFilter? Filter { get; private set; }

    public (IReadOnlyList<RewindSessionRow> Items, int Total) GetSessions(int skip, int take, RewindSessionFilter filter)
    {
        Filter = filter;
        List<RewindSession> matching = Sessions.Values
            .Where(s => Matches(s, filter))
            .OrderByDescending(s => s.LastChange)
            .ThenByDescending(s => s.Id)
            .ToList();
        var items = matching.Skip(skip).Take(take)
            .Select(s => RewindSessionRow.Of(
                s,
                ListChanges(s.Id).Select(c => new RewindRowChange(c.ItemType, c.ItemKey, c.Name, c.What, c.UndoneAt is not null))))
            .ToList();
        return (items, matching.Count);
    }

    public (IReadOnlyList<RewindSession> Sessions, IReadOnlyList<RewindActivityChange> Changes) GetActivity() => (
        Sessions.Values.ToList(),
        Changes.Values.Select(c => new RewindActivityChange(c.SessionId, c.What, c.LastAt)).ToList());

    // What the repository asks the database, in memory.
    private bool Matches(RewindSession session, RewindSessionFilter filter)
    {
        IReadOnlyList<RewindChange> changes = ListChanges(session.Id);
        var undone = changes.Count(c => c.UndoneAt is not null);
        var byChange = filter.Kind is not null || filter.Search is not null || filter.From is not null || filter.To is not null;

        return (filter.UserKey is null || session.UserKey == filter.UserKey)
            && (filter.Client is null || session.ClientName == filter.Client)
            && filter.State switch
            {
                RewindUndoState.NotUndone => undone == 0,
                RewindUndoState.PartlyUndone => undone > 0 && undone < changes.Count,
                RewindUndoState.Undone => undone > 0 && undone == changes.Count,
                _ => true,
            }
            && (!byChange || changes.Any(c =>
                (filter.Kind is not { } kind || (c.What & RewindKinds.Flags(kind)) != 0)
                && (filter.Search is not { } search || c.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                && (filter.From is not { } from || c.LastAt >= from)
                && (filter.To is not { } to || c.LastAt < to)));
    }

    public void ForgetItems(RewindItemType type, IReadOnlyCollection<Guid> itemKeys)
    {
        foreach (RewindChange change in Changes.Values.Where(c => c.ItemType == type && itemKeys.Contains(c.ItemKey)).ToList())
        {
            Changes[change.Id] = change with { Snapshot = null, What = change.What | RewindWhat.Deleted };
        }
    }

    public int DeleteOlderThan(DateTime cutoffUtc)
    {
        List<Guid> old = Sessions.Values.Where(s => s.LastChange < cutoffUtc).Select(s => s.Id).ToList();
        foreach (Guid id in old)
        {
            Sessions.Remove(id);
            foreach (RewindChange change in GetChanges(id))
            {
                Changes.Remove(change.Id);
            }
        }

        return old.Count;
    }

    private void ThrowIfAsked()
    {
        if (ThrowOnSave)
        {
            throw new InvalidOperationException("Saving failed.");
        }
    }
}

internal sealed class FakeRewindContentAccess : IRewindContentAccess
{
    public Dictionary<(RewindItemType Type, Guid Key), RewindCurrent> Items { get; } = new();

    public Exception? Throws { get; set; }

    public int Reads { get; private set; }

    /// <summary>Every item asked for, and whether with its published template.</summary>
    public List<(Guid Key, bool Template)> ReadKeys { get; } = [];

    public List<Guid> DescendantReads { get; } = [];

    public List<Guid?> ParentChecks { get; } = [];

    public IReadOnlyDictionary<Guid, RewindCurrent> Read(
        RewindItemType type,
        IReadOnlyCollection<Guid> keys,
        bool publishedTemplate = true)
    {
        Reads++;
        ReadKeys.AddRange(keys.Select(key => (key, publishedTemplate)));
        if (Throws is not null)
        {
            throw Throws;
        }

        if (keys.Any(Unreadable.Contains))
        {
            throw new InvalidOperationException("Broken value.");
        }

        return keys
            .Where(key => Items.ContainsKey((type, key)))
            .ToDictionary(
                key => key,
                // Without it, as when the database isn't asked for it.
                key => publishedTemplate
                    ? Items[(type, key)]
                    : Items[(type, key)] with { State = Items[(type, key)].State with { PublishedTemplateId = null } });
    }

    // What undo writes. A scope that isn't completed takes back what was written inside it, as Umbraco's does.

    public int OpenScopes { get; private set; }

    /// <summary>"restore" and "trash" with the item's key, in order, rolled back ones included.</summary>
    public List<(string Action, Guid Key)> Writes { get; } = [];

    /// <summary>Runs inside the item's scope, before anything is written.</summary>
    public Action<Guid>? OnWrite { get; set; }

    public Dictionary<Guid, string> Errors { get; } = new();

    public Dictionary<Guid, IReadOnlyList<string>> Skips { get; } = new();

    /// <summary>Makes the scope report that Umbraco rolled it back.</summary>
    public bool RefuseComplete { get; set; }

    /// <summary>Makes the commit fail: disposing the completed scope throws and nothing is kept.</summary>
    public bool CommitThrows { get; set; }

    /// <summary>Makes disposing throw although the commit happened.</summary>
    public bool DisposeThrowsAfterCommit { get; set; }

    /// <summary>Items that can't be read; a batch read with one of them in it fails.</summary>
    public HashSet<Guid> Unreadable { get; } = [];

    /// <summary>Runs as an item's lock is taken, before anything is read under it.</summary>
    public Action? OnLock { get; set; }

    public IRewindItemScope Lock(RewindItemType type)
    {
        OnLock?.Invoke();
        OpenScopes++;
        return new Scope(this);
    }

    public IReadOnlyList<Guid> DescendantKeys(RewindItemType type, Guid key)
    {
        DescendantReads.Add(key);
        var found = new List<Guid>();
        var parents = new Queue<Guid>([key]);
        while (parents.TryDequeue(out Guid parent))
        {
            foreach (Guid child in Items.Where(i => i.Key.Type == type && i.Value.State.ParentKey == parent).Select(i => i.Key.Key))
            {
                found.Add(child);
                parents.Enqueue(child);
            }
        }

        return found;
    }

    public bool ParentAvailable(RewindItemType type, Guid? parentKey)
    {
        ParentChecks.Add(parentKey);
        return parentKey is null
            || (Items.TryGetValue((type, parentKey.Value), out RewindCurrent? parent) && !parent.State.Trashed);
    }

    public async Task<RewindRestored> RestoreAsync(
        RewindItemType type,
        Guid key,
        RewindState target,
        IUser admin,
        Func<Task<bool>> mayWrite)
    {
        Write("restore", key);
        RewindCurrent current = Items[(type, key)];
        bool wasTrashed = current.State.Trashed;
        // Only the recycle bin itself can be moved into; anything else trashed stays where it is.
        RewindState state = target.Trashed && !RewindUndoPlanner.IsBin(target.ParentKey)
            ? target with { Trashed = wasTrashed, ParentKey = current.State.ParentKey }
            : target;
        Items[(type, key)] = current with { State = state, WriterName = admin.Name };
        if (current.State.ParentKey != state.ParentKey || wasTrashed != state.Trashed)
        {
            Touch(type, key);
        }

        if (wasTrashed != state.Trashed)
        {
            Trash(type, key, state.Trashed);
        }

        if (state.Published && !state.PublishedPartEquals(current.State))
        {
            Items[(type, key)] = Items[(type, key)] with { PublishedAt = Dates(state, Now()) };
        }

        if (!await mayWrite())
        {
            return new RewindRestored(null, [], Refused: true);
        }

        // As Umbraco, which publishes nothing under a page that isn't published.
        if (state is { Published: true, Trashed: false }
            && !state.PublishedPartEquals(current.State)
            && state.ParentKey is { } under
            && Items.TryGetValue((type, under), out RewindCurrent? parent)
            && !parent.State.Published)
        {
            return new RewindRestored("Publishing was refused (FailedPublishPathNotPublished)", []);
        }

        return new RewindRestored(Errors.GetValueOrDefault(key), Skips.GetValueOrDefault(key) ?? [], state);
    }

    public Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    public static Dictionary<string, DateTime> Dates(RewindState state, DateTime at) =>
        !state.Published
            ? []
            : (state.PublishedCultureNames.Count > 0 ? state.PublishedCultureNames.Keys : [string.Empty])
                .ToDictionary(culture => culture, _ => at, StringComparer.OrdinalIgnoreCase);

    // As Umbraco does on a move: the item and all below it get a new update date.
    private void Touch(RewindItemType type, Guid key)
    {
        foreach (Guid item in DescendantKeys(type, key).Append(key))
        {
            Items[(type, item)] = Items[(type, item)] with { UpdatedAt = Now() };
        }
    }

    public Task<string?> TrashAsync(RewindItemType type, Guid key, IUser admin)
    {
        Write("trash", key);
        RewindCurrent current = Items[(type, key)];
        Items[(type, key)] = current with
        {
            State = current.State with { Trashed = true, ParentKey = Constants.System.RecycleBinContentKey },
        };
        Trash(type, key, true);
        Touch(type, key);

        return Task.FromResult(Errors.GetValueOrDefault(key));
    }

    private void Write(string action, Guid key)
    {
        if (OpenScopes == 0)
        {
            throw new InvalidOperationException("Written outside an item's scope.");
        }

        OnWrite?.Invoke(key);
        Writes.Add((action, key));
    }

    private void Trash(RewindItemType type, Guid key, bool trashed)
    {
        foreach (Guid child in DescendantKeys(type, key))
        {
            RewindCurrent current = Items[(type, child)];
            Items[(type, child)] = current with { State = current.State with { Trashed = trashed } };
        }
    }

    private sealed class Scope(FakeRewindContentAccess content) : IRewindItemScope
    {
        private readonly Dictionary<(RewindItemType Type, Guid Key), RewindCurrent> _before = new(content.Items);
        private bool _completed;

        public bool Complete() => _completed = !content.RefuseComplete;

        public void Dispose()
        {
            content.OpenScopes--;
            var commits = _completed && !(content.CommitThrows && content.Writes.Count > 0);
            if (!commits)
            {
                foreach (var item in _before)
                {
                    content.Items[item.Key] = item.Value;
                }
            }

            if (_completed && content.CommitThrows && content.Writes.Count > 0)
            {
                throw new InvalidOperationException("commit failed");
            }

            if (_completed && content.DisposeThrowsAfterCommit && content.Writes.Count > 0)
            {
                throw new InvalidOperationException("after commit failed");
            }
        }
    }
}

internal sealed class FakeRewindPermissions : IRewindPermissions
{
    public HashSet<Guid> Denied { get; } = [];

    /// <summary>Refused only once the item is where it ends up.</summary>
    public HashSet<Guid> DeniedAfterPlacing { get; } = [];

    public HashSet<Guid> Unreadable { get; } = [];

    public HashSet<Guid> UnreadableParents { get; } = [];

    /// <summary>Every item asked about reading.</summary>
    public List<Guid> ReadAsked { get; } = [];

    public Task<bool> MayReadAsync(ClaimsPrincipal principal, RewindItemType type, Guid key)
    {
        ReadAsked.Add(key);
        return Task.FromResult(!Unreadable.Contains(key));
    }

    public Task<bool> MayReadParentAsync(ClaimsPrincipal principal, RewindItemType type, Guid key) =>
        Task.FromResult(!UnreadableParents.Contains(key));

    public Task<bool> AllowedAsync(
        ClaimsPrincipal principal,
        IUser admin,
        RewindChange change,
        RewindCurrent current,
        RewindState? target,
        RewindStage stage) =>
        Task.FromResult(!Denied.Contains(change.ItemKey)
            && !(stage == RewindStage.AfterPlacing && DeniedAfterPlacing.Contains(change.ItemKey)));
}

/// <summary>Keeps what was logged, the exception included, as a log file would.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Lines { get; } = [];

    public string All => string.Join("\n", Lines);

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter) => Lines.Add($"{formatter(state, exception)} {exception}");
}

internal sealed class FakeRewindNames : IRewindNames
{
    public Dictionary<Guid, string> Parents { get; } = new();

    public Dictionary<int, string> Templates { get; } = new();

    public Task<string?> TemplateAsync(int id) => Task.FromResult(Templates.GetValueOrDefault(id));

    public string? Parent(RewindItemType type, Guid key) => Parents.GetValueOrDefault(key);
}

/// <summary>Holds the buffer of one pretend transaction until the test ends it.</summary>
internal sealed class FakeRewindScope : IRewindScope
{
    private RewindBuffer? _buffer;
    private Action<RewindBuffer>? _onCommitted;
    private Action<RewindBuffer>? _onRolledBack;

    public RewindBuffer Buffer(Action<RewindBuffer> onCommitted, Action<RewindBuffer> onRolledBack)
    {
        _onCommitted ??= onCommitted;
        _onRolledBack ??= onRolledBack;
        return _buffer ??= new RewindBuffer();
    }

    /// <summary>Ends the transaction without running anything yet; the result is its commit, to be run later.</summary>
    public Action Detach()
    {
        (RewindBuffer? buffer, Action<RewindBuffer>? onCommitted) = (_buffer, _onCommitted);
        Clear();
        return () =>
        {
            if (buffer is not null)
            {
                onCommitted!(buffer);
            }
        };
    }

    public void Commit() => Detach()();

    public void RollBack()
    {
        (RewindBuffer? buffer, Action<RewindBuffer>? onRolledBack) = (_buffer, _onRolledBack);
        Clear();
        if (buffer is not null)
        {
            onRolledBack!(buffer);
        }
    }

    private void Clear() => (_buffer, _onCommitted, _onRolledBack) = (null, null, null);
}

internal sealed class FakeRewindCallerProvider : IRewindCallerProvider
{
    /// <summary>The API user making the request, or null.</summary>
    public RewindCaller? Caller { get; set; }

    /// <summary>A signed-in user that isn't recorded: a person.</summary>
    public bool Person { get; set; }

    public Dictionary<int, RewindCaller> Writers { get; } = new();

    public bool HasCurrentUser => Person || Caller is not null;

    public RewindCaller? Current() => Person ? null : Caller;

    public RewindCaller? FromWriter(int writerId) => Writers.GetValueOrDefault(writerId);
}

internal sealed class FakeClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>A throwaway implementation of a large Umbraco interface: only the listed members answer.</summary>
internal class Stub : DispatchProxy
{
    private Dictionary<string, object?> _answers = new();

    public static T Create<T>(Dictionary<string, object?> answers)
        where T : class
    {
        T proxy = Create<T, Stub>();
        ((Stub)(object)proxy)._answers = answers;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        string name = targetMethod!.Name.StartsWith("get_", StringComparison.Ordinal) ? targetMethod.Name[4..] : targetMethod.Name;
        return _answers.TryGetValue(name, out object? answer)
            ? answer
            : throw new NotSupportedException($"Stub has no answer for {targetMethod.Name}.");
    }
}
