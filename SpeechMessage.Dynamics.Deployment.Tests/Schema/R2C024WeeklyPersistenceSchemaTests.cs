/*
檔案整體說明

目的與定位：驗證 R2-C-024 剩餘週報欄與快照實體的固定候選、RequiredLevel、Owner／Audit／Concurrency、唯一鍵及隔離部署路由，並核對出席到週報關聯的 Cascade Delete／Merge 投影。
主要情境：以正式 JSON parser 載入一張既有週報擴充與一張 UserOwned 快照表，檢查四個欄位、七個快照欄、Choice 數值、百萬字元 payload 限定及教會＋週鍵 Active key 形狀。
依賴與故障注入：純值 schema／plan、固定 CLI route 與拒絕連線 connector；測試注入錯型別、錯必填、Audit、Owner、欄鍵、外部 scope 和非新增操作，不接 SDK 或 D365。
資源與隔離：拒絕 connector 只記錄呼叫次數並立即拋出合成錯誤；測試不產生共享鎖、不建立連線、不保存租戶資料，禁止組織在 connector 前 fail closed。
維護與驗證：斷言不允許完整 phase 10 的其他結構混入 plan；離線結果不代表 Published readback、LiveGS2 或權限已通過。
*/
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>保護 R2-C-024 剩餘 G2-2 結構範圍及只新增路由。</summary>
public sealed class R2C024WeeklyPersistenceSchemaTests
{
    private static readonly Guid Goodsherpherd20Id = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>候選須只含四個既有週報欄和固定快照表、Audit、Concurrency 及 Active key 定義。</summary>
    [Fact]
    public void LoadCandidate_AcceptsExactWeeklyFieldsAndSnapshotTable()
    {
        var definition = Load();
        R2C024WeeklyPersistenceChangeOrder.RequireScope(definition);
        Assert.Equal(R2C024WeeklyPersistenceChangeOrder.Scope, definition.PhaseScope);

        var report = Assert.Single(definition.Entities, entity => entity.LogicalName == R2C024WeeklyPersistenceChangeOrder.Report);
        Assert.Equal(R2C024WeeklyPersistenceChangeOrder.ReportFields.Order(StringComparer.Ordinal),
            report.Fields.Select(field => field.LogicalName).Order(StringComparer.Ordinal));
        Assert.All(report.Fields, field => Assert.True(field.RequiresAudit));
        Assert.True(Assert.Single(report.Fields, field => field.LogicalName == "new_gs2presentcount").Required);
        Assert.True(Assert.Single(report.Fields, field => field.LogicalName == "new_gs2newcomercount").Required);

        var snapshot = Assert.Single(definition.Entities, entity => entity.LogicalName == R2C024WeeklyPersistenceChangeOrder.Snapshot);
        Assert.True(snapshot.IsNew);
        Assert.Equal("UserOwned", snapshot.OwnershipType);
        Assert.True(snapshot.Audit);
        Assert.True(snapshot.OptimisticConcurrency);
        Assert.Equal(R2C024WeeklyPersistenceChangeOrder.SnapshotFields.Order(StringComparer.Ordinal),
            snapshot.Fields.Select(field => field.LogicalName).Order(StringComparer.Ordinal));
        Assert.Equal(1_000_000, Assert.Single(snapshot.Fields, field => field.LogicalName == "new_payload").MaxLength);
        Assert.Equal(["new_tenantid", "new_weekkey"], Assert.Single(snapshot.Keys).Attributes);
    }

