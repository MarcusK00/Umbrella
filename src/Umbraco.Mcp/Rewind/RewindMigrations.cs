using NPoco;
using Umbraco.Cms.Core.Packaging;
using Umbraco.Cms.Infrastructure.Migrations;
using Umbraco.Cms.Infrastructure.Persistence.DatabaseAnnotations;

namespace Umbraco.Mcp.Rewind;

/// <summary>
/// The add-on's database migrations. Umbraco finds the plan and runs what is new at startup. The plan's name is where the
/// reached step is stored, so it must not change.
/// </summary>
public sealed class RewindMigrationPlan : PackageMigrationPlan
{
    private const string Package = "Umbraco.Community.Umbrella";

    public RewindMigrationPlan()
        : base(Package, Package, Package)
    {
    }

    protected override void DefinePlan() =>
        To<CreateRewindTables>("rewind-tables").To<AddRewindDetail>("rewind-detail");
}

/// <summary>Creates Rewind's tables, leaving one that is already there alone.</summary>
public sealed class CreateRewindTables(IMigrationContext context) : AsyncMigrationBase(context)
{
    protected override Task MigrateAsync()
    {
        if (!TableExists(RewindSessionDto.Table))
        {
            Create.Table<RewindSessionDto>().Do();
        }

        if (!TableExists(RewindChangeDto.Table))
        {
            Create.Table<RewindChangeDto>().Do();
        }

        return Task.CompletedTask;
    }
}

/// <summary>Adds what tools and requests say about a change. A site that has just made the tables has the column already.</summary>
public sealed class AddRewindDetail(IMigrationContext context) : AsyncMigrationBase(context)
{
    protected override Task MigrateAsync()
    {
        if (!ColumnExists(RewindChangeDto.Table, RewindChangeDto.DetailColumn))
        {
            AddColumn<RewindChangeDto>(RewindChangeDto.Table, RewindChangeDto.DetailColumn);
        }

        return Task.CompletedTask;
    }
}

/// <summary>A row of <c>umbrellaSession</c>: a <see cref="RewindSession"/>.</summary>
[TableName(Table)]
[PrimaryKey("id", AutoIncrement = false)]
[ExplicitColumns]
internal sealed class RewindSessionDto
{
    public const string Table = "umbrellaSession";
    public const int TextLength = 255;

    [Column("id")]
    [PrimaryKeyColumn(AutoIncrement = false, Name = "PK_umbrellaSession")]
    public Guid Id { get; set; }

    [Column("userKey")]
    public Guid UserKey { get; set; }

    [Column("clientSessionId")]
    [NullSetting(NullSetting = NullSettings.Null)]
    public Guid? ClientSessionId { get; set; }

    [Column("clientName")]
    [Length(TextLength)]
    [NullSetting(NullSetting = NullSettings.Null)]
    public string? ClientName { get; set; }

    [Column("firstChange")]
    public DateTime FirstChange { get; set; }

    [Column("lastChange")]
    [Index(IndexTypes.NonClustered, Name = "IX_umbrellaSession_lastChange")]
    public DateTime LastChange { get; set; }

    [Column("closed")]
    public bool Closed { get; set; }

    [Column("incomplete")]
    public bool Incomplete { get; set; }
}

/// <summary>A row of <c>umbrellaChange</c>: a <see cref="RewindChange"/>.</summary>
[TableName(Table)]
[PrimaryKey("id", AutoIncrement = false)]
[ExplicitColumns]
internal sealed class RewindChangeDto
{
    public const string Table = "umbrellaChange";
    public const string DetailColumn = "detail";

    [Column("id")]
    [PrimaryKeyColumn(AutoIncrement = false, Name = "PK_umbrellaChange")]
    public Guid Id { get; set; }

    [Column("sessionId")]
    [ForeignKey(typeof(RewindSessionDto), Name = "FK_umbrellaChange_umbrellaSession")]
    [Index(IndexTypes.UniqueNonClustered, Name = "IX_umbrellaChange_item", ForColumns = "sessionId,itemType,itemKey")]
    public Guid SessionId { get; set; }

    // For finding every session's change of an item that is deleted for good.
    [Column("itemType")]
    [Index(IndexTypes.NonClustered, Name = "IX_umbrellaChange_key", ForColumns = "itemType,itemKey")]
    public int ItemType { get; set; }

    [Column("itemKey")]
    public Guid ItemKey { get; set; }

    [Column("name")]
    [Length(RewindSessionDto.TextLength)]
    public string Name { get; set; } = string.Empty;

    [Column("what")]
    public int What { get; set; }

    [Column("editedInBetweenBy")]
    [Length(RewindSessionDto.TextLength)]
    [NullSetting(NullSetting = NullSettings.Null)]
    public string? EditedInBetweenBy { get; set; }

    [Column("snapshot")]
    [SpecialDbType(SpecialDbTypes.NVARCHARMAX)]
    [NullSetting(NullSetting = NullSettings.Null)]
    public string? Snapshot { get; set; }

    [Column("tooLarge")]
    public bool TooLarge { get; set; }

    [Column("fingerprint")]
    [NullSetting(NullSetting = NullSettings.Null)]
    public string? Fingerprint { get; set; }

    [Column("firstAt")]
    public DateTime FirstAt { get; set; }

    [Column("lastAt")]
    public DateTime LastAt { get; set; }

    [Column("undoneAt")]
    [NullSetting(NullSetting = NullSettings.Null)]
    public DateTime? UndoneAt { get; set; }

    [Column("undoneBy")]
    [Length(RewindSessionDto.TextLength)]
    [NullSetting(NullSetting = NullSettings.Null)]
    public string? UndoneBy { get; set; }

    [Column(DetailColumn)]
    [SpecialDbType(SpecialDbTypes.NVARCHARMAX)]
    [NullSetting(NullSetting = NullSettings.Null)]
    public string? Detail { get; set; }
}
