/*
 * 檔案整體說明
 * 目的與定位：驗證 G2-0 補鍵前的第一份結構計畫，只送入六組既有資料表的待補欄。
 * 主要情境：用獨立定義及合成 metadata 驗證精確欄名、長度、可空設定、只新增計畫及讀回。
 * 注入他組織、缺欄、索引或型別漂移，斷言候選被拒絕，避免第一份計畫先建立替代鍵。
 * 使用邊界與維護：所有狀態只存在當案記憶體，測試不建立連線、寫鎖、背景工作或業務列。
 */
using System;
using System.IO;
using System.Linq;
using System.Threading;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>保護 G2-0 鍵欄與索引分開部署的合成契約。</summary>
public sealed class G2KeyColumnPhaseTests
{
    /// <summary>六個舊表各有一個固定長度可空字串，沒有新表、索引、表單或檢視。</summary>
    [Fact]
    public void G2_Key_Columns_Are_An_Exact_Add_Only_Batch()
    {
        var schema = G2KeyColumnPhase.Create();
        var signature = schema.Entities.Select(entity =>
        {
            var field = Assert.Single(entity.Fields);
            Assert.False(entity.IsNew);
            Assert.Empty(entity.Keys);
            Assert.Equal("string", field.Type);
            Assert.Equal(10, field.Phase);
            Assert.False(field.Required);
            return (entity.LogicalName, field.LogicalName, field.MaxLength);
        });
        Assert.Equal(new[]
        {
            ("new_present_record", "new_dedupekey", 150),
            ("new_group_present_weekly_report", "new_dedupekey", 100),
            ("new_registration_form", "new_dedupekey", 100),
            ("new_fee", "new_merchantorderno", 40),
            ("new_dedication", "new_merchantorderno", 40),
            ("new_dedication_booking", "new_merchantorderno", 40)
        }, signature);
        Assert.Empty(schema.Views);
        Assert.Empty(schema.Forms);

        var baseline = Snapshot(schema);
        var plan = SchemaPlanner.Create(schema, baseline, DateTimeOffset.UnixEpoch);
        Assert.Equal(6, plan.Operations.Count(op => op.Kind == "CreateAttribute"));
        Assert.All(plan.Operations, op => Assert.True(op.Kind is "CreateAttribute" or "IncludeAttribute"));
        var complete = Snapshot(schema, includeColumns: true);
        Assert.Empty(SchemaPlanner.Create(schema, complete, DateTimeOffset.UnixEpoch).Operations);
    }

    /// <summary>他組織或遺失既有解決方案時，規劃不回傳可用候選。</summary>
    [Fact]
    public void G2_Key_Column_Plan_Rejects_Organization_And_Baseline_Drift()
    {
        var schema = G2KeyColumnPhase.Create();
        var before = Snapshot(schema);
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(schema,
            before with { Organization = "construction" }, DateTimeOffset.UnixEpoch));
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(schema,
            before with { Solutions = [] }, DateTimeOffset.UnixEpoch));
    }

    /// <summary>缺表項、縮短長度或提前接上索引時，嚴格 schema 驗證應停止。</summary>
    [Fact]
    public void G2_Key_Column_Manifest_Rejects_Scope_And_Column_Drift()
    {
        var schema = G2KeyColumnPhase.Create();
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(schema with { Entities = schema.Entities.Skip(1).ToArray() }));
        var entities = schema.Entities.ToArray();
        entities[0] = entities[0] with { Fields = [entities[0].Fields[0] with { MaxLength = 40 }] };
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(schema with { Entities = entities }));
        entities[0] = schema.Entities[0] with
        {
            Keys = [new SchemaKey { LogicalName = "new_ak_premature", Attributes = ["new_dedupekey"] }]
        };
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(schema with { Entities = entities }));
    }

    /// <summary>真 CLI 分流只接受兩種核定 G2 階段及正確組織，錯誤參數必須在取得 SDK 前拒絕。</summary>
    [Theory]
    [InlineData("goodshepherd20", "10-key-columns", 1)]
    [InlineData("construction", "10-key-columns", 0)]
    [InlineData("association", "10-key-columns", 0)]
    [InlineData("goodshepherd20", "10", 1)]
    [InlineData("construction", "10", 0)]
    [InlineData("association", "10", 0)]
    [InlineData("goodshepherdback", "10", 0)]
    [InlineData("goodshepherd20", "11", 0)]
    [InlineData("goodshepherd20", "10", 0, "--registration")]
    [InlineData("goodshepherd20", "10", 0, "--gs2-guards")]
    [InlineData("goodshepherd20", "10-key-columns", 0, "--registration")]
    [InlineData("goodshepherd20", "10-key-columns", 0, "--gs2-guards")]
    public void G2_Key_Column_Cli_Rejects_Invalid_Scope(string organization, string phase, int expectedConnections, string? disallowedFlag = null)
    {
        var connector = new ConnectionProbe();
        using var output = new StringWriter();
        Exception? failure = null;

        string[] args = ["plan", "--org", organization, "--phase", phase];
        if (disallowedFlag is not null) args = [.. args, disallowedFlag];
        var exit = DeploymentCli.Run(args,
            connector, output, exception => failure = exception, cancellationToken: CancellationToken.None);

        Assert.Equal(expectedConnections, connector.Calls);
        if (expectedConnections == 1)
        {
            Assert.Equal(1, exit);
            Assert.Same(connector.ExpectedFailure, failure);
        }
        else
        {
            Assert.Equal(2, exit);
            Assert.Null(failure);
        }
    }

    /// <summary>記錄 CLI 是否試圖借用租約，任何呼叫都在真正建立網路或資源前停止。</summary>
    private sealed class ConnectionProbe : IOrganizationConnector
    {
        /// <summary>合成故障用於確認 CLI 辨認有效參數並走到組織連線邊界。</summary>
        internal Exception ExpectedFailure { get; } = new InvalidOperationException("Synthetic connector stop.");

        /// <summary>單次 CLI 嘗試取得租約的次數，未核定組織應為零。</summary>
        internal int Calls { get; private set; }

        /// <summary>保留第一個連線邊界證據，未建立 SDK 租約或連線。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            Calls++;
            throw ExpectedFailure;
        }
    }

    /// <summary>只借用通用合成工具建立 baseline，補欄前後分別驗新增及零差異。</summary>
    private static SchemaSnapshot Snapshot(SchemaDefinition schema, bool includeColumns = false) =>
        SchemaPlannerTests.CompleteSnapshot(schema with
        {
            Entities = schema.Entities.Select(entity => entity with
            {
                Fields = includeColumns ? [entity.Fields[0] with { Phase = 1 }] : []
            }).ToArray()
        }) with { Organization = "goodshepherd20" };
}
