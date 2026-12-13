/*
檔案整體說明
目的與定位：測試 CX-034 保留表只新增規劃，保護正式組織、歷史帳戶索引與新交易索引。
主要流程：驗保留表與時鐘的識別、版次長度及回合授權表的用途、原案唯一鍵、版次及正式身分形狀，再於可重生的合成發布快照驗來源、產生 SchemaPlanner 操作並注入其他組織、未啟用舊鍵及未核定操作。基準保留識別只准額外建立一個非必填的正式帳戶文字欄。
使用邊界與維護：所有 metadata 都是純合成，沒有連線、身分、檔案租約或 SDK 寫入。本測試不宣稱 Custom API 已安裝或資料 store 已上線。
*/
using System;
using System.IO;
using System.Linq;
using System.Threading;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以正式 planner 驗證新表、索引及可容納其正式 RowVersion 的最小升級。</summary>
public sealed class F12ReservationSchemaTests
{
    /// <summary>與正式固定選項定義比對的穩定用途標籤，供唯讀合成案例重用。</summary>
    private static readonly string[] PurposeLabels = ["線 A 測試", "彩排", "壓力彩排"];

    private static readonly int[] PurposeValues = [100000000, 100000001, 100000002];

    /// <summary>合批須在原帳戶鍵有效時完整追溯到 CX-034。替換來源、夾帶欄位或遺失舊鍵均在連線前拒絕。</summary>
    [Fact]
    public void ChangeOrderRequiresExactStorageAndOriginalKeys()
    {
        var catalog = OrganizationCatalog.Load(DeploymentCli.FindRepositoryRoot());
        var source = F12ReservationSchema.ChangeOrder();
        var batch = SchemaChangeOrderBatch.Create([source], Snapshot(), DateTimeOffset.UnixEpoch, catalog);
        Assert.All(batch.Operations, operation => Assert.Equal("CX-034", operation.ChangeOrderId));
        Assert.Equal(3, batch.Operations.Count(operation => operation.Kind == "CreateEntity"));
        Assert.Equal(6, batch.Operations.Count(operation => operation.Kind == "CreateKey"));
        Assert.Throws<InvalidDataException>(() => SchemaChangeOrderBatch.Create(
            [source], Snapshot("Pending"), DateTimeOffset.UnixEpoch, catalog));
        var account = source.Entities.Single(table => table.LogicalName == "account");
        var other = account.Fields[0] with { LogicalName = "new_unknown" };
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireDefinition(source with
        {
            Entities = [account with { Fields = [.. account.Fields, other] }, .. source.Entities.Skip(1)]
        }));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireDefinition(source with { ChangeOrderId = "CR-A-012" }));
        Assert.Throws<InvalidDataException>(() => SchemaAddOnlyScope.RequireDefinition(source with { Organization = "association" }));
    }

    /// <summary>只應新增固定保留、回合核定、時鐘表及帳戶影子欄，不可挾帶更新或其他範圍。</summary>
    [Fact]
    public void ReservationDefinitionProducesOnlyBoundedAdditions()
    {
        var purpose = F12ReservationSchema.Definition().Entities
            .Single(entity => entity.LogicalName == "new_f12reservation").Fields
            .Single(field => field.LogicalName == "new_purpose");
        Assert.True(PurposeLabels.SequenceEqual(purpose.Options.Select(option => option.Label)));

        var plan = F12ReservationSchema.Plan(Snapshot(), DateTimeOffset.UnixEpoch);
        Assert.Empty(plan.PendingKeys);
        Assert.Equal<string>(["new_f12clockauthority", "new_f12reservation", "new_f12roundgrant"],
            plan.Operations.Where(x => x.Kind == "CreateEntity").Select(x => x.Entity).Order().ToArray());
        Assert.Equal<string>(["new_ak_f12app", "new_ak_f12code", "new_ak_f12reservationop"],
            plan.Operations.Where(x => x.Kind == "CreateKey" && x.Entity == "new_f12reservation")
                .Select(x => x.Name).Order().ToArray());
        Assert.Contains(new SchemaOperation("CreateAttribute", "account", "new_f12protectedcode", Guid.Empty), plan.Operations);
        var retention = F12ReservationSchema.Definition().Entities.Single(entity => entity.LogicalName == "account").Fields
            .Single(field => field.LogicalName == "new_f12rehearsalbaselineid");
        Assert.Equal("string", retention.Type);
        Assert.Equal(36, retention.MaxLength);
        Assert.False(retention.Required);
        Assert.Contains(new SchemaOperation("CreateAttribute", "account", retention.LogicalName, Guid.Empty), plan.Operations);
        Assert.Contains(new SchemaOperation("CreateKey", "account", "new_ak_f12protectedcode", Guid.Empty), plan.Operations);
        Assert.Throws<InvalidDataException>(() => F12ReservationSchema.RequireAdditions(plan with
        {
            Operations = [.. plan.Operations, new SchemaOperation("CreateAttribute", "contact", "new_unapproved", Guid.Empty)],
        }));
    }

    /// <summary>保留列操作鍵、身分、回執及啟動識別必須容納完整 D 格式。兩個版次固定為十九位十進位，建戶前帳戶版次可缺省。</summary>
    [Fact]
    public void ReservationAndClockColumnsMatchCanonicalWireFormats()
    {
        var tables = F12ReservationSchema.Definition().Entities;
        var fields = tables.Single(table => table.LogicalName == "new_f12reservation").Fields
            .ToDictionary(field => field.LogicalName);
        foreach (var name in new[]
        {
            "new_name", "new_applicationguid", "new_reserveoperation", "new_operatorguid", "new_roundguid",
            "new_accountguid", "new_createoperation", "new_confirmoperation", "new_receiptguid", "new_cleanupoperation"
        })
        {
            Assert.Equal("string", fields[name].Type);
            Assert.Equal(36, fields[name].MaxLength);
        }

        Assert.True(fields["new_applicationversion"] is { Type: "string", MaxLength: 19, Required: true });
        Assert.True(fields["new_accountversion"] is { Type: "string", MaxLength: 19, Required: false });
        var boot = tables.Single(table => table.LogicalName == "new_f12clockauthority").Fields
            .Single(field => field.LogicalName == "new_bootidentity");
        Assert.True(boot is { Type: "string", MaxLength: 36, Required: true });
    }

    /// <summary>清冊只為一個正式原案件核定一次回合。資料端依 D19 原版次、D36 正式身分及固定用途讀回。</summary>
    [Fact]
    public void RoundGrantSchemaRetainsExactAuthoritativeColumnsAndKey()
    {
        var grant = F12ReservationSchema.Definition().Entities.Single(entity => entity.LogicalName == "new_f12roundgrant");
        Assert.True(grant is { IsNew: true, Audit: true, OptimisticConcurrency: true });
        Assert.Equal("OrganizationOwned", grant.OwnershipType);
        Assert.Equal("new_name", grant.PrimaryName);
        var key = Assert.Single(grant.Keys);
        Assert.Equal("new_ak_f12roundgrant_application", key.LogicalName);
        Assert.Equal("new_applicationguid", Assert.Single(key.Attributes));

        var fields = grant.Fields.ToDictionary(field => field.LogicalName);
        Assert.Equal(12, fields.Count);
        Assert.All(fields.Values, field => Assert.True(field.Required));
        foreach (var name in new[] { "new_applicationguid", "new_executorid", "new_operatorid", "new_roundguid", "new_reviewerguid" })
        {
            Assert.Equal("string", fields[name].Type);
            Assert.Equal(36, fields[name].MaxLength);
        }
        Assert.Equal(19, fields["new_applicationversion"].MaxLength);
        Assert.True(fields["new_reviewversion"] is { Type: "integer", Minimum: 1, Maximum: int.MaxValue });
        Assert.Equal("datetime", fields["new_reviewedutc"].Type);
        Assert.True(fields["new_retainbaseline"] is { Type: "integer", Minimum: 0, Maximum: 1 });
        Assert.Equal(PurposeLabels, fields["new_purpose"].Options.Select(option => option.Label));
        Assert.Equal(PurposeValues, fields["new_purpose"].Options.Select(option => option.Value));
    }

    /// <summary>同名錯組織或原帳戶索引未 Active 時，規劃不產出候選。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RejectsForeignOrganizationOrInactiveOriginalKey(bool foreign)
    {
        var input = Snapshot(foreign ? "Active" : "Pending");
        if (foreign)
            input = input with { OrganizationId = Guid.NewGuid() };
        Assert.Throws<InvalidDataException>(() => F12ReservationSchema.Plan(input, DateTimeOffset.UnixEpoch));
    }

    /// <summary>使用可選的封存已發布快照，驗 D365 9.1 正式身份以及輸出僅含試用結構增量。</summary>
    [Fact]
    public void ReplaysThePublishedSnapshotWhenProvided()
    {
        var path = Environment.GetEnvironmentVariable("GS2_F12_RESERVATION_SNAPSHOT");
        if (string.IsNullOrWhiteSpace(path))
            return;

        var snapshot = SchemaFiles.ReadBeforeSnapshot(path);
        var plan = F12ReservationSchema.Plan(snapshot, DateTimeOffset.UnixEpoch);
        Assert.Equal("goodshepherd20", plan.Organization);
        Assert.Empty(plan.PendingKeys);
        Assert.Equal(3, plan.Operations.Count(operation => operation.Kind == "CreateEntity"));
    }


    /// <summary>正式 CLI 的唯讀規劃與 verify 會進租約，但 apply 或錯組織在接觸任何路徑或網路之前拒絕。</summary>
    [Theory]
    [InlineData("plan", "goodshepherd20", 1, 1)]
    [InlineData("verify", "goodshepherd20", 1, 1)]
    [InlineData("apply", "goodshepherd20", 2, 0)]
    [InlineData("plan", "construction", 2, 0)]
    public void ReservationScopeAcceptsOnlyReadbackForOneOrganization(string verb, string organization, int code, int attempts)
    {
        var catalog = OrganizationCatalog.Load(DeploymentCli.FindRepositoryRoot());
        var connector = new RefusingConnector();
        using var output = new StringWriter();
        string[] arguments = ["plan", "--org", organization, "--phase", "9-f12-readonly"];
        arguments[0] = verb;
        if (verb == "apply")
            arguments = [.. arguments, "--plan", "cannot-write.json"];
        Assert.Equal(code, SchemaDeploymentCli.Run(arguments, catalog.GetTest(organization), catalog,
            connector, output, _ => { }, null, null, CancellationToken.None));
        Assert.Equal(attempts, connector.Attempts);
    }

    /// <summary>測試只觀察 Connect 邊界，一律拋錯，不持有真實 SDK 或連線。</summary>
    private sealed class RefusingConnector : IOrganizationConnector
    {
        /// <summary>由單案呼叫執行緒管理的呼叫次數。</summary>
        internal int Attempts { get; private set; }

        /// <summary>到達連線邊界後安全拒絕，無外部資料。</summary>
        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException("Offline connector boundary.");
        }
    }

    /// <summary>建立受控的既有鍵、方案、發行者與帳戶純值，沒有秘密及業務列。</summary>
    private static SchemaSnapshot Snapshot(string lookupStatus = "Active")
    {
        var account = new Guid("34d48c32-8eed-4ca4-986b-7d0776818c36");
        var publisher = new Guid("4da74d0d-3c94-4b9e-9bfc-35aac246daa1");
        return new SchemaSnapshot
        {
            Organization = "goodshepherd20", OrganizationId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            LanguageCode = 1028,
            Solutions = [new SchemaSolutionState(Guid.NewGuid(), "SpeechMessageCore", false, publisher)],
            Publishers = [new SchemaPublisherState(publisher, "SpeechMessagePublisher", "new")],
            Components = [new SchemaComponentState(Guid.NewGuid(), 1, account) { RootBehavior = 0 }],
            Entities = [new SchemaEntityState(account, "account", "accountid", "name", "UserOwned",
                false, true, false, [],
                [new SchemaKeyState(Guid.NewGuid(), "new_ak_tenant", ["new_tenantcode"], "Active"),
                 new SchemaKeyState(Guid.NewGuid(), "new_ak_tenantapplication", ["new_applicationid"], lookupStatus)])],
        };
    }
}