    /// <summary>欄型、Owner、Audit、Concurrency、key 欄序或核定欄集合漂移均拒絕固定 scope。</summary>
    [Fact]
    public void RequireScope_RejectsDriftAndOutOfScopeEntities()
    {
        var definition = Load();
        var snapshot = definition.Entities.Single(entity => entity.LogicalName == R2C024WeeklyPersistenceChangeOrder.Snapshot);
        var report = definition.Entities.Single(entity => entity.LogicalName == R2C024WeeklyPersistenceChangeOrder.Report);

        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPersistenceChangeOrder.RequireScope(ReplaceEntity(snapshot with
        {
            OwnershipType = "OrganizationOwned"
        })));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPersistenceChangeOrder.RequireScope(ReplaceEntity(snapshot with
        {
            Audit = false
        })));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPersistenceChangeOrder.RequireScope(ReplaceEntity(snapshot with
        {
            OptimisticConcurrency = false
        })));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPersistenceChangeOrder.RequireScope(ReplaceEntity(snapshot with
        {
            Keys = [new SchemaKey { LogicalName = R2C024WeeklyPersistenceChangeOrder.SnapshotKey, Attributes = ["new_weekkey", "new_tenantid"] }]
        })));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPersistenceChangeOrder.RequireScope(ReplaceEntity(report with
        {
            Fields = report.Fields.Select(field => field.LogicalName == "new_gs2newcomercount"
                ? field with { Required = false } : field).ToArray()
        })));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPersistenceChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Append(new SchemaEntity { LogicalName = "new_unapproved" }).ToArray()
        }));
    }

    /// <summary>plan 僅接受核定兩實體的 Create／Include 元件，並要求正式組織與同一 schema hash。</summary>
    [Fact]
    public void RequireOnlyAdditions_AcceptsScopedCreateAndRejectsOtherActions()
    {
        var definition = Load();
        var plan = new SchemaPlan
        {
            Organization = R2C024WeeklyPersistenceChangeOrder.Organization,
            OrganizationId = Goodsherpherd20Id,
            SchemaHash = SchemaFiles.Hash(definition),
            Fingerprint = new string('A', 64),
            Operations =
            [
                new("CreateAttribute", R2C024WeeklyPersistenceChangeOrder.Report, "new_gs2presentcount", Guid.Empty),
                new("CreateEntity", R2C024WeeklyPersistenceChangeOrder.Snapshot, "new_name", Guid.Empty),
                new("CreateKey", R2C024WeeklyPersistenceChangeOrder.Snapshot, R2C024WeeklyPersistenceChangeOrder.SnapshotKey, Guid.Empty)
            ]
        };
        R2C024WeeklyPersistenceChangeOrder.RequireOnlyAdditions(plan, definition);
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPersistenceChangeOrder.RequireOnlyAdditions(plan with
        {
            Operations = [new("UpdateAttribute", R2C024WeeklyPersistenceChangeOrder.Report, "new_gs2presentcount", Guid.Empty)]
        }, definition));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPersistenceChangeOrder.RequireOnlyAdditions(plan with
        {
            Operations = [new("CreateEntity", "new_unapproved", "new_name", Guid.Empty)]
        }, definition));
    }

    /// <summary>錯組織、任意 schema 路徑及無 plan apply 均在連線前拒絕。</summary>
    [Fact]
    public void Cli_RejectsUnauthorizedOrganizationAndOverridesBeforeConnect()
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter(CultureInfo.InvariantCulture);

        var wrongOrganization = SchemaDeploymentCli.Run(
            ["plan", "--org", "association", "--phase", R2C024WeeklyPersistenceChangeOrder.Scope],
            catalog.GetTest("association"), catalog, connector, output, _ => { }, null, null, default);
        var schemaOverride = SchemaDeploymentCli.Run(
            ["plan", "--org", "goodshepherd20", "--phase", R2C024WeeklyPersistenceChangeOrder.Scope,
                "--schema", "d365/schema/goodshepherd.schema.json"],
            catalog.GetTest("goodshepherd20"), catalog, connector, output, _ => { }, null, null, default);
        var planlessApply = SchemaDeploymentCli.Run(
            ["apply", "--org", "goodshepherd20", "--phase", R2C024WeeklyPersistenceChangeOrder.Scope],
            catalog.GetTest("goodshepherd20"), catalog, connector, output, _ => { }, null, null, default);
        var relationshipWrongOrganization = SchemaDeploymentCli.Run(
            ["inspect-weekly-attendance-link", "--org", "association"],
            catalog.GetTest("association"), catalog, connector, output, _ => { }, null, null, default);

        Assert.Equal(2, wrongOrganization);
        Assert.Equal(2, schemaOverride);
        Assert.Equal(2, planlessApply);
        Assert.Equal(2, relationshipWrongOrganization);
        Assert.Equal(0, connector.Attempts);
    }

    /// <summary>讀回投影必須識別正式出席 Lookup 的雙端欄位及 Cascade/Delete／Merge，不從欄位目標推論政策。</summary>
    [Fact]
    public void ProjectAttendanceRelationship_RequiresExactIdentityAndReturnsCascadePolicies()
    {
        var id = Guid.NewGuid();
        var schemaName = "new_new_present_record_new_group_present_weekly_report_prese";
        var entity = new EntityMetadata
        {
            LogicalName = "new_present_record"
        };
        var relationship = new OneToManyRelationshipMetadata
        {
            MetadataId = id,
            SchemaName = schemaName,
            ReferencingEntity = "new_present_record",
            ReferencingAttribute = "new_group_present_weekly_report_prese",
            ReferencedEntity = "new_group_present_weekly_report",
            ReferencedAttribute = "new_group_present_weekly_reportid",
            CascadeConfiguration = new CascadeConfiguration
            {
                Delete = CascadeType.Restrict,
                Merge = CascadeType.Cascade,
                Assign = CascadeType.NoCascade,
                Reparent = CascadeType.NoCascade,
                Share = CascadeType.NoCascade,
                Unshare = CascadeType.NoCascade
            }
        };
        Set(entity, "ManyToOneRelationships", new[] { relationship });

        var result = SchemaMetadata.ProjectWeeklyReportAttendanceRelationship(entity);

        Assert.Equal(id, result.MetadataId);
        Assert.Equal(schemaName, result.SchemaName);
        Assert.Equal("new_present_record", result.ReferencingEntity);
        Assert.Equal("new_group_present_weekly_report_prese", result.ReferencingAttribute);
        Assert.Equal("new_group_present_weekly_report", result.ReferencedEntity);
        Assert.Equal("new_group_present_weekly_reportid", result.ReferencedAttribute);
        Assert.Equal(CascadeType.Restrict.ToString(), result.DeleteBehavior);
        Assert.Equal(CascadeType.Cascade.ToString(), result.MergeBehavior);

        var wrongRelationship = new OneToManyRelationshipMetadata
        {
            MetadataId = id, SchemaName = schemaName, ReferencingEntity = "new_present_record",
            ReferencingAttribute = "new_group_present_weekly_report_prese", ReferencedEntity = "account",
            ReferencedAttribute = "accountid", CascadeConfiguration = relationship.CascadeConfiguration
        };
        var wrongTarget = new EntityMetadata { LogicalName = "new_present_record" };
        Set(wrongTarget, "ManyToOneRelationships", new[] { wrongRelationship });
        Assert.Throws<InvalidDataException>(() => SchemaMetadata.ProjectWeeklyReportAttendanceRelationship(wrongTarget));
        var duplicateRelationship = new OneToManyRelationshipMetadata
        {
            MetadataId = Guid.NewGuid(), SchemaName = schemaName + "_duplicate", ReferencingEntity = "new_present_record",
            ReferencingAttribute = "new_group_present_weekly_report_prese", ReferencedEntity = "new_group_present_weekly_report",
            ReferencedAttribute = "new_group_present_weekly_reportid", CascadeConfiguration = relationship.CascadeConfiguration
        };
        var duplicate = new EntityMetadata { LogicalName = "new_present_record" };
        Set(duplicate, "ManyToOneRelationships", new[] { relationship, duplicateRelationship });
        Assert.Throws<InvalidDataException>(() => SchemaMetadata.ProjectWeeklyReportAttendanceRelationship(duplicate));
    }

    private static SchemaDefinition Load() =>
        SchemaFiles.LoadR2C024WeeklyPersistence(DeploymentCli.FindRepositoryRoot());

    private static void Set(EntityMetadata metadata, string property, object value) =>
        typeof(EntityMetadata).GetProperty(property)!.SetValue(metadata, value);

    private static SchemaDefinition ReplaceEntity(SchemaEntity replacement)
    {
        var definition = Load();
        return definition with { Entities = definition.Entities.Select(entity =>
            entity.LogicalName == replacement.LogicalName ? replacement : entity).ToArray() };
    }

    /// <summary>connector 替身不連線，只計數確認路由在服務呼叫前拒絕。</summary>
    private sealed class RejectConnection : IOrganizationConnector
    {
        internal int Attempts { get; private set; }
        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException("The offline R2-C-024 persistence connector must not be reached.");
        }
    }
}
