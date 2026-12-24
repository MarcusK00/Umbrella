using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Services;
using Umbraco.Extensions;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// Writes an item back to an earlier state, through Umbraco's services, inside the transaction the caller opened and
/// locked. It reads the item back afterwards: when it isn't as it was, that is an error, and the caller rolls back.
/// Nothing is ever deleted.
/// </summary>
public sealed class RewindRestorer(
    IContentService documents,
    IElementService elements,
    IMediaService media,
    IContentEditingService documentEditing,
    IElementEditingService elementEditing,
    IMediaEditingService mediaEditing,
    IEntityService entities,
    IIdKeyMap ids,
    ILanguageService languages,
    IRelationService relations,
    IEventMessagesFactory eventMessages,
    IOptionsMonitor<ContentSettings> contentSettings,
    ILogger<RewindRestorer> logger)
{
    private const string Gone = "The item no longer exists.";

    public Task<RewindRestored> RestoreAsync(
        RewindItemType type,
        Guid key,
        RewindState target,
        IUser admin,
        Func<Task<bool>> mayWrite) => type switch
        {
            RewindItemType.Document => RestoreAsync(documents, type, key, target, admin, mayWrite),
            RewindItemType.Element => RestoreAsync(elements, type, key, target, admin, mayWrite),
            RewindItemType.Media => RestoreMediaAsync(key, target, admin),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Rewind restores documents, elements and media."),
        };

    public async Task<string?> TrashAsync(RewindItemType type, Guid key, IUser admin)
    {
        if (Find(type, key) is not { } item)
        {
            return Gone;
        }

        if (InBin(type, item))
        {
            return null;
        }

        // The editing services refuse what a site's settings protect, such as items others refer to.
        var before = eventMessages.Get().Count;
        object? refused = null;
        switch (type)
        {
            // Under something that is in the bin, the document and media editing services refuse to move an item. Nothing
            // there is live, so there is nothing left for them to protect.
            case RewindItemType.Document when item.Trashed:
                OperationResult binned = documents.MoveToRecycleBin((IContent)item, admin.Id);
                refused = binned.Success ? null : binned.Result;
                break;
            case RewindItemType.Media when item.Trashed:
                var thrown = media.MoveToRecycleBin((IMedia)item, admin.Id);
                refused = thrown.Success ? null : thrown.Result?.Result;
                break;
            case RewindItemType.Document:
                var document = await documentEditing.MoveToRecycleBinAsync(key, admin.Key);
                refused = document.Success ? null : document.Status;
                break;
            case RewindItemType.Element:
                var element = await elementEditing.MoveToRecycleBinAsync(key, admin.Key);
                refused = element.Success ? null : element.Result;
                break;
            default:
                var medium = await mediaEditing.MoveToRecycleBinAsync(key, admin.Key);
                refused = medium.Success ? null : medium.Status;
                break;
        }

        return refused is null && Find(type, key) is { } moved && InBin(type, moved)
            ? null
            : Refused("Moving it to the recycle bin", refused, before);
    }

    // Directly in the bin, not only under something that is.
    private bool InBin(RewindItemType type, IContentBase item) =>
        RewindUndoPlanner.IsBin(RewindContentAccess.ParentKey(type, item.ParentId, ids.GetKeyForId));

    private static RewindRestored Failed(string error) => new(error, []);

    private async Task<RewindRestored> RestoreAsync<TContent>(
        IPublishableContentService<TContent> service,
        RewindItemType type,
        Guid key,
        RewindState target,
        IUser admin,
        Func<Task<bool>> mayWrite)
        where TContent : class, IPublishableContentBase
    {
        TContent Reload() => service.GetById(key) ?? throw new InvalidOperationException(Gone);

        if (service.GetById(key) is not { } item)
        {
            return Failed(Gone);
        }

        var varies = item.ContentType.VariesByCulture();
        if (varies != target.CultureNames.Count > 0)
        {
            return Failed("Its type has changed whether it varies by language, so it can't be put back.");
        }

        var liveTemplate = RewindContentAccess.PublishedTemplate(item, documents.GetVersion);
        HashSet<string> installed = (await languages.GetAllAsync())
            .Select(language => language.IsoCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Skip skip = Unwritable(item, target, installed, id => entities.Exists(id), liveTemplate);
        // Everything below aims for what can be written.
        RewindState wanted = skip.Templates(
            RewindUndoPlanner.Without(target, skip.Aliases, skip.Cultures),
            (item as IContent)?.TemplateId,
            liveTemplate);

        if (!target.Trashed)
        {
            if (await PlaceAsync(type, item, target.ParentKey, admin) is { } error)
            {
                return Failed(error);
            }

            item = Reload();
        }

        if (!await mayWrite())
        {
            return new RewindRestored(null, [], Refused: true);
        }

        RewindState now = State(type, item);
        if (wanted.Published && !wanted.Trashed)
        {
            if (!now.PublishedPartEquals(wanted))
            {
                Write(item, wanted, skip, published: true);
                var before = eventMessages.Get().Count;
                // Umbraco 19 has both in one call; before it, only what is saved can be published.
                OperationResult saved = service.Save(item, admin.Id);
                if (!saved.Success)
                {
                    return Failed(Refused("Saving", saved.Result, before));
                }

                PublishResult result = service.Publish(
                    item,
                    varies ? wanted.PublishedCultureNames.Keys.ToArray() : [],
                    admin.Id);
                if (!result.Success)
                {
                    return Failed(Refused("Publishing", result, before));
                }

                item = Reload();
                string[] gone = item.PublishedCultures
                    .Where(culture => !wanted.PublishedCultureNames.Keys.Contains(culture, StringComparer.OrdinalIgnoreCase))
                    .ToArray();
                foreach (string culture in gone)
                {
                    if (Unpublish(service, item, culture, admin) is { } error)
                    {
                        return Failed(error);
                    }

                    item = Reload();
                }
            }
        }
        else if (now.Published && !wanted.Published && Unpublish(service, item, "*", admin) is { } error)
        {
            return Failed(error);
        }

        item = Reload();
        now = State(type, item);
        if (!now.DraftPartEquals(wanted) || now.Edited != wanted.Edited)
        {
            Write(item, wanted, skip, published: false);
            // Umbraco keeps the mark it is given when the values don't say otherwise.
            item.Edited = wanted.Edited;
            if (wanted.Edited && !now.Edited)
            {
                item.UpdateDate = DateTime.UtcNow;
            }

            var before = eventMessages.Get().Count;
            OperationResult result = service.Save(item, admin.Id);
            if (!result.Success)
            {
                return Failed(Refused("Saving", result.Result, before));
            }
        }

        // Only the bin itself can be moved into; an item under something that is in it stays where it is.
        if (target.Trashed && RewindUndoPlanner.IsBin(target.ParentKey) && await TrashAsync(type, key, admin) is { } trashError)
        {
            return Failed(trashError);
        }

        RewindState after = State(type, Reload());
        IReadOnlyList<string> missing = RewindUndoPlanner.NotRestored(
            skip.Templates(target, after.TemplateId, after.PublishedTemplateId),
            after,
            skip.Aliases,
            skip.Cultures);
        if (missing.Count > 0)
        {
            return Failed($"Umbraco did not put back {string.Join(" or ", missing)}, so nothing was changed.");
        }

        // In the bin nothing is published, so the mark says nothing there.
        if (!target.Trashed && after.Edited != target.Edited)
        {
            logger.LogWarning("Rewind put {Type} {Key} back, but its mark for unpublished changes differs.", type, key);
        }

        return new RewindRestored(null, skip.Names, after);
    }

    // Media has no drafts or versions to put back through the services without its files, so only its place is.
    private async Task<RewindRestored> RestoreMediaAsync(
        Guid key,
        RewindState target,
        IUser admin)
    {
        if (media.GetById(key) is not { } item)
        {
            return Failed(Gone);
        }

        var error = target.Trashed
            ? await TrashAsync(RewindItemType.Media, key, admin)
            : await PlaceAsync(RewindItemType.Media, item, target.ParentKey, admin);
        if (error is not null)
        {
            return Failed(error);
        }

        RewindState after = State(RewindItemType.Media, media.GetById(key) ?? throw new InvalidOperationException(Gone));
        if (after.Trashed != target.Trashed || (!target.Trashed && after.ParentKey != target.ParentKey))
        {
            return Failed("Umbraco did not put it back where it was, so nothing was changed.");
        }

        return new RewindRestored(null, RewindUndoPlanner.ChangedProperties(target, after), after);
    }

    // Under the parent it had, out of the bin when it is there.
    private async Task<string?> PlaceAsync(RewindItemType type, IContentBase item, Guid? parentKey, IUser admin)
    {
        var parentId = Constants.System.Root;
        if (parentKey is { } parent)
        {
            UmbracoObjectTypes holder = type switch
            {
                RewindItemType.Element => UmbracoObjectTypes.ElementContainer,
                RewindItemType.Media => UmbracoObjectTypes.Media,
                _ => UmbracoObjectTypes.Document,
            };
            if (entities.Get(parent, holder) is not { } found)
            {
                return "Its old parent is gone.";
            }

            parentId = found.Id;
        }

        if (!item.Trashed && item.ParentId == parentId)
        {
            return null;
        }

        var before = eventMessages.Get().Count;
        object? refused;
        if (item is IElement)
        {
            var moved = item.Trashed
                ? await elementEditing.RestoreAsync(item.Key, parentKey, admin.Key)
                : await elementEditing.MoveAsync(item.Key, parentKey, admin.Key);
            refused = moved.Success ? null : moved.Result;
        }
        else if (item is IContent document)
        {
            OperationResult moved = documents.Move(document, parentId, admin.Id);
            refused = moved.Success ? null : moved.Result;
        }
        else
        {
            var moved = media.Move((IMedia)item, parentId, admin.Id);
            refused = moved.Success ? null : moved.Result?.Result;
        }

        return refused is null ? null : Refused("Moving it back", refused, before);
    }

    private string? Unpublish<TContent>(
        IPublishableContentService<TContent> service,
        TContent item,
        string culture,
        IUser admin)
        where TContent : class, IPublishableContentBase
    {
        // As Umbraco's own unpublishing does; its content service doesn't ask.
        if (contentSettings.CurrentValue.DisableUnpublishWhenReferenced
            && relations.IsRelated(item.Id, RelationDirectionFilter.Child))
        {
            return "Unpublishing was refused: other items refer to it.";
        }

        var before = eventMessages.Get().Count;
        PublishResult result = service.Unpublish(item, culture, admin.Id);

        return result.Success ? null : Refused("Unpublishing", result, before);
    }

    /// <summary>What of a target can't be written to the item as its type is now.</summary>
    internal sealed record Skip(HashSet<string> Aliases, HashSet<string> Cultures, bool Template, bool PublishedTemplate)
    {
        public IReadOnlyList<string> Names =>
        [
            .. Aliases.Order(StringComparer.OrdinalIgnoreCase),
            .. Cultures.Order(StringComparer.OrdinalIgnoreCase).Select(culture => $"language {culture}"),
            .. Template || PublishedTemplate ? ["template"] : Array.Empty<string>(),
        ];

        /// <summary><paramref name="state"/> with the given templates in place of those that can't be written.</summary>
        public RewindState Templates(RewindState state, int? draft, int? published) => state with
        {
            TemplateId = Template ? draft : state.TemplateId,
            PublishedTemplateId = PublishedTemplate ? published : state.PublishedTemplateId,
        };
    }

    /// <summary>
    /// What of <paramref name="target"/> the item can't take: languages that are gone, properties its type no longer has
    /// or no longer keeps the same way, and templates that don't exist.
    /// </summary>
    internal static Skip Unwritable(
        IContentBase item,
        RewindState target,
        IReadOnlySet<string> installed,
        Func<int, bool> templateExists,
        int? publishedTemplate = null)
    {
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cultures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        cultures.UnionWith(target.CultureNames.Keys.Where(culture => !installed.Contains(culture)));
        foreach (RewindValue value in target.Values)
        {
            if (value.Culture is not null && !installed.Contains(value.Culture))
            {
                cultures.Add(value.Culture);
            }
            else if (Property(item, value.Alias) is not { } property
                || !property.PropertyType.SupportsVariation(value.Culture, value.Segment)
                || !Fits(value.Kind, property.PropertyType.ValueStorageType))
            {
                aliases.Add(value.Alias);
            }
        }

        var page = item as IContent;
        bool Gone(int? wanted, int? current) => page is not null && wanted is { } id && id != current && !templateExists(id);

        return new Skip(
            aliases,
            cultures,
            Gone(target.TemplateId, page?.TemplateId),
            Gone(target.PublishedTemplateId, publishedTemplate));
    }

    // Puts either the target's published side or its drafts on the item, as values that aren't stored yet.
    internal static void Write(IContentBase item, RewindState target, Skip skip, bool published)
    {
        if (item is IPublishableContentBase publishable && publishable.ContentType.VariesByCulture())
        {
            foreach ((string culture, string name) in published ? target.PublishedCultureNames : target.CultureNames)
            {
                publishable.SetCultureName(name, culture);
            }

            if (!published)
            {
                // A language added since: without a name and values it is gone from the draft.
                string[] added = publishable.CultureInfos?.Keys
                    .Where(culture => !target.CultureNames.Keys.Contains(culture, StringComparer.OrdinalIgnoreCase)
                        && !skip.Cultures.Contains(culture))
                    .ToArray() ?? [];
                foreach (string culture in added)
                {
                    publishable.SetCultureName(null, culture);
                }
            }
        }

        if ((published ? target.PublishedName : target.Name) is { } itemName)
        {
            item.Name = itemName;
        }

        // Publishing takes the template the item has, so the published side brings its own.
        var template = published ? target.PublishedTemplateId : target.TemplateId;
        if (item is IContent page && page.TemplateId != template)
        {
            page.TemplateId = template;
        }

        static (string, string?, string?) Slot(string alias, string? culture, string? segment) =>
            (alias.ToUpperInvariant(), culture?.ToUpperInvariant(), segment?.ToUpperInvariant());

        Dictionary<(string, string?, string?), RewindValue> wanted = target.Values
            .ToDictionary(value => Slot(value.Alias, value.Culture, value.Segment));
        // Every value the item has, so that one filled in since is emptied, and every value the target has.
        var slots = item.Properties
            .SelectMany(property => property.Values.Select(value => (property.Alias, value.Culture, value.Segment)))
            .Concat(target.Values.Select(value => (value.Alias, value.Culture, value.Segment)))
            .DistinctBy(slot => Slot(slot.Alias, slot.Culture, slot.Segment))
            .ToList();
        foreach ((string alias, string? culture, string? segment) in slots)
        {
            if (skip.Aliases.Contains(alias)
                || (culture is not null && skip.Cultures.Contains(culture))
                || (published && culture is not null
                    && !target.PublishedCultureNames.Keys.Contains(culture, StringComparer.OrdinalIgnoreCase))
                || Property(item, alias) is not { } property
                || !property.PropertyType.SupportsVariation(culture, segment))
            {
                continue;
            }

            RewindValue? value = wanted.GetValueOrDefault(Slot(alias, culture, segment));
            var text = published ? value?.Published : value?.Draft;
            item.SetValue(property.Alias, text is null ? null : Parse(value!.Kind, text), culture, segment);
        }
    }

    private static IProperty? Property(IContentBase item, string alias) =>
        item.Properties.FirstOrDefault(property => string.Equals(property.Alias, alias, StringComparison.OrdinalIgnoreCase));

    private static bool Fits(string kind, ValueStorageType storage) => kind switch
    {
        "int" => storage == ValueStorageType.Integer,
        "decimal" => storage == ValueStorageType.Decimal,
        "date" => storage == ValueStorageType.Date,
        _ => storage is ValueStorageType.Nvarchar or ValueStorageType.Ntext,
    };

    private static object Parse(string kind, string text) => kind switch
    {
        "int" => int.Parse(text, CultureInfo.InvariantCulture),
        "decimal" => decimal.Parse(text, CultureInfo.InvariantCulture),
        "date" => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        _ => text,
    };

    private IContentBase? Find(RewindItemType type, Guid key) => type switch
    {
        RewindItemType.Document => documents.GetById(key),
        RewindItemType.Element => elements.GetById(key),
        _ => media.GetById(key),
    };

    private RewindState State(RewindItemType type, IContentBase item) =>
        RewindState.From(
            item,
            RewindContentAccess.ParentKey(type, item.ParentId, ids.GetKeyForId),
            RewindContentAccess.PublishedTemplate(item, documents.GetVersion));

    // The result and whatever an event handler said while it ran.
    private string Refused(string step, object? result, int messagesBefore)
    {
        var said = eventMessages.Get().GetAll()
            .Skip(messagesBefore)
            .Select(message => $"{message.Category}: {message.Message}");

        return string.Join(". ", new[] { $"{step} was refused ({result})" }.Concat(said));
    }

    private string Refused(string step, PublishResult result, int messagesBefore)
    {
        var invalid = string.Join(", ", result.InvalidProperties?.Select(property => property.Alias) ?? []);
        var text = Refused(step, (object)result.Result, messagesBefore);

        return invalid.Length == 0 ? text : $"{text}. Invalid: {invalid}";
    }
}
