using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.Entities;
using Umbraco.Cms.Core.Notifications;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// Tells the recorder what Umbraco is doing. The "-ing" notifications run inside the save's transaction and the "-ed"
/// ones after it. Nothing may be thrown from here, as that would fail the save. Deletes are taken together, as emptying
/// a recycle bin raises one notification per item.
/// </summary>
public sealed class RewindNotificationHandlers(
    RewindRecorder recorder,
    IRewindCallerProvider callers,
    IHttpContextAccessor http,
    ILogger<RewindNotificationHandlers> logger) :
    INotificationHandler<ContentSavingNotification>,
    INotificationHandler<ContentPublishingNotification>,
    INotificationHandler<ContentPublishedNotification>,
    INotificationHandler<ContentUnpublishingNotification>,
    INotificationHandler<ContentMovingNotification>,
    INotificationHandler<ContentMovingToRecycleBinNotification>,
    INotificationHandler<ContentCopiedNotification>,
    INotificationHandler<ContentDeletedNotification>,
    INotificationHandler<ElementSavingNotification>,
    INotificationHandler<ElementPublishingNotification>,
    INotificationHandler<ElementUnpublishingNotification>,
    INotificationHandler<ElementMovingNotification>,
    INotificationHandler<ElementMovingToRecycleBinNotification>,
    INotificationHandler<ElementCopiedNotification>,
    INotificationHandler<ElementDeletedNotification>,
    INotificationHandler<MediaSavingNotification>,
    INotificationHandler<MediaMovingNotification>,
    INotificationHandler<MediaMovingToRecycleBinNotification>,
    INotificationHandler<MediaDeletedNotification>,
    INotificationHandler<ContentTypeSavedNotification>,
    INotificationHandler<ContentTypeDeletedNotification>,
    INotificationHandler<MediaTypeSavedNotification>,
    INotificationHandler<MediaTypeDeletedNotification>,
    INotificationHandler<DataTypeSavedNotification>,
    INotificationHandler<DataTypeDeletedNotification>,
    INotificationHandler<TemplateSavedNotification>,
    INotificationHandler<TemplateDeletedNotification>,
    INotificationHandler<DictionaryItemSavedNotification>,
    INotificationHandler<DictionaryItemDeletedNotification>,
    INotificationHandler<EntityContainerMovedNotification>,
    INotificationHandler<EntityContainerMovedToRecycleBinNotification>
{
    public void Handle(ContentSavingNotification notification) =>
        Safely(() => Touching(RewindItemType.Document, notification.SavedEntities));

    public void Handle(ContentPublishingNotification notification) =>
        Safely(() => Touching(RewindItemType.Document, notification.PublishedEntities, background: true));

    public void Handle(ContentPublishedNotification notification) => Safely(() =>
    {
        if (!callers.HasCurrentUser)
        {
            recorder.BackgroundPublished(
                notification.PublishedEntities.Select(item => (item.Key, item.WriterId)).ToArray(),
                notification.IncludeDescendants);
        }
    });

    public void Handle(ContentUnpublishingNotification notification) =>
        Safely(() => Touching(RewindItemType.Document, notification.UnpublishedEntities));

    public void Handle(ContentMovingNotification notification) =>
        Safely(() => Touching(RewindItemType.Document, notification.MoveInfoCollection.Select(move => move.Entity)));

    public void Handle(ContentMovingToRecycleBinNotification notification) =>
        Safely(() => Touching(RewindItemType.Document, notification.MoveInfoCollection.Select(move => move.Entity)));

    public void Handle(ContentCopiedNotification notification) =>
        Safely(() => Copied(RewindItemType.Document, notification.Copy.Key));

    public void Handle(ContentDeletedNotification notification) => Handle([notification]);

    public void Handle(IEnumerable<ContentDeletedNotification> notifications) =>
        Safely(() => Deleted(RewindItemType.Document, notifications.SelectMany(deleted => deleted.DeletedEntities)));

    public void Handle(ElementSavingNotification notification) =>
        Safely(() => Touching(RewindItemType.Element, notification.SavedEntities));

    public void Handle(ElementPublishingNotification notification) =>
        Safely(() => Touching(RewindItemType.Element, notification.PublishedEntities));

    public void Handle(ElementUnpublishingNotification notification) =>
        Safely(() => Touching(RewindItemType.Element, notification.UnpublishedEntities));

    public void Handle(ElementMovingNotification notification) =>
        Safely(() => Touching(RewindItemType.Element, notification.MoveInfoCollection.Select(move => move.Entity)));

    public void Handle(ElementMovingToRecycleBinNotification notification) =>
        Safely(() => Touching(RewindItemType.Element, notification.MoveInfoCollection.Select(move => move.Entity)));

    public void Handle(ElementCopiedNotification notification) =>
        Safely(() => Copied(RewindItemType.Element, notification.Copy.Key));

    public void Handle(ElementDeletedNotification notification) => Handle([notification]);

    public void Handle(IEnumerable<ElementDeletedNotification> notifications) =>
        Safely(() => Deleted(RewindItemType.Element, notifications.SelectMany(deleted => deleted.DeletedEntities)));

    public void Handle(MediaSavingNotification notification) =>
        Safely(() => Touching(RewindItemType.Media, notification.SavedEntities));

    public void Handle(MediaMovingNotification notification) =>
        Safely(() => Touching(RewindItemType.Media, notification.MoveInfoCollection.Select(move => move.Entity)));

    public void Handle(MediaMovingToRecycleBinNotification notification) =>
        Safely(() => Touching(RewindItemType.Media, notification.MoveInfoCollection.Select(move => move.Entity)));

    public void Handle(MediaDeletedNotification notification) => Handle([notification]);

    public void Handle(IEnumerable<MediaDeletedNotification> notifications) =>
        Safely(() => Deleted(RewindItemType.Media, notifications.SelectMany(deleted => deleted.DeletedEntities)));

    public void Handle(ContentTypeSavedNotification notification) =>
        Safely(() => Saved(RewindItemType.DocumentType, notification.SavedEntities, item => item.Name));

    public void Handle(ContentTypeDeletedNotification notification) =>
        Safely(() => Gone(RewindItemType.DocumentType, notification.DeletedEntities, item => item.Name));

    public void Handle(MediaTypeSavedNotification notification) =>
        Safely(() => Saved(RewindItemType.MediaType, notification.SavedEntities, item => item.Name));

    public void Handle(MediaTypeDeletedNotification notification) =>
        Safely(() => Gone(RewindItemType.MediaType, notification.DeletedEntities, item => item.Name));

    public void Handle(DataTypeSavedNotification notification) =>
        Safely(() => Saved(RewindItemType.DataType, notification.SavedEntities, item => item.Name));

    public void Handle(DataTypeDeletedNotification notification) =>
        Safely(() => Gone(RewindItemType.DataType, notification.DeletedEntities, item => item.Name));

    public void Handle(TemplateSavedNotification notification) =>
        Safely(() => Saved(RewindItemType.Template, notification.SavedEntities, item => item.Name));

    public void Handle(TemplateDeletedNotification notification) =>
        Safely(() => Gone(RewindItemType.Template, notification.DeletedEntities, item => item.Name));

    public void Handle(DictionaryItemSavedNotification notification) =>
        Safely(() => Saved(RewindItemType.DictionaryItem, notification.SavedEntities, item => item.ItemKey));

    public void Handle(DictionaryItemDeletedNotification notification) =>
        Safely(() => Gone(RewindItemType.DictionaryItem, notification.DeletedEntities, item => item.ItemKey));

    public void Handle(EntityContainerMovedNotification notification) =>
        Safely(() => Folders(notification.MoveInfoCollection.Select(move => move.Entity), RewindWhat.Moved));

    public void Handle(EntityContainerMovedToRecycleBinNotification notification) =>
        Safely(() => Folders(notification.MoveInfoCollection.Select(move => move.Entity), RewindWhat.Trashed));

    private void Touching<T>(RewindItemType type, IEnumerable<T> items, bool background = false)
        where T : IContentBase
    {
        Followed();
        var all = items.ToArray();
        var stored = new Dictionary<Guid, Func<bool>>();
        foreach (T item in all)
        {
            stored[item.Key] = RewindStored.Check(item);
        }

        recorder.Touching(
            type,
            all.Where(item => item.HasIdentity).Select(item => item.Key).ToArray(),
            all.Where(item => !item.HasIdentity).Select(item => item.Key).ToArray(),
            background,
            stored);
    }

    private void Copied(RewindItemType type, Guid copy)
    {
        Followed();
        recorder.Touching(type, [], [copy]);
    }

    private void Deleted<T>(RewindItemType type, IEnumerable<T> items)
        where T : IContentBase
    {
        Followed();
        recorder.Deleted(type, items.Select(item => (item.Key, item.Name ?? string.Empty)).ToArray());
    }

    // The request's tool is not listed on top of what is recorded from here.
    private void Followed() => RewindFollowed.Mark(http.HttpContext);

    private void Saved<T>(RewindItemType type, IEnumerable<T> items, Func<T, string?> name)
        where T : IEntity, IRememberBeingDirty
    {
        foreach (T item in items)
        {
            Followed();
            // An id that was set during this save means the item is new.
            RewindWhat what = item.WasPropertyDirty(nameof(IEntity.Id)) ? RewindWhat.Created : RewindWhat.Edited;
            recorder.Listed(type, item.Key, name(item) ?? string.Empty, what);
        }
    }

    private void Gone<T>(RewindItemType type, IEnumerable<T> items, Func<T, string?> name)
        where T : IEntity
    {
        foreach (T item in items)
        {
            Followed();
            recorder.Listed(type, item.Key, name(item) ?? string.Empty, RewindWhat.Deleted);
        }
    }

    // Umbraco raises these for every kind of folder; only element folders hold content.
    private void Folders(IEnumerable<EntityContainer> folders, RewindWhat what)
    {
        foreach (EntityContainer folder in folders.Where(folder => folder.ContainedObjectType == Constants.ObjectTypes.Element))
        {
            Followed();
            recorder.Listed(RewindItemType.ElementFolder, folder.Key, folder.Name ?? string.Empty, what);
        }
    }

    private void Safely(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            logger.LogError("Rewind could not follow a change. {Failure}", RewindLog.Describe(ex));
        }
    }
}
