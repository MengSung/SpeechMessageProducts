/*
 * 檔案整體說明
 *
 * 目的與定位：保護 CR-A-012 G3-4 差勤結構只新增範圍，避免專用候選擴大成一般 phase 11 權限。
 * 主要流程：載入版控欄位清冊，驗證既有請假與停班表只列新增欄位／替代鍵、三張新表契約及 Published 快照中的選填 Audit Memo(4000) 欄位；另驗證 Dataverse 自動衍生的 Lookup 名稱欄可被精確辨識，而未知自訂欄仍會拒絕；再確認 CR-A-012 合批來源與專用 planner 操作完全相符。
 * 故障注入與斷言：注入未列實體、既有欄位擴長、payload 型別／長度／RequiredLevel／Audit 漂移、錯誤關聯及不合清冊的鍵序，斷言部署前整份定義拒絕。
 * 資源擁有權與隔離：案例擁有臨時鎖目錄並在 finally 遞迴清理；schema 載入只建立短期純值 record，不持有 SDK、D365、SQL、背景工作或共用狀態。
 * 資源生命週期：測試讀取固定唯讀 metadata fixture，僅建立區域純值變異，沒有 connector、D365 寫入、背景工作或共用可變狀態。
 * 失敗／維護驗證：基線負例必須以 InvalidDataException 拒絕欄位漂移，路由負例不得呼叫 connector，錯誤鎖不得被借用；fixture 測試不取代當輪 Published readback。
 */
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>驗證 CR-A-012 只能以 goodshepherd20 專用 scope 新增核定的 G3-4 欄位及旁表。</summary>
public sealed class G3LeaveChangeOrderSchemaTests
{
    private static readonly string[] ExpectedEntities =
    [
        "new_blockeddate",
        "new_leaveattachment",
        "new_leavef9receipt",
        "new_leaveoutbox",
        "new_leaverequest"
    ];

    private static SchemaDefinition Load() =>
        SchemaFiles.LoadCrA012LeaveTransaction(DeploymentCli.FindRepositoryRoot());

    /// <summary>從固定候選取得具名欄位，讓斷言不會因欄位缺失而誤用預設值。</summary>
    private static SchemaField Field(SchemaDefinition definition, string entityName, string fieldName) =>
        definition.Entities.Single(entity => entity.LogicalName == entityName).Fields
            .Single(field => field.LogicalName == fieldName);

    /// <summary>載入候選須精確保留既有欄型，並列出三張稽核並行旁表與 Active key。</summary>
    [Fact]
    public void LoadCrA012Schema_AcceptsExactAddOnlyScope()
    {
        var definition = Load();

        SchemaFiles.Validate(definition);
        G3LeaveChangeOrder.RequireScope(definition);

        Assert.Equal(G3LeaveChangeOrder.Scope, definition.PhaseScope);
        Assert.Equal(ExpectedEntities, definition.Entities.Select(entity => entity.LogicalName).OrderBy(name => name));
        Assert.Equal("string", Field(definition, "new_blockeddate", "new_blockeddatekey").Type);
        Assert.Equal(64, Field(definition, "new_blockeddate", "new_blockeddatekey").MaxLength);
        Assert.Equal("memo", Field(definition, "new_leaveoutbox", "new_payload").Type);
        Assert.Equal(4000, Field(definition, "new_leaveoutbox", "new_payload").MaxLength);
        Assert.False(Field(definition, "new_leaveoutbox", "new_payload").Required);
        Assert.Contains(definition.Entities.Single(entity => entity.LogicalName == "new_blockeddate").Keys,
            key => key.LogicalName == "new_ak_blockeddate" && key.Attributes.SequenceEqual(["new_blockeddatekey"]));
        Assert.All(definition.Entities.Where(entity => entity.IsNew), entity =>
        {
            Assert.Equal("UserOwned", entity.OwnershipType);
            Assert.True(entity.Audit);
            Assert.True(entity.OptimisticConcurrency);
        });
    }

    /// <summary>本次 Published baseline 的選填 Audit Memo(4000) 必須接受，錯型、長度、RequiredLevel 或 Audit 漂移必須拒絕。</summary>
    [Fact]
    public void CrA012_RequireBaselineAcceptsExactPublishedOutboxPayloadOnly()
    {
        var definition = Load();
        var snapshotPath = Path.Combine(DeploymentCli.FindRepositoryRoot(), "d365", "snapshots", "goodshepherd20",
            "20261213-171746-1410298-6a36d8573f5346c6a13c48bca4e11f1a", "metadata.json");
        var snapshot = SchemaFiles.ReadBeforeSnapshot(snapshotPath);

        G3LeaveChangeOrder.RequireBaseline(definition, snapshot);

        var outbox = snapshot.Entities.Single(entity => entity.LogicalName == "new_leaveoutbox");
        var payload = outbox.Fields.Single(field => field.LogicalName == "new_payload");
        AssertRejected(payload with { Type = "string" });
        AssertRejected(payload with { MaxLength = 3999 });
        AssertRejected(payload with { Required = "ApplicationRequired" });
        AssertRejected(payload with { Audit = false });

        void AssertRejected(SchemaFieldState changedPayload)
        {
            var changed = snapshot with
            {
                Entities = snapshot.Entities.Select(entity => entity.LogicalName == outbox.LogicalName
                    ? entity with
                    {
                        Fields = entity.Fields.Select(field => field.LogicalName == payload.LogicalName
                            ? changedPayload
                            : field).ToArray()
                    }
                    : entity).ToArray()
            };

            Assert.Throws<InvalidDataException>(() => G3LeaveChangeOrder.RequireBaseline(definition, changed));
        }
    }

