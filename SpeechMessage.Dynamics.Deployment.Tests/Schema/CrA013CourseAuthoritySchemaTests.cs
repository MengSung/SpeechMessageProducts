/*
檔案整體說明

目的與定位：保護 CR-A-013 課程旁表只新增候選及其 goodshepherd20 專用部署路由，對應 G2-5 的課程、報名與學籍權威結構。
主要流程：從正式版控 schema 載入器取得三張 UserOwned／Audit／Concurrency 表，檢查欄位、Choice、DateTime、Alternate Key，並驗證 CLI 固定 scope。
故障注入與斷言：加入未核定實體、欄位、Choice 和非新增計畫操作，另以錯誤組織、任意 schema 路徑、錯誤鎖 owner 觸發拒絕；錯誤組織須在 connector 前零次連線。
資源擁有權與隔離：測試只使用獨立的 Temp 鎖目錄、純值 schema 與拒絕連線 connector；Temp 目錄由案例在 finally 清除，不接觸共用 ProgramData 鎖、D365、SQL 或業務資料。
維護驗證：離線測試只證明固定清冊和路由拒絕契約，不代表 D365 已發布；Published 欄位、Owner、Audit、Concurrency 與 Active key 仍須另以部署工具讀回。
*/
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>驗證 CR-A-013 專用 schema 僅包含核定的三表、四把鍵及 goodshepherd20 部署路由。</summary>
public sealed class CrA013CourseAuthoritySchemaTests
{
    private static readonly Guid Goodsherpherd20Id = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly string[] ExpectedEntities =
    [
        "new_gs2courseauthority",
        "new_gs2courseenrollment",
        "new_gs2studentauthority"
    ];

    /// <summary>載入 CR-A-013 唯一固定定義，避免測試自行建構候選而漏掉正式解析和 scope 驗證。</summary>
    private static SchemaDefinition Load() =>
        SchemaFiles.LoadCrA013CourseAuthority(DeploymentCli.FindRepositoryRoot());

    /// <summary>固定候選需保留三張 UserOwned、Audit 與 RowVersion 表，並逐欄匹配 CR-A-013 提案。</summary>
    [Fact]
    public void LoadCrA013Schema_AcceptsExactAddOnlyScope()
    {
        var definition = Load();

        SchemaFiles.Validate(definition);
        CrA013CourseChangeOrder.RequireScope(definition);

        Assert.Equal(CrA013CourseChangeOrder.Scope, definition.PhaseScope);
        Assert.Equal(ExpectedEntities, definition.Entities.Select(entity => entity.LogicalName).OrderBy(name => name));
        var publishedIntegerFields = definition.Entities.SelectMany(entity => entity.Fields)
            .Where(field => field.LogicalName is "new_capacity" or "new_reservedcount" or "new_feetwd")
            .ToArray();
        Assert.Equal(3, publishedIntegerFields.Length);
        Assert.All(publishedIntegerFields, field =>
        {
            Assert.Null(field.Minimum);
            Assert.Null(field.Maximum);
        });
        Assert.All(definition.Entities, entity =>
        {
            Assert.True(entity.IsNew);
            Assert.Equal("UserOwned", entity.OwnershipType);
            Assert.True(entity.Audit);
            Assert.True(entity.OptimisticConcurrency);
            Assert.Equal("new_name", entity.PrimaryName);
        });
        Assert.Equal(4, definition.Entities.Sum(entity => entity.Keys.Count));
    }

