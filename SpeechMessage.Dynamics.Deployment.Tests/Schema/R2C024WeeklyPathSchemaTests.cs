/*
檔案整體說明

目的與定位：驗證 R2-C-024 週報三欄候選及其受限 goodshepherd20 部署範圍。
主要情境：由正式固定 JSON 載入器檢查 new_gs2prayer／new_gs2notes 為 Required Memo(400) 及 new_nodepathsnapshot 為 Memo(4000)，三欄皆 Audit=true，並以錯型別、錯長度、RequiredLevel／稽核遺漏、額外欄位和非新增操作觸發拒絕。
依賴與故障注入：使用純值 schema、正式 parser、CLI 固定路由及拒絕連線 connector；測試不建立 SDK client、不讀測試組織、不寫 D365。
資源與隔離：connector 僅記錄呼叫次數並在被呼叫時立即拋出固定錯誤，沒有連線、暫存目錄、共享狀態或需清理資源；組織範圍測試斷言不允許的路由在 connector 前被拒絕。
維護與驗證：斷言只允許 CreateAttribute／IncludeAttribute 指向三欄，確保 R2-C-024 不會把其他 phase 10 操作帶入 plan；這些離線測試不代表 D365 Published readback。
*/
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>保護 R2-C-024 單一週報路徑欄位的欄型、稽核及部署隔離契約。</summary>
public sealed class R2C024WeeklyPathSchemaTests
{
    private static readonly Guid Goodsherpherd20Id = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>固定候選須明列兩個必填 Memo(400) 與路徑 Memo(4000)，三欄均啟用稽核。</summary>
    [Fact]
    public void LoadCandidate_AcceptsExactMemoAndAuditContract()
    {
        var definition = Load();
        R2C024WeeklyPathChangeOrder.RequireScope(definition);

        Assert.Equal(R2C024WeeklyPathChangeOrder.Scope, definition.PhaseScope);
        var entity = Assert.Single(definition.Entities);
        Assert.Equal(R2C024WeeklyPathChangeOrder.Entity, entity.LogicalName);
        Assert.False(entity.IsNew);
        Assert.Equal(R2C024WeeklyPathChangeOrder.Fields.Order(StringComparer.Ordinal),
            entity.Fields.Select(field => field.LogicalName).Order(StringComparer.Ordinal));
        foreach (var field in entity.Fields)
        {
            Assert.Equal("memo", field.Type);
            Assert.Equal(field.LogicalName == "new_nodepathsnapshot" ? 4000 : 400, field.MaxLength);
            Assert.Equal(field.LogicalName is "new_gs2prayer" or "new_gs2notes", field.Required);
            Assert.True(field.RequiresAudit);
        }
        Assert.Empty(entity.Keys);
        Assert.Empty(definition.Views);
        Assert.Empty(definition.Forms);
    }