    /// <summary>新鮮 Published 快照中的 Lookup 名稱投影欄須依欄型、長度與來源 Lookup 精確接受，未知自訂欄仍須拒絕。</summary>
    [Fact]
    public void CrA012_RequireBaselineAcceptsGeneratedLookupNameColumnsAndRejectsUnknownColumns()
    {
        var definition = Load();
        var root = DeploymentCli.FindRepositoryRoot();
        var snapshotPath = Path.Combine(root, "d365", "snapshots", "goodshepherd20",
            "20261213-215010-0414646-6fad77b0c2744cd1999156cb7a507c1a", "metadata.json");
        var snapshot = SchemaFiles.ReadBeforeSnapshot(snapshotPath);

        G3LeaveChangeOrder.RequireBaseline(definition, snapshot);

        var attachment = snapshot.Entities.Single(entity => entity.LogicalName == "new_leaveattachment");
        var extra = attachment.Fields.First(field => field.LogicalName == "new_storagekey") with
        {
            LogicalName = "new_unlistedcustomfield"
        };
        var changed = snapshot with
        {
            Entities = snapshot.Entities.Select(entity => entity.LogicalName == attachment.LogicalName
                ? entity with { Fields = entity.Fields.Append(extra).ToArray() }
                : entity).ToArray()
        };

        Assert.Throws<InvalidDataException>(() => G3LeaveChangeOrder.RequireBaseline(definition, changed));

        var receipt = snapshot.Entities.Single(entity => entity.LogicalName == "new_leavef9receipt");
        var changedProjection = snapshot with
        {
            Entities = snapshot.Entities.Select(entity => entity.LogicalName == receipt.LogicalName
                ? entity with
                {
                    Fields = entity.Fields.Select(field => field.LogicalName == "new_f9approvalidname"
                        ? field with { MaxLength = 119 }
                        : field).ToArray()
                }
                : entity).ToArray()
        };
        Assert.Throws<InvalidDataException>(() => G3LeaveChangeOrder.RequireBaseline(definition, changedProjection));

        var changedKey = snapshot with
        {
            Entities = snapshot.Entities.Select(entity => entity.LogicalName == receipt.LogicalName
                ? entity with
                {
                    Keys = entity.Keys.Select(key => key.LogicalName == "new_ak_leavef9receipt_approval"
                        ? key with { Attributes = ["new_f9approvalid", "new_decision"] }
                        : key).ToArray()
                }
                : entity).ToArray()
        };
        Assert.Throws<InvalidDataException>(() => G3LeaveChangeOrder.RequireBaseline(definition, changedKey));
    }

    /// <summary>合批清冊必須保留 CR-A-012 專用 scope 的完整操作及來源編號，不得以縮小欄位清冊迴避差勤守門。</summary>
    [Fact]
    public void CrA012_BatchSourceMatchesDedicatedScopeAndPreservesEveryOperationSource()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var path = Path.Combine(root, "d365", "schema", "lookup-next-20261213", "cr-a-012.schema.json");
        var batchDefinition = SchemaFiles.LoadChangeOrder(path);
        var specialized = Load();
        var snapshotPath = Path.Combine(root, "d365", "snapshots", "goodshepherd20",
            "20261213-171746-1410298-6a36d8573f5346c6a13c48bca4e11f1a", "metadata.json");
        var snapshot = SchemaFiles.ReadBeforeSnapshot(snapshotPath);
        var catalog = OrganizationCatalog.LoadDefault();
        var createdUtc = DateTimeOffset.UnixEpoch;

        var batch = SchemaChangeOrderBatch.Create([batchDefinition], snapshot, createdUtc, catalog);
        var dedicated = SchemaPlanner.Create(specialized, snapshot, createdUtc, catalog);