    /// <summary>拒絕新增清冊以外的實體、欄位或鍵，避免固定 schema 檔意外取得擴大部署權。</summary>
    [Fact]
    public void RequireScope_RejectsExtraEntityFieldAndKey()
    {
        var definition = Load();
        var authority = definition.Entities.Single(entity => entity.LogicalName == "new_gs2courseauthority");

        Assert.Throws<InvalidDataException>(() => CrA013CourseChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Append(new SchemaEntity { LogicalName = "new_unapproved" }).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => CrA013CourseChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == authority.LogicalName
                ? entity with { Fields = entity.Fields.Append(new SchemaField { LogicalName = "new_unapproved" }).ToArray() }
                : entity).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => CrA013CourseChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == authority.LogicalName
                ? entity with { Keys = entity.Keys.Append(new SchemaKey { LogicalName = "new_unapproved" }).ToArray() }
                : entity).ToArray()
        }));
    }

    /// <summary>拒絕錯誤 Owner、Audit、並行、付款 Choice、日期型別及查閱目標。</summary>
    [Fact]
    public void RequireScope_RejectsContractDrift()
    {
        var definition = Load();
        var enrollment = definition.Entities.Single(entity => entity.LogicalName == "new_gs2courseenrollment");

        Assert.Throws<InvalidDataException>(() => CrA013CourseChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == enrollment.LogicalName
                ? entity with { OwnershipType = "OrganizationOwned" }
                : entity).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => CrA013CourseChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == enrollment.LogicalName
                ? entity with { Audit = false }
                : entity).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => CrA013CourseChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == enrollment.LogicalName
                ? entity with { OptimisticConcurrency = false }
                : entity).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => CrA013CourseChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == enrollment.LogicalName
                ? entity with { Fields = entity.Fields.Select(field => field.LogicalName == "new_paymentstage"
                    ? field with { Options = field.Options.Where(option => option.Value != 100000001).ToArray() }
                    : field).ToArray() }
                : entity).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => CrA013CourseChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == enrollment.LogicalName
                ? entity with { Fields = entity.Fields.Select(field => field.LogicalName == "new_dueat"
                    ? field with { Behavior = "DateOnly", Format = "DateOnly" }
                    : field).ToArray() }
                : entity).ToArray()
        }));
        Assert.Throws<InvalidDataException>(() => CrA013CourseChangeOrder.RequireScope(definition with
        {
            Entities = definition.Entities.Select(entity => entity.LogicalName == enrollment.LogicalName
                ? entity with { Fields = entity.Fields.Select(field => field.LogicalName == "new_courseauthorityid"
                    ? field with { Target = "new_disciple_lessons" }
                    : field).ToArray() }
                : entity).ToArray()
        }));
    }

    /// <summary>專用路由只允許 goodshepherd20；construction 和 association 在建立 connector 前拒絕。</summary>
    [Theory]
    [InlineData("goodshepherd20", 1, 1)]
    [InlineData("construction", 2, 0)]
    [InlineData("association", 2, 0)]
    public void Cli_CrA013PlanIsGoodshepherdOnly(string organization, int expectedExitCode, int expectedConnectAttempts)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter(CultureInfo.InvariantCulture);

        var result = SchemaDeploymentCli.Run(["plan", "--org", organization, "--phase", CrA013CourseChangeOrder.Scope],
            catalog.GetTest(organization), catalog, connector, output, _ => { }, null, null, default);

        Assert.Equal(expectedExitCode, result);
        Assert.Equal(expectedConnectAttempts, connector.Attempts);
    }

    /// <summary>固定 CR-A-013 scope 不接受呼叫端換入其他 schema 路徑或在沒有計畫時執行 apply。</summary>
    [Fact]
    public void Cli_CrA013RejectsSchemaOverrideAndPlanlessApplyBeforeConnect()
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectConnection();
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var target = catalog.GetTest("goodshepherd20");

        var schemaOverride = SchemaDeploymentCli.Run(
            ["plan", "--org", "goodshepherd20", "--phase", CrA013CourseChangeOrder.Scope,
                "--schema", "d365/schema/goodshepherd.schema.json"],
            target, catalog, connector, output, _ => { }, null, null, default);
        var planlessApply = SchemaDeploymentCli.Run(
            ["apply", "--org", "goodshepherd20", "--phase", CrA013CourseChangeOrder.Scope],
            target, catalog, connector, output, _ => { }, null, null, default);

        Assert.Equal(2, schemaOverride);
        Assert.Equal(2, planlessApply);
        Assert.Equal(0, connector.Attempts);
    }

    /// <summary>環境鎖只借用線 C 的 G2-5 CR-A-013 標記，並拒絕錯誤 owner 或超時鎖。</summary>
    [Fact]
    public void CrA013EnvironmentLock_RequiresExactOwnerPurposeAndTimeWindow()
    {
        var directory = Directory.CreateTempSubdirectory("gs2-cr-a-013-lock-");
        try
        {
            var lockPath = Path.Combine(directory.FullName, G3SamplingSdk.EnvironmentLockName);
            var start = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.FromHours(8));
            File.WriteAllText(lockPath, "lane=C wp=G2-5 start=2026-12-11 08:00 purpose=CrA013Course" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            using (var borrowed = G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(30), out var remaining, "CrA013Course"))
            {
                Assert.True(borrowed.CanRead);
                Assert.Equal(TimeSpan.FromMinutes(15), remaining);
            }

            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(46), out _, "CrA013Course"));
            File.WriteAllText(lockPath, "lane=A wp=G2-5 start=2026-12-11 08:00 purpose=CrA013Course" + Environment.NewLine,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Assert.Throws<InvalidDataException>(() => G3SamplingSdk.BorrowEnvironmentLock(directory.FullName,
                start.AddMinutes(10), out _, "CrA013Course"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>計畫 scope 只接受三張新表的新增／納入，拒絕更新動詞與外部實體。</summary>
    [Fact]
    public void RequireOnlyAdditions_RejectsUpdatesAndOutOfScopeOperations()
    {
        var definition = Load();
        var plan = new SchemaPlan
        {
            Organization = "goodshepherd20",
            OrganizationId = Goodsherpherd20Id,
            SchemaHash = SchemaFiles.Hash(definition),
            Fingerprint = new string('A', 64),
            Operations = [new SchemaOperation("UpdateAttribute", "new_gs2courseauthority", "new_capacity", Guid.Empty)]
        };

        Assert.Throws<InvalidDataException>(() => CrA013CourseChangeOrder.RequireOnlyAdditions(plan, definition));
        Assert.Throws<InvalidDataException>(() => CrA013CourseChangeOrder.RequireOnlyAdditions(plan with
        {
            Operations = [new SchemaOperation("CreateAttribute", "new_disciple_lessons", "new_capacity", Guid.Empty)]
        }, definition));
    }

    /// <summary>拒絕 connector 的固定替身只計數呼叫，證明 CLI 範圍閘門的位置在實際連線之前。</summary>
    private sealed class RejectConnection : IOrganizationConnector
    {
        /// <summary>記錄嘗試次數，用於精確斷言未授權組織為零次 SDK 呼叫。</summary>
        internal int Attempts { get; private set; }

        /// <summary>任何呼叫都拋出固定合成錯誤，避免測試接觸真實服務。</summary>
        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException("The focused CR-A-013 test connector must not be reached.");
        }
    }
}