    /// <summary>欄位型別、長度、稽核及清冊有任一漂移就拒絕載入候選進部署範圍。</summary>
    [Fact]
    public void RequireScope_RejectsFieldDriftAndExtraColumns()
    {
        var definition = Load();
        var entity = definition.Entities[0];
        var pathField = entity.Fields.Single(field => field.LogicalName == "new_nodepathsnapshot");
        var requiredField = entity.Fields.Single(field => field.LogicalName == "new_gs2prayer");

        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPathChangeOrder.RequireScope(ReplaceField(pathField.LogicalName, pathField with { Type = "string" })));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPathChangeOrder.RequireScope(ReplaceField(pathField.LogicalName, pathField with { MaxLength = 1000 })));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPathChangeOrder.RequireScope(ReplaceField(requiredField.LogicalName, requiredField with { Required = false })));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPathChangeOrder.RequireScope(ReplaceField(requiredField.LogicalName, requiredField with { MaxLength = 500 })));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPathChangeOrder.RequireScope(ReplaceField(requiredField.LogicalName, requiredField with { RequiresAudit = false })));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPathChangeOrder.RequireScope(definition with
        {
            Entities = [entity with { Fields = entity.Fields.Append(new SchemaField { LogicalName = "new_unapproved" }).ToArray() }]
        }));
    }

    /// <summary>計畫只能含三欄 CreateAttribute 或 IncludeAttribute，並要求固定組織、schema hash 和 metadata fingerprint。</summary>
    [Fact]
    public void RequireOnlyAdditions_AcceptsOnlySingleFieldOperations()
    {
        var definition = Load();
        var plan = new SchemaPlan
        {
            Organization = R2C024WeeklyPathChangeOrder.Organization,
            OrganizationId = Goodsherpherd20Id,
            SchemaHash = SchemaFiles.Hash(definition),
            Fingerprint = new string('A', 64),
            Operations = R2C024WeeklyPathChangeOrder.Fields.Select(field =>
                new SchemaOperation("CreateAttribute", R2C024WeeklyPathChangeOrder.Entity, field, Guid.Empty)).ToArray()
        };

        R2C024WeeklyPathChangeOrder.RequireOnlyAdditions(plan, definition);
        var alreadyAppliedPlan = plan with { Operations = [] };
        Assert.Throws<InvalidDataException>(() =>
            R2C024WeeklyPathChangeOrder.RequireOnlyAdditions(alreadyAppliedPlan, definition));
        R2C024WeeklyPathChangeOrder.RequireOnlyAdditions(alreadyAppliedPlan, definition, requireOperations: false);
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPathChangeOrder.RequireOnlyAdditions(plan with
        {
            Operations = [new SchemaOperation("UpdateAttribute", R2C024WeeklyPathChangeOrder.Entity,
                R2C024WeeklyPathChangeOrder.Fields[0], Guid.Empty)]
        }, definition));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPathChangeOrder.RequireOnlyAdditions(plan with
        {
            Operations = [new SchemaOperation("CreateAttribute", "new_gs2weeklysnapshot", "new_payload", Guid.Empty)]
        }, definition));
        Assert.Throws<InvalidDataException>(() => R2C024WeeklyPathChangeOrder.RequireOnlyAdditions(plan with
        {
            Organization = "association"
        }, definition));
    }

    /// <summary>CLI 不接受其他測試組織、外部 schema 或無 plan apply，拒絕 connector 證明在 SDK 前終止。</summary>
    [Fact]
    public void Cli_RejectsOtherOrganizationsAndSchemaOverridesBeforeConnect()
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter(CultureInfo.InvariantCulture);

        var wrongOrganization = SchemaDeploymentCli.Run(
            ["plan", "--org", "association", "--phase", R2C024WeeklyPathChangeOrder.Scope],
            catalog.GetTest("association"), catalog, connector, output, _ => { }, null, null, default);
        var schemaOverride = SchemaDeploymentCli.Run(
            ["plan", "--org", "goodshepherd20", "--phase", R2C024WeeklyPathChangeOrder.Scope,
                "--schema", "d365/schema/goodshepherd.schema.json"],
            catalog.GetTest("goodshepherd20"), catalog, connector, output, _ => { }, null, null, default);
        var planlessApply = SchemaDeploymentCli.Run(
            ["apply", "--org", "goodshepherd20", "--phase", R2C024WeeklyPathChangeOrder.Scope],
            catalog.GetTest("goodshepherd20"), catalog, connector, output, _ => { }, null, null, default);

        Assert.Equal(2, wrongOrganization);
        Assert.Equal(2, schemaOverride);
        Assert.Equal(2, planlessApply);
        Assert.Equal(0, connector.Attempts);
    }

    /// <summary>環境鎖只接受本線 G2-2 的 R2-C-024 用途標記，並按結構批次 45 分鐘時限借用。</summary>
    [Fact]
    public void EnvironmentLock_RequiresG2OwnerPurposeAndUnexpiredWindow()
    {
        var directory = Directory.CreateTempSubdirectory("gs2-r2-c-024-lock-");
        try
        {
            var lockPath = Path.Combine(directory.FullName, G3SamplingSdk.EnvironmentLockName);
            var start = new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.FromHours(8));
            File.WriteAllText(lockPath, "lane=C wp=G2-2 start=2026-12-11 09:00 purpose=R2C024WeeklyPath" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            using (var borrowed = G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(30), out var remaining, "R2C024WeeklyPath"))
            {
                Assert.True(borrowed.CanRead);
                Assert.Equal(TimeSpan.FromMinutes(15), remaining);
            }

            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(46), out _, "R2C024WeeklyPath"));
            File.WriteAllText(lockPath, "lane=B wp=G2-2 start=2026-12-11 09:00 purpose=R2C024WeeklyPath" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(10), out _, "R2C024WeeklyPath"));
            File.WriteAllText(lockPath, "lane=C wp=G2-2 start=2026-12-11 09:00 purpose=R2C024WeeklyPermission" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            using var permissionLock = G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(10), out var permissionRemaining, "R2C024WeeklyPermission");
            Assert.True(permissionLock.CanRead);
            Assert.Equal(TimeSpan.FromMinutes(35), permissionRemaining);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>由部署器正式尋找根目錄並載入唯一固定的版控候選。</summary>
    private static SchemaDefinition Load() =>
        SchemaFiles.LoadR2C024WeeklyPath(DeploymentCli.FindRepositoryRoot());

    /// <summary>以欄位變異重建同一純值定義，讓精確守門測試真實 parser 輸出。</summary>
    private static SchemaDefinition ReplaceField(string fieldName, SchemaField field)
    {
        var definition = Load();
        var entity = definition.Entities[0];
        return definition with { Entities = [entity with { Fields = entity.Fields.Select(item =>
            item.LogicalName == fieldName ? field : item).ToArray() }] };
    }

    /// <summary>只記錄是否錯誤抵達 connector，從不取得服務或建立外部連線。</summary>
    private sealed class RejectConnection : IOrganizationConnector
    {
        /// <summary>用於證明路由守門在 SDK connector 之前完成。</summary>
        internal int Attempts { get; private set; }

        /// <summary>若防線失效便以固定合成錯誤結束測試。</summary>
        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException("The offline R2-C-024 test connector must not be reached.");
        }
    }
}