        SchemaChangeOrderBatch.ValidatePlan(batch, [batchDefinition], snapshot, catalog);
        Assert.Equal(24, dedicated.Operations.Count);
        Assert.Equal(dedicated.Operations.Select(Identity).OrderBy(operation => operation.Kind, StringComparer.Ordinal)
                .ThenBy(operation => operation.Entity, StringComparer.Ordinal).ThenBy(operation => operation.Name, StringComparer.Ordinal),
            batch.Operations.Select(Identity).OrderBy(operation => operation.Kind, StringComparer.Ordinal)
                .ThenBy(operation => operation.Entity, StringComparer.Ordinal).ThenBy(operation => operation.Name, StringComparer.Ordinal));
        Assert.All(batch.Operations, operation => Assert.Equal("CR-A-012", operation.ChangeOrderId));
        Assert.Single(batch.ChangeOrderSources!, source => source.ChangeOrderId == "CR-A-012" &&
            source.WorkPackage == "G3-4" && source.SchemaHash == SchemaFiles.Hash(batchDefinition));

        static (string Kind, string Entity, string Name, Guid Id) Identity(SchemaOperation operation) =>
            (operation.Kind, operation.Entity, operation.Name, operation.Id);
    }

    /// <summary>縮減 CR-A-012 合批清冊欄位時，即使欄位已在 Published snapshot 也必須於合批入口拒絕。</summary>
    [Fact]
    public void CrA012_BatchSourceRejectsMissingPayloadField()
    {
        var root = DeploymentCli.FindRepositoryRoot();
        var path = Path.Combine(root, "d365", "schema", "lookup-next-20261213", "cr-a-012.schema.json");
        var definition = SchemaFiles.LoadChangeOrder(path);
        var changed = definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == "new_leaveoutbox"
                ? entity with { Fields = entity.Fields.Where(field => field.LogicalName != "new_payload").ToArray() }
                : entity).ToArray()
        };

        Assert.Throws<InvalidDataException>(() => G3LeaveChangeOrder.RequireBatchDefinition(changed));
    }

    /// <summary>既有欄位不得擴長；替代鍵欄序或未列實體變動都必須在 connector 前拒絕。</summary>
    [Fact]
    public void RequireScope_RejectsExistingFieldExpansionAndScopeDrift()
    {
        var definition = Load();
        var blockedDate = definition.Entities.Single(entity => entity.LogicalName == "new_blockeddate");

        Assert.Throws<InvalidDataException>(() => G3LeaveChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == blockedDate.LogicalName
                ? entity with { Fields = entity.Fields.Select(field => field.LogicalName == "new_blockeddatekey"
                    ? field with { MaxLength = 128 }
                    : field).ToArray() }
                : entity).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => G3LeaveChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == blockedDate.LogicalName
                ? entity with { Keys = [new SchemaKey { LogicalName = "new_ak_blockeddate", Attributes = ["new_tenantid"] }] }
                : entity).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => G3LeaveChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Append(new SchemaEntity { LogicalName = "contact" }).ToArray()
        }));
    }

    /// <summary>專用 CLI 只允許 goodshepherd20 進入連線邊界；其他測試組織在連線前拒絕。</summary>
    [Theory]
    [InlineData("goodshepherd20", 1, 1)]
    [InlineData("construction", 2, 0)]
    [InlineData("association", 2, 0)]
    public void Cli_CrA012PlanIsGoodshepherdOnly(string organization, int expectedExitCode, int expectedConnectAttempts)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter(CultureInfo.InvariantCulture);

        var result = SchemaDeploymentCli.Run(["plan", "--org", organization, "--phase", G3LeaveChangeOrder.Scope],
            catalog.GetTest(organization), catalog, connector, output, _ => { }, null, null, default);

        Assert.Equal(expectedExitCode, result);
        Assert.Equal(expectedConnectAttempts, connector.Attempts);
    }

    /// <summary>CR-A-012 寫入只借用 G3-4 所有者與 45 分鐘有效鎖，拒絕錯線、錯工作包或逾時鎖。</summary>
    [Fact]
    public void CrA012EnvironmentLock_RequiresExactOwnerAndRemainingWindow()
    {
        var directory = Directory.CreateTempSubdirectory("gs2-cr-a-012-lock-");
        try
        {
            var lockPath = Path.Combine(directory.FullName, G3SamplingSdk.EnvironmentLockName);
            var start = new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.FromHours(8));
            File.WriteAllText(lockPath, "lane=C wp=G3-4 start=2026-12-11 02:00 purpose=CrA012Leave" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            using (var borrowed = G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(30), out var remaining, "CrA012Leave"))
            {
                Assert.True(borrowed.CanRead);
                Assert.Equal(TimeSpan.FromMinutes(15), remaining);
            }

            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(46), out _, "CrA012Leave"));
            File.WriteAllText(lockPath, "lane=A wp=G3-4 start=2026-12-11 02:00 purpose=CrA012Leave" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(10), out _, "CrA012Leave"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>拒絕連線的固定 connector 證明組織路由先於 SDK 建立，不持有外部資源。</summary>
    private sealed class RejectConnection : IOrganizationConnector
    {
        internal int Attempts { get; private set; }

        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException("The focused CR-A-012 plan route reached its connector boundary.");
        }
    }

}
