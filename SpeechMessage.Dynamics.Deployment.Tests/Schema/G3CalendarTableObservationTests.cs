/*
檔案整體說明
目的與定位：驗證同輪行事曆 CreateEntity 兩來源讀回的離線驗證器。
主要功能與流程：建立獨占的合成 SDK 純值，包含四個既有查閱端點、封存的停事表、正式回應形狀、
七個多型欄、八個選項、十六個 filter 及二十一個 step。核對原根識別及同輪的新表、主欄 ID。
使用邊界與維護：測試不連 D365，不讀環境變數、不使用真實資料或工作區封存。逐案注入來源、
正式 ID、原欄、原註冊或根模式漂移並斷言整次拒絕。沒有背景工作、串流或跨測試資源。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Flow = SpeechMessage.Dynamics.Deployment.Schema.G3SamplingContinuation;
using Scalar = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Scalar;
using Snapshot = SpeechMessage.Dynamics.Deployment.UiMetadataPublicationGuard.Snapshot;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>用純值驗證雙來源的已核定建表增量及未變的原端點。</summary>
public sealed class G3CalendarTableObservationTests
{
    private const string Table = "new_calendarevent";
    private const string AttributeRootPrefix = Table + ".Attributes[id:";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly string[] Endpoints = ["account", "contact", "list", "new_approval", "new_blockeddate"];
    private static readonly (string Entity, string Field)[] Lookups =
    [
        ("asyncoperation", "regardingobjectid"), ("bulkdeletefailure", "regardingobjectid"),
        ("mailboxtrackingfolder", "regardingobjectid"), ("principalobjectattributeaccess", "objectid"),
        ("processsession", "regardingobjectid"), ("syncerror", "regardingobjectid"), ("userentityinstancedata", "objectid")
    ];
    private static readonly (string Entity, string Field)[] Choices =
    [
        ("duplicaterule", "matchingentitytypecode"), ("duplicaterule", "baseentitytypecode"), ("importmap", "targetentity"),
        ("msdyn_callablecontext", "msdyn_EntityOTC"), ("msdyn_playbookactivity", "msdyn_activityType"),
        ("similarityrule", "baseentitytypecode"), ("similarityrule", "matchingentitytypecode"), ("sla", "objecttypecode")
    ];

    /// <summary>雙來源具有正式回應、原端點等值及核定原生差異時，只回傳可釘選根與雙來源摘要。</summary>
    [Fact]
    public void Returns_Only_Exact_Same_Run_Table_With_Known_Native_Changes()
    {
        var fixture = Build();
        var result = G3CalendarTableObservation.Compare(fixture.Entity, fixture.Before, fixture.After,
            fixture.EntityId, fixture.MainId, CancellationToken.None);
        Assert.Equal(fixture.EntityId, result.EntityId);
        Assert.Equal(fixture.MainId, result.PrimaryAttributeId);
        Assert.Equal(fixture.ObjectTypeCode, result.ObjectTypeCode);
        Assert.Equal(fixture.Root, result.Root);
        Assert.Equal(result.PublishedSha256, result.WorkingSha256);
        Assert.Matches("^[A-F0-9]{64}$", result.PublishedSha256);
    }

    /// <summary>重播已封存的實機建表原件。從單一唯讀 handle 還原投影，未提供本機原件時維持明確略過。</summary>
    [CalendarTableArchiveFact]
    public void Replays_The_Official_Calendar_Table_Response()
    {
        var directory = Environment.GetEnvironmentVariable("GS2_G3_CALENDAR_TABLE_ARCHIVE")!;
        var definition = SchemaFiles.LoadG3ProductPhase(DeploymentCli.FindRepositoryRoot());
        var entity = definition.Entities.Single(row => row.LogicalName == Table);
        var before = Read("before-working.json", "2E7B117AE4D5A4FD4C4E26A479D200FE8D519D2811E8045E8B63E27BEC51BAC4");
        var after = Read("table-working.json", "C00EF31A47EB7392961CEC643353C95D3980DB2F6D2138A3990D4BD780613AA4");
        var proof = G3CalendarTableObservation.Compare(entity, new(before, before), new(after, after),
            new("40dfd8b0-2bf2-f111-8cd3-00155d007916"), new("41dfd8b0-2bf2-f111-8cd3-00155d007916"), default);
        Assert.Equal(10159, proof.ObjectTypeCode);

        Flow.Source Read(string file, string sha)
        {
            using var stream = File.OpenRead(Path.Combine(directory, file));
            Assert.Equal(sha, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)));
            stream.Position = 0;
            using var document = System.Text.Json.JsonDocument.Parse(stream);
            return G3SamplingRecovery.ReadSource(document.RootElement, default);
        }
    }

    /// <summary>證據路徑僅在離線回放時明確指定，測試不讀取現場連線設定。</summary>
    public sealed class CalendarTableArchiveFactAttribute : FactAttribute
    {
        /// <summary>未提供當次原件時顯示明確略過原因。</summary>
        public CalendarTableArchiveFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GS2_G3_CALENDAR_TABLE_ARCHIVE")))
                Skip = "Official calendar table archive was not provided.";
        }
    }

    /// <summary>原端點、停事樣本、任一來源、新表的 raw 身分與集合或既有註冊有漂移須整案拒絕。</summary>
    [Theory]
    [InlineData("account")]
    [InlineData("contact")]
    [InlineData("list")]
    [InlineData("new_approval")]
    [InlineData("new_blockeddate")]
    [InlineData("extra-wire")]
    [InlineData("nested-wire")]
    [InlineData("missing-wire")]
    [InlineData("raw-type")]
    [InlineData("raw-main")]
    [InlineData("main-is-not-primary")]
    [InlineData("wrong-table-label")]
    [InlineData("wrong-main-label")]
    [InlineData("unexpected-notes")]
    [InlineData("unexpected-custom-field")]
    [InlineData("different-source")]
    [InlineData("different-budget")]
    [InlineData("old-step")]
    [InlineData("native-step")]
    [InlineData("native-message")]
    [InlineData("native-filter")]
    [InlineData("native-lookup")]
    [InlineData("native-choice")]
    [InlineData("root-id")]
    [InlineData("root-behavior")]
    [InlineData("root-parent")]
    public void Rejects_Changed_Endpoints_Registrations_And_Table_Shape(string fault)
    {
        var fixture = Build();
        var source = fixture.After.Working;
        var meta = source.Metadata;
        var wire = new Dictionary<string, Scalar>(source.Wire.Values, StringComparer.Ordinal);
        var main = AttributeRootPrefix + fixture.MainId.ToString("D") + "]";
        if (Endpoints.Contains(fault, StringComparer.Ordinal))
            wire[fault + ".IsManaged"] = new("System.Boolean", true);
        else
            switch (fault)
            {
                case "extra-wire": wire.Add(Table + ".UnrecognizedCalendarNode", new("System.Boolean", true)); break;
                case "nested-wire": wire.Add(main + ".RequiredLevel.Bogus", new("System.Boolean", true)); break;
                case "missing-wire": Assert.True(wire.Remove(Table + ".Description")); break;
                case "raw-type": wire[Table + ".ObjectTypeCode"] = new("System.String", "invalid-object-type"); break;
                case "raw-main": wire[main + ".MetadataId"] = new("System.Guid", fixture.EntityId); break;
                case "wrong-table-label": wire[Table + ".DisplayCollectionName.UserLocalizedLabel.Label"] = new("System.String", "其他名稱"); break;
                case "wrong-main-label": wire[main + ".DisplayName.UserLocalizedLabel.Label"] = new("System.String", "其他主欄"); break;
                case "unexpected-notes": wire[Table + ".HasNotes"] = new("System.Boolean", true); break;
                case "main-is-not-primary": wire[main + ".IsPrimaryName"] = new("System.Boolean", false); break;
                case "unexpected-custom-field": wire[main + ".LogicalName"] = new("System.String", "new_eventtype"); break;
                case "different-source": wire[Table + ".IsAuditEnabled.Value"] = new("System.Boolean", false); break;
                case "old-step": meta = meta with { Steps = ChangeStep(meta, step => fixture.Before.Working.Metadata.Steps.Contains(step), step => step with { Rank = 2 }) }; break;
                case "native-step": meta = meta with { Steps = ChangeStep(meta, step => !fixture.Before.Working.Metadata.Steps.Contains(step), step => step with { Rank = 2 }) }; break;
                case "native-message": meta = meta with { Steps = ChangeStep(meta, step => !fixture.Before.Working.Metadata.Steps.Contains(step), step => step with { MessageId = Guid.NewGuid() }) }; break;
                case "native-filter": meta = meta with { Filters = meta.Filters.Where(filter => filter.Id != fixture.NativeFilterId).ToArray() }; break;
                case "native-lookup": meta = BreakNative(meta, Lookups[0], row => row with { Targets = ["account", "contact", Table] }); break;
                case "native-choice": meta = BreakNative(meta, Choices[0], row => row with { Options = [1, fixture.ObjectTypeCode + 1] }); break;
                case "root-id": meta = ChangeRoot(fixture, meta, root => root with { Id = Guid.NewGuid() }); break;
                case "root-behavior": meta = ChangeRoot(fixture, meta, root => root with { RootBehavior = 2 }); break;
                case "root-parent": meta = ChangeRoot(fixture, meta, root => root with { RootId = Guid.NewGuid() }); break;
            }
        var changed = new Flow.Source(meta, new Snapshot(wire) { CapturedBytes = fault == "different-budget" ? 1 : 0 });
        // 等值來源仍不能掩蓋原基準或原生形狀的漂移；根 ID 則須在兩來源一致。
        var after = fault is "root-id" or "different-source" or "different-budget" ? fixture.After with { Working = changed } : new(changed, changed);
        Assert.Throws<InvalidDataException>(() => G3CalendarTableObservation.Compare(fixture.Entity, fixture.Before, after,
            fixture.EntityId, fixture.MainId, CancellationToken.None));
    }

    /// <summary>收據的正式表 ID 或主欄 ID 有缺失、對調及換鍵時不得依表名回推。</summary>
    [Fact]
    public void Rejects_Empty_Swapped_And_Replacement_Response_Ids()
    {
        var f = Build();
        foreach (var (tableId, primaryId) in new[]
        {
            (Guid.Empty, f.MainId), (f.EntityId, Guid.Empty), (f.MainId, f.EntityId), (Guid.NewGuid(), f.MainId),
            (f.EntityId, Guid.NewGuid()), (f.EntityId, f.EntityId)
        })
            Assert.Throws<InvalidDataException>(() => G3CalendarTableObservation.Compare(f.Entity, f.Before, f.After,
                tableId, primaryId, CancellationToken.None));
    }

    /// <summary>原基準未具完整兩來源或 owner 已取消時不得發布部分證據。</summary>
    [Fact]
    public void Rejects_Unproven_Baseline_And_Propagates_Cancellation()
    {
        var f = Build();
        var wire = new Dictionary<string, Scalar>(f.Before.Working.Wire.Values, StringComparer.Ordinal);
        Assert.True(wire.Remove("new_blockeddate.Privileges"));
        var shortSource = f.Before.Working with { Wire = new Snapshot(wire) };
        Assert.Throws<InvalidDataException>(() => G3CalendarTableObservation.Compare(f.Entity, new(shortSource, shortSource), f.After,
            f.EntityId, f.MainId, CancellationToken.None));
        Assert.Throws<OperationCanceledException>(() => G3CalendarTableObservation.Compare(f.Entity, f.Before, f.After,
            f.EntityId, f.MainId, new CancellationToken(true)));
    }

    /// <summary>只修改第一筆符合故障情境的 step，保留其餘回條及正式識別。</summary>
    private static SchemaStepState[] ChangeStep(SchemaSnapshot original, Func<SchemaStepState, bool> predicate,
        Func<SchemaStepState, SchemaStepState> edit)
    {
        var selected = original.Steps.First(predicate);
        return original.Steps.Select(step => step == selected ? edit(step) : step).ToArray();
    }

    /// <summary>修改唯一已核定的原生欄並保留集合原順序。</summary>
    private static SchemaSnapshot BreakNative(SchemaSnapshot original, (string Entity, string Field) target,
        Func<SchemaFieldState, SchemaFieldState> edit) => original with
    {
        Entities = original.Entities.Select(entity => entity.LogicalName != target.Entity ? entity : entity with
        {
            Fields = entity.Fields.Select(field => field.LogicalName != target.Field ? field : edit(field)).ToArray()
        }).ToArray()
    };

    /// <summary>保留所有原元件，只注入新表根回條漂移。</summary>
    private static SchemaSnapshot ChangeRoot(Fixture fixture, SchemaSnapshot original,
        Func<SchemaComponentState, SchemaComponentState> edit) => original with
    {
        Components = original.Components.Select(root => root == fixture.Root ? edit(root) : root).ToArray()
    };

    /// <summary>合成完整有界的兩來源；新註冊複製既有 peer 的形狀，但有自己正式 ID。</summary>
    private static Fixture Build()
    {
        const int objectTypeCode = 10159;
        var entityId = Guid.NewGuid();
        var primaryId = Guid.NewGuid();
        var spec = new SchemaEntity
        {
            LogicalName = Table, DisplayName = "行事曆事件", PluralName = "行事曆事件", IsNew = true, PrimaryName = "new_name",
            OwnershipType = "UserOwned", Audit = true, Fields =
            [new SchemaField { LogicalName = "new_name", DisplayName = "行事曆事件", Type = "string", Required = true, MaxLength = 100, Phase = 11 }]
        };
        var nativeFields = Lookups.Select(pair => (pair.Entity, Field: Field(Guid.NewGuid(), pair.Field, "lookup") with { Targets = ["account"] }))
            .Concat(Choices.Select(pair => (pair.Entity, Field: Field(Guid.NewGuid(), pair.Field, "choice") with { Options = [1] })));
        var entities = Endpoints.Select(name => Entity(name, Guid.NewGuid(), []))
            .Concat(nativeFields.GroupBy(pair => pair.Entity).Select(group => Entity(group.Key, Guid.NewGuid(), group.Select(pair => pair.Field)
                .OrderBy(field => field.LogicalName, StringComparer.Ordinal).ToArray()))).OrderBy(row => row.LogicalName, StringComparer.Ordinal).ToArray();
        var messages = Enumerable.Range(0, 16).Select(_ => Guid.NewGuid()).ToArray();
        var peerFilters = messages.Select(message => new SchemaFilterState(Guid.NewGuid(), message, "new_approval", "none")).ToArray();
        var peerSteps = Enumerable.Range(0, 21).Select(index => new SchemaStepState(Guid.NewGuid(), messages[index % 16],
            peerFilters[index % 16].Id, Guid.NewGuid(), 40, 0, index + 10, 0, "")).ToArray();
        var oldRoot = new SchemaComponentState(Guid.NewGuid(), 1, entities.Single(row => row.LogicalName == "new_blockeddate").Id) { RootBehavior = 0 };
        var publisher = new SchemaPublisherState(Guid.NewGuid(), "SpeechMessagePublisher", "new");
        var metadata = new SchemaSnapshot
        {
            OrganizationId = OrganizationId, Organization = "goodshepherd20", Version = "9.1.49.13", LanguageCode = 1028,
            Entities = entities, Solutions = [new(Guid.NewGuid(), "SpeechMessageCore", false, publisher.Id)], Publishers = [publisher],
            Components = [oldRoot], Filters = peerFilters.OrderBy(filter => filter.Id).ToArray(), Steps = peerSteps.OrderBy(step => step.Id).ToArray()
        };
        var beforeWire = new Dictionary<string, Scalar>(StringComparer.Ordinal);
        foreach (var entity in entities.Where(entity => Endpoints.Contains(entity.LogicalName, StringComparer.Ordinal)))
            AddEntity(beforeWire, entity);
        var before = new Flow.Source(metadata, new Snapshot(beforeWire));
        var after = BuildAfter(before, spec, entityId, primaryId, objectTypeCode);
        var root = after.Metadata.Components.Single(component => component.ObjectId == entityId);
        var nativeFilter = after.Metadata.Filters.First(filter => filter.Primary == Table);
        return new(spec, new(before, before), new(after, after), entityId, primaryId, objectTypeCode, root, nativeFilter.Id);
    }

    /// <summary>以已讀或合成的舊純值建立單一合成回應後來源，供取樣執行器的離線整合案例重用。</summary>
    internal static Flow.Source BuildAfter(Flow.Source before, SchemaEntity entity, Guid entityId, Guid primaryId, int objectTypeCode = 10159)
    {
        var metadata = before.Metadata;
        var root = new SchemaComponentState(Guid.NewGuid(), 1, entityId) { RootBehavior = 0 };
        var rowId = Guid.NewGuid();
        var nativeFilters = metadata.Filters.Where(filter => filter.Primary == "new_approval")
            .ToDictionary(filter => filter.Id, filter => filter with { Id = Guid.NewGuid(), Primary = Table });
        var nativeSteps = metadata.Steps.Where(step => nativeFilters.ContainsKey(step.FilterId))
            .Select(step => step with { Id = Guid.NewGuid(), FilterId = nativeFilters[step.FilterId].Id });
        var projected = metadata.Entities.Select(state => state with
        {
            Fields = state.Fields.Select(field =>
            {
                var scope = (state.LogicalName, field.LogicalName);
                if (Lookups.Contains(scope))
                    return field with { Targets = field.Targets.Append(Table).Order(StringComparer.Ordinal).ToArray() };
                return Choices.Contains(scope) ? field with { Options = field.Options.Append(objectTypeCode).Order().ToArray() } : field;
            }).ToArray()
        });
        var main = new SchemaFieldState(primaryId, "new_name", "string", entity.Fields.Single(field => field.LogicalName == "new_name").MaxLength, "ApplicationRequired", false, [], "", "", [], false, true);
        var created = Entity(Table, entityId, [Field(rowId, Table + "id", "Uniqueidentifier"), main]);
        var afterMetadata = metadata with
        {
            Entities = projected.Append(created).OrderBy(row => row.LogicalName, StringComparer.Ordinal).ToArray(),
            Filters = metadata.Filters.Concat(nativeFilters.Values).OrderBy(filter => filter.Id).ToArray(),
            Steps = metadata.Steps.Concat(nativeSteps).OrderBy(step => step.Id).ToArray(),
            Components = metadata.Components.Append(root).OrderBy(component => component.Type).ThenBy(component => component.ObjectId).ToArray()
        };
        var afterWire = new Dictionary<string, Scalar>(before.Wire.Values, StringComparer.Ordinal);
        AddEntity(afterWire, created);
        afterWire[Table + ".ObjectTypeCode"] = new("System.Int32", objectTypeCode);
        afterWire[Table + ".PrimaryIdAttribute"] = new("System.String", Table + "id");
        afterWire[Table + ".PrimaryNameAttribute"] = new("System.String", "new_name");
        afterWire[Table + ".OwnershipType"] = new(typeof(OwnershipTypes).FullName!, (long)OwnershipTypes.UserOwned);
        afterWire[Table + ".IsAuditEnabled.Value"] = new("System.Boolean", true);
        var primary = AttributeRootPrefix + primaryId.ToString("D") + "]";
        var id = AttributeRootPrefix + rowId.ToString("D") + "]";
        AddField(afterWire, primary, main, typeof(StringAttributeMetadata));
        AddField(afterWire, id, created.Fields[0], typeof(AttributeMetadata));
        afterWire[primary + ".IsPrimaryName"] = new("System.Boolean", true);
        afterWire[primary + ".MaxLength"] = new("System.Int32", main.MaxLength);
        afterWire[primary + ".IsAuditEnabled.Value"] = new("System.Boolean", true);
        afterWire[primary + ".IsSecured"] = new("System.Boolean", false);
        afterWire[primary + ".RequiredLevel.Value"] = new(typeof(AttributeRequiredLevel).FullName!, (long)AttributeRequiredLevel.ApplicationRequired);
        afterWire[id + ".IsPrimaryId"] = new("System.Boolean", true);
        afterWire[id + ".AttributeType"] = new(typeof(AttributeTypeCode).FullName!, (long)AttributeTypeCode.Uniqueidentifier);
        afterWire[id + ".ColumnNumber"] = new("System.Int32", 1);
        afterWire[primary + ".ColumnNumber"] = new("System.Int32", 33);
        afterWire[primary + ".IsAuditEnabled"] = new("Contract", typeof(Microsoft.Xrm.Sdk.BooleanManagedProperty).FullName);
        afterWire[Table + ".IsAuditEnabled"] = new("Contract", typeof(Microsoft.Xrm.Sdk.BooleanManagedProperty).FullName);
        afterWire[primary + ".RequiredLevel"] = new("Contract", typeof(AttributeRequiredLevelManagedProperty).FullName);
        afterWire[Table + ".IsActivity"] = new("System.Boolean", false);
        afterWire[Table + ".HasNotes"] = new("System.Boolean", false);
        AddLabel(afterWire, Table + ".DisplayName", entity.DisplayName);
        AddLabel(afterWire, Table + ".DisplayCollectionName", entity.PluralName);
        AddLabel(afterWire, primary + ".DisplayName", entity.Fields.Single(field => field.LogicalName == "new_name").DisplayName);
        CompleteContract(afterWire, Table, typeof(EntityMetadata));
        CompleteContract(afterWire, primary, typeof(StringAttributeMetadata));
        CompleteContract(afterWire, id, typeof(AttributeMetadata));
        CompleteContract(afterWire, primary + ".IsAuditEnabled", typeof(Microsoft.Xrm.Sdk.BooleanManagedProperty));
        CompleteContract(afterWire, Table + ".IsAuditEnabled", typeof(Microsoft.Xrm.Sdk.BooleanManagedProperty));
        CompleteContract(afterWire, primary + ".RequiredLevel", typeof(AttributeRequiredLevelManagedProperty));
        return new(afterMetadata, new Snapshot(afterWire));
    }

    /// <summary>固定各表的合成欄位與鍵集合，防止它被當成真實匯出。</summary>
    private static SchemaEntityState Entity(string name, Guid id, IReadOnlyList<SchemaFieldState> fields) =>
        new(id, name, name + "id", "new_name", "UserOwned", true, true, false, fields, []);

    /// <summary>建立合成原生欄，由各變數供應正式表示與差異。</summary>
    private static SchemaFieldState Field(Guid id, string name, string type) =>
        new(id, name, type, null, "None", false, [], "", "", [], false);

    /// <summary>包含 SDK 純值根的必需身分及已使用集合；完整資料依故障有意省略其他選用屬性。</summary>
    private static void AddEntity(Dictionary<string, Scalar> wire, SchemaEntityState state)
    {
        wire.Add(state.LogicalName, new("Contract", typeof(EntityMetadata).FullName));
        wire.Add(state.LogicalName + ".MetadataId", new("System.Guid", state.Id));
        wire.Add(state.LogicalName + ".LogicalName", new("System.String", state.LogicalName));
        wire.Add(state.LogicalName + ".IsManaged", new("System.Boolean", false));
        wire.Add(state.LogicalName + ".Attributes", new("Collection", state.Fields.Count));
        foreach (var property in new[] { "Keys", "OneToManyRelationships", "ManyToOneRelationships", "ManyToManyRelationships", "Privileges" })
            wire.Add(state.LogicalName + "." + property, new("Collection", 0));
    }

    /// <summary>新表每個欄位根以正式識別鍵對應純值投影。</summary>
    private static void AddField(Dictionary<string, Scalar> wire, string root, SchemaFieldState state, Type contract)
    {
        wire.Add(root, new("Contract", contract.FullName));
        wire.Add(root + ".MetadataId", new("System.Guid", state.Id));
        wire.Add(root + ".LogicalName", new("System.String", state.LogicalName));
    }

    /// <summary>以 SDK 的正式成員名補合成空值，使新表的原始純值完整可核，不建立 SDK client 或連線。</summary>
    private static void AddLabel(Dictionary<string, Scalar> wire, string root, string text)
    {
        var id = Guid.NewGuid();
        CompleteContract(wire, root, typeof(Microsoft.Xrm.Sdk.Label));
        wire[root + ".LocalizedLabels"] = new("Collection", 1);
        Add(root + ".LocalizedLabels[lcid:1028]");
        Add(root + ".UserLocalizedLabel");

        void Add(string path)
        {
            CompleteContract(wire, path, typeof(Microsoft.Xrm.Sdk.LocalizedLabel));
            wire[path + ".Label"] = new("System.String", text);
            wire[path + ".LanguageCode"] = new("System.Int32", 1028);
            wire[path + ".IsManaged"] = new("System.Boolean", false);
            wire[path + ".MetadataId"] = new("System.Guid", id);
        }
    }

    /// <summary>補齊合成 SDK 型別的 DataMember，讓故障測試可精確注入缺失節點。</summary>
    private static void CompleteContract(Dictionary<string, Scalar> wire, string root, Type type)
    {
        wire[root] = new("Contract", type.FullName);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
            foreach (var property in current.GetProperties(flags))
                if (property.Name != nameof(MetadataBase.HasChanged) && property.GetCustomAttribute<DataMemberAttribute>(false) is not null)
                    wire.TryAdd(root + "." + property.Name, new("null", null));
    }

    /// <summary>一個測試專屬的回合資料，不持有串流、連線或其他可釋放資源。</summary>
    private sealed record Fixture(SchemaEntity Entity, Flow.Readback Before, Flow.Readback After, Guid EntityId,
        Guid MainId, int ObjectTypeCode, SchemaComponentState Root, Guid NativeFilterId);
}
