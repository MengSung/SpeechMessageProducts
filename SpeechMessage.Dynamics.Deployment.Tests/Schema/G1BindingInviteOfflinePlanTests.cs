/*
 * 檔案整體說明
 * 目的與定位：以正式 SchemaPlanner 驗證 CX-017、CR-B-003／009／010 的綁定、失敗鎖定及保護碼結構。
 * 主要功能與流程：驗證合成已發布中繼資料下的新增欄位、OrganizationOwned 稽核旁表、Channel 與主體摘要鍵，
 * 並注入同名舊欄、稽核差異、錯誤實體與額外操作，確認只新增計畫及精確範圍。
 * 使用邊界與維護：合成快照為測試方法所有；正式複本的歷史匯出另在明確指定的離線案例使用。
 * 測試不連線或執行實機部署。物件限單次測試，沒有背景程序、共享可變資料或需清理的遠端資源。
 */
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk.Metadata;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Xunit.Abstractions;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>核對核定測試複本、CR-B-003／009／010 欄位契約、只新增邊界與稽核。</summary>
public sealed class G1BindingInviteOfflinePlanTests
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly Guid ContactId = new("608861bc-50a4-4c5f-a02c-21fe1943e2cf");
    private static readonly Guid InviteId = new("ee61bfa7-b2ef-f111-8cd2-00155d007916");
    private static readonly Guid ChannelId = new("28fee595-d3d9-f111-8cca-00155d007916");
    private static readonly string[] FailureKeyAttributes = ["new_channelid", "new_subjectdigest"];
    private readonly ITestOutputHelper output;

    /// <summary>由測試框架暫存離線計畫雜湊及操作，不輸出可執行的部署檔案。</summary>
    public G1BindingInviteOfflinePlanTests(ITestOutputHelper output) => this.output = output;

    /// <summary>模擬已有同名 Contact 欄位但稽核關閉或未投影，正式規劃器必須回報欄位衝突。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void ExistingContactFieldWithoutAuditIsRejected(bool? audit)
    {
        var (definition, snapshot) = Candidate();
        var actual = new SchemaFieldState(Guid.NewGuid(), "new_gs2linebindingkey", "string", 64,
            "None", false, [], "", "", [], false, audit);
        snapshot = ReplaceEntity(snapshot, "contact", entity => entity with { Fields = [.. entity.Fields, actual] });
        var failure = Assert.Throws<InvalidDataException>(() => SchemaPlanner.Create(definition, snapshot, DateTimeOffset.UnixEpoch));
        Assert.Contains("contact.new_gs2linebindingkey", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>模擬完整前置條件，驗證綁定欄、邀請欄與失敗摘要表只產生核定新增，不含舊欄修正或 UI。</summary>
    [Fact]
    public void MissingBindingInviteAndFailureSummaryProduceExactAdditions()
    {
        var (definition, snapshot) = Candidate();
        AssertPlan(definition, snapshot);
    }

    /// <summary>
    /// 保護 CR-B-009 的失敗限制持久結構。合成定義直接驗 OrganizationOwned、Audit、七欄型別、
    /// 必填性、Channel 查閱目標及 Channel＋主體摘要鍵的精確順序；所有純值僅由本測試方法擁有，
    /// 不連線 D365，也不保留跨案例資料。
    /// </summary>
    [Fact]
    public void InviteRedeemFailureDefinitionHasExactAuditedChannelScopedContract()
    {
        var (definition, _) = Candidate();
        var entity = Assert.Single(definition.Entities, candidate => candidate.LogicalName == "new_inviteredeemfailure");

        Assert.True(entity.IsNew);
        Assert.Equal("OrganizationOwned", entity.OwnershipType);
        Assert.True(entity.Audit);
        Assert.Equal("new_name", entity.PrimaryName);
        Assert.Collection(entity.Fields,
            field => AssertField(field, "new_name", "string", 100, required: true),
            field =>
            {
                AssertField(field, "new_channelid", "lookup", 0, required: true);
                Assert.Equal("new_linechannel", field.Target);
                Assert.Equal("NoCascade", field.CascadeMerge);
            },
            field => AssertField(field, "new_subjectdigest", "string", 64, required: true),
            field => AssertField(field, "new_recentattempts", "memo", 4000, required: true),
            field => AssertField(field, "new_failedattempts", "integer", 0, required: true),
            field =>
            {
                AssertField(field, "new_lockoutuntil", "datetime", 0, required: false);
                Assert.Equal("UserLocal", field.Behavior);
                Assert.Equal("DateAndTime", field.Format);
            },
            field =>
            {
                AssertField(field, "new_lastattempton", "datetime", 0, required: true);
                Assert.Equal("UserLocal", field.Behavior);
                Assert.Equal("DateAndTime", field.Format);
            });

        var key = Assert.Single(entity.Keys);
        Assert.Equal("new_ak_inviteredeemfailure", key.LogicalName);
        Assert.Equal(FailureKeyAttributes, key.Attributes);
    }

    /// <summary>
    /// 保護 CR-B-010 僅將 Data Protection 輸出放入既有邀請實體的必要 Memo 欄，並保留原雜湊唯一鍵。
    /// 合成定義斷言欄位型別、容量與必填性，合成快照不提供受保護碼或業務列，測試不接觸 D365。
    /// </summary>
    [Fact]
    public void MemberInviteProtectedCodeIsRequiredMemoAndKeepsTheExistingUniqueHashKey()
    {
        var (definition, snapshot) = Candidate();
        var invite = Assert.Single(definition.Entities, candidate => candidate.LogicalName == "new_memberinvite");
        var field = Assert.Single(invite.Fields, candidate => candidate.LogicalName == "new_codeprotected");

        Assert.Equal("memo", field.Type);
        Assert.Equal(4000, field.MaxLength);
        Assert.True(field.Required);
        var key = Assert.Single(snapshot.Entities.Single(entity => entity.LogicalName == "new_memberinvite").Keys);
        Assert.Equal("new_ak_memberinvite_codehash", key.LogicalName);
        Assert.Equal("new_codehash", Assert.Single(key.Attributes));
        Assert.Equal("Active", key.Status);
    }

    /// <summary>防止同名保護碼欄在欄位稽核關閉時被視為已符合 CR-B-010；失敗必須在建立計畫前發生。</summary>
    [Fact]
    public void MemberInviteProtectedCodeWithAuditDisabledIsRejected()
    {
        var (definition, snapshot) = Candidate();
        var invite = definition.Entities.Single(entity => entity.LogicalName == "new_memberinvite");
        var published = State(invite, InviteId) with
        {
            Keys = [Key("new_ak_memberinvite_codehash", "new_codehash")]
        };
        published = published with
        {
            Fields = published.Fields.Select(field => field.LogicalName == "new_codeprotected"
                ? field with { Audit = false } : field).ToArray()
        };
        snapshot = ReplaceEntity(snapshot, "new_memberinvite", _ => published);

        var failure = Assert.Throws<InvalidDataException>(() =>
            SchemaPlanner.Create(definition, snapshot, DateTimeOffset.UnixEpoch));
        Assert.Contains("new_memberinvite.new_codeprotected", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>產生 SDK 純值，既有 Contact 新欄必須啟用稽核；舊有欄位的預設仍為原值。</summary>
    [Fact]
    public void SdkContactAttributeHasAuditWithoutChangingExistingDefault()
    {
        var (definition, _) = Candidate();
        var contact = definition.Entities.Single(entity => entity.LogicalName == "contact");
        var field = contact.Fields.Single(item => item.LogicalName == "new_gs2linebindingkey");
        var metadata = Assert.IsType<StringAttributeMetadata>(SchemaDeploymentEngine.Attribute(field, false, 1028));
        Assert.True(metadata.IsAuditEnabled.Value);
        Assert.Equal(64, metadata.MaxLength);
        Assert.Equal(AttributeRequiredLevel.None, metadata.RequiredLevel.Value);
        var original = SchemaDeploymentEngine.Attribute(contact.Fields[0], false, 1028);
        Assert.False(original.IsAuditEnabled.Value);
    }

    /// <summary>模擬錯複本、錯實體、待啟用鍵和額外舊欄操作，確保正式規劃器逐項拒絕。</summary>
    [Fact]
    public void RejectsWrongIdentityDriftAndPendingKeys()
    {
        var (definition, snapshot) = Candidate();
        Assert.Throws<InvalidDataException>(() => Create(snapshot with { OrganizationId = Guid.NewGuid() }));
        Assert.Throws<InvalidDataException>(() => Create(ReplaceEntity(snapshot, "new_linechannel",
            entity => entity with { Id = Guid.NewGuid() })));
        Assert.Throws<InvalidDataException>(() => Create(ReplaceEntity(snapshot, "new_roleassignment",
            entity => entity with { Keys = entity.Keys.Select(key => key with { Status = "Pending" }).ToArray() })));
        Assert.Throws<InvalidDataException>(() => Create(ReplaceEntity(snapshot, "contact", entity => entity with { Fields = [] })));

        var field = new SchemaFieldState(Guid.NewGuid(), "new_channelid", "lookup", null,
            "None", false, ["contact"], "", "", [], false, true);
        Assert.Throws<InvalidDataException>(() => Create(ReplaceEntity(snapshot, "new_memberinvite",
            entity => entity with { Fields = [.. entity.Fields, field] })));

        var key = Key("new_ak_gs2linebinding", "new_gs2linebindingkey") with { Status = "Pending" };
        Assert.Throws<InvalidDataException>(() => Create(ReplaceEntity(snapshot, "contact", entity => entity with { Keys = [key] })));

        var failureDefinition = definition.Entities.Single(entity => entity.LogicalName == "new_inviteredeemfailure");
        var failureState = State(failureDefinition, Guid.NewGuid()) with
        {
            Keys = [Key("new_ak_inviteredeemfailure", "new_channelid", "new_subjectdigest")]
        };
        Assert.Throws<InvalidDataException>(() => Create(snapshot with
        {
            Entities = [.. snapshot.Entities, failureState with { Ownership = "UserOwned" }]
        }));
        Assert.Throws<InvalidDataException>(() => Create(snapshot with
        {
            Entities = [.. snapshot.Entities, failureState with { Audit = false }]
        }));
        Assert.Throws<InvalidDataException>(() => Create(snapshot with
        {
            Entities = [.. snapshot.Entities,
                failureState with { Keys = [Key("new_ak_inviteredeemfailure", "new_channelid", "new_lockoutuntil")] }]
        }));
        SchemaPlan Create(SchemaSnapshot candidate) => SchemaPlanner.Create(definition, candidate, DateTimeOffset.UnixEpoch);
    }

    /// <summary>已發布候選完全等值、鍵 Active 且方案包含時，驗收回零操作。</summary>
    [Fact]
    public void ExactPublishedFieldsAndActiveKeyProduceZeroAdditions()
    {
        var (definition, snapshot) = Candidate();
        foreach (var name in new[] { "contact", "new_memberinvite" })
        {
            var fields = definition.Entities.Single(entity => entity.LogicalName == name).Fields.Skip(1);
            snapshot = ReplaceEntity(snapshot, name, entity => entity with
            {
                Fields = [.. entity.Fields, .. fields.Select(field => new SchemaFieldState(Guid.NewGuid(),
                    field.LogicalName, field.Type, field.MaxLength > 0 ? field.MaxLength : null,
                    field.Required ? "ApplicationRequired" : "None", false,
                    field.Type == "lookup" ? [field.Target] : [], field.Behavior, field.Format, [], false, true))],
                Keys = name == "contact" ? [Key("new_ak_gs2linebinding", "new_gs2linebindingkey")] : entity.Keys
            });
        }
        var failure = definition.Entities.Single(entity => entity.LogicalName == "new_inviteredeemfailure");
        var failureState = State(failure, Guid.NewGuid()) with
        {
            Keys = [Key("new_ak_inviteredeemfailure", "new_channelid", "new_subjectdigest")]
        };
        snapshot = snapshot with
        {
            Entities = [.. snapshot.Entities, failureState],
            Components = [.. snapshot.Components,
                new SchemaComponentState(Guid.NewGuid(), 1, failureState.Id) { RootBehavior = 0 }]
        };
        var plan = SchemaPlanner.Create(definition, snapshot, DateTimeOffset.UnixEpoch);
        Assert.Empty(plan.Operations);
        Assert.Empty(plan.PendingKeys);
    }

    /// <summary>即使重算竄改後的完整性雜湊，額外操作仍無法通過白名單與重算。套用入口另在 SDK 前拒絕整批。</summary>
    [Fact]
    public void RehashedExtraOperationAndDirectApplyAreRejected()
    {
        var (definition, snapshot) = Candidate();
        var plan = SchemaPlanner.Create(definition, snapshot, DateTimeOffset.UnixEpoch);
        var extra = new SchemaOperation("IncludeAttribute", "contact", "new_lineid", Guid.NewGuid());
        var altered = plan with { Operations = [.. plan.Operations, extra], Sha256 = "" };
        altered = altered with { Sha256 = SchemaFiles.HashValue(altered) };
        Assert.Throws<InvalidDataException>(() => SchemaPlanner.ValidatePlan(altered, definition, snapshot));
        var invalidLookupOperation = plan with
        {
            Operations = plan.Operations.Select(operation => operation.Entity == "new_inviteredeemfailure" &&
                operation.Kind == "CreateLookup" && operation.Name == "new_channelid"
                    ? operation with { Kind = "CreateAttribute" } : operation).ToArray(),
            Sha256 = ""
        };
        invalidLookupOperation = invalidLookupOperation with { Sha256 = SchemaFiles.HashValue(invalidLookupOperation) };
        Assert.Throws<InvalidDataException>(() => G1BindingInvitePhase.RequireAdditions(invalidLookupOperation));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(definition with { PhaseScope = null }));
        Assert.Throws<InvalidDataException>(() => SchemaFiles.Validate(definition with { Views = [new SchemaView()] }));

        using var sdk = new MemoryOrganization();
        var engine = new SchemaDeploymentEngine(sdk, Path.GetTempPath(), TimeProvider.System);
        var repair = Assert.Throws<InvalidDataException>(() => engine.CompleteCreatedAudits(plan, snapshot, definition, CancellationToken.None));
        Assert.Equal("The binding and invite phase cannot repair existing metadata.", repair.Message);
        Assert.Empty(sdk.Writes);
    }

    /// <summary>以真 CLI 驗命令在正確測試複本進入既有 connector，其他測試組織一律在 connector 前拒絕。</summary>
    [Theory]
    [InlineData("goodshepherd20", 1)]
    [InlineData("construction", 2)]
    [InlineData("association", 2)]
    public void ControlledPhaseConnectorIsRestrictedToTheApprovedTestOrganization(string name, int expected)
    {
        var catalog = OrganizationCatalog.LoadDefault();
        var connector = new RejectingConnector();
        using var outputWriter = new StringWriter();
        var result = SchemaDeploymentCli.Run(["verify", "--org", name, "--phase", "9-binding-invite"],
            catalog.Get(name), catalog, connector, outputWriter, _ => { }, null, null, CancellationToken.None);
        Assert.Equal(expected, result);
        Assert.Equal(name == "goodshepherd20" ? 1 : 0, connector.Attempts);
    }

    /// <summary>本地真入口可以驗證分流；替身從不建立租約或開啟遠端。</summary>
    private sealed class RejectingConnector : IOrganizationConnector
    {
        /// <summary>真 connector 前的實際嘗試次數。</summary>
        internal int Attempts { get; private set; }

        /// <summary>記錄已入場後同步拒絕，離線測試不接 CRM。</summary>
        public OrganizationLease Connect(string organization)
        {
            Attempts++;
            throw new InvalidOperationException();
        }
    }

    /// <summary>明確指定核定組織的既有匯出，再以版本庫定義獨立重算本輪。若指定封存目錄則另存唯讀計畫，檔案由部署工具有界讀寫並關閉。</summary>
    [Fact]
    [Trait("Category", "LiveGS2")]
    public void ObservedPublishedExportProducesExactOfflinePlan()
    {
        var path = Environment.GetEnvironmentVariable("GS2_CX017_EXPORTED_METADATA");
        Assert.False(string.IsNullOrWhiteSpace(path), "GS2_CX017_EXPORTED_METADATA is required.");
        var snapshot = SchemaFiles.ReadBeforeSnapshot(path!);
        var existing = G1SecondBatch.ExtendTrialStage(SchemaFiles.LoadG1SecondBatch(DeploymentCli.FindRepositoryRoot()));
        var baseline = SchemaPlanner.Create(existing, snapshot, DateTimeOffset.UnixEpoch);
        Assert.Empty(baseline.Operations);
        Assert.Empty(baseline.PendingKeys);
        Assert.Equal("40CCE9A27CFF31D2400F66684EEB1F4CDEFC0981F2FF3D71D3E5CA27060FBC15", baseline.SchemaHash);
        var plan = AssertPlan(G1BindingInvitePhase.Extend(existing), snapshot);
        output.WriteLine("prior-schema={0}", baseline.SchemaHash);
        foreach (var operation in plan.Operations)
            output.WriteLine("{0} {1}.{2}", operation.Kind, operation.Entity, operation.Name);

        var destination = Environment.GetEnvironmentVariable("GS2_CX017_OFFLINE_EVIDENCE");
        if (!string.IsNullOrWhiteSpace(destination))
            _ = SchemaFiles.WriteNew(destination, "cx017-offline-plan.json", plan);
    }

    /// <summary>以明確測試資料核對完整新增與納入順序，並重算計畫完整性。</summary>
    private SchemaPlan AssertPlan(SchemaDefinition definition, SchemaSnapshot snapshot)
    {
        var plan = SchemaPlanner.Create(definition, snapshot, DateTimeOffset.UnixEpoch);
        SchemaPlanner.ValidatePlan(plan, definition, snapshot);
        Assert.Empty(plan.PendingKeys);
        Assert.Null(plan.Ui);
        Assert.Equal(new[]
        {
            ("CreateEntity", "new_inviteredeemfailure", "new_name"),
            ("CreateAttribute", "contact", "new_gs2linebindingkey"),
            ("CreateAttribute", "new_memberinvite", "new_redeemoperationid"),
            ("CreateAttribute", "new_memberinvite", "new_redeemersubjectdigest"),
            ("CreateAttribute", "new_memberinvite", "new_codeprotected"),
            ("CreateAttribute", "new_inviteredeemfailure", "new_subjectdigest"),
            ("CreateAttribute", "new_inviteredeemfailure", "new_recentattempts"),
            ("CreateAttribute", "new_inviteredeemfailure", "new_failedattempts"),
            ("CreateAttribute", "new_inviteredeemfailure", "new_lockoutuntil"),
            ("CreateAttribute", "new_inviteredeemfailure", "new_lastattempton"),
            ("CreateLookup", "new_memberinvite", "new_channelid"),
            ("CreateLookup", "new_inviteredeemfailure", "new_channelid"),
            ("CreateKey", "contact", "new_ak_gs2linebinding"),
            ("CreateKey", "new_inviteredeemfailure", "new_ak_inviteredeemfailure"),
            ("IncludeAttribute", "contact", "new_gs2linebindingkey"),
            ("IncludeKey", "contact", "new_ak_gs2linebinding"),
            ("IncludeAttribute", "new_memberinvite", "new_channelid"),
            ("IncludeAttribute", "new_memberinvite", "new_redeemoperationid"),
            ("IncludeAttribute", "new_memberinvite", "new_redeemersubjectdigest"),
            ("IncludeAttribute", "new_memberinvite", "new_codeprotected"),
            ("IncludeEntity", "new_inviteredeemfailure", "new_inviteredeemfailure"),
            ("IncludeAttribute", "new_inviteredeemfailure", "new_name"),
            ("IncludeAttribute", "new_inviteredeemfailure", "new_channelid"),
            ("IncludeAttribute", "new_inviteredeemfailure", "new_subjectdigest"),
            ("IncludeAttribute", "new_inviteredeemfailure", "new_recentattempts"),
            ("IncludeAttribute", "new_inviteredeemfailure", "new_failedattempts"),
            ("IncludeAttribute", "new_inviteredeemfailure", "new_lockoutuntil"),
            ("IncludeAttribute", "new_inviteredeemfailure", "new_lastattempton"),
            ("IncludeKey", "new_inviteredeemfailure", "new_ak_inviteredeemfailure")
        }, plan.Operations.Select(operation => (operation.Kind, operation.Entity, operation.Name)));
        output.WriteLine("schema={0}; snapshot={1}; plan={2}", plan.SchemaHash, plan.Fingerprint, plan.Sha256);
        return plan;
    }

    /// <summary>組裝僅有測試必需之前置欄及鍵的合成快照，正式 metadata ID 只用於驗身。</summary>
    private static (SchemaDefinition Definition, SchemaSnapshot Snapshot) Candidate()
    {
        var baseline = new SchemaDefinition
        {
            SchemaVersion = 1, ActivePhase = 9, PhaseScope = G1SecondBatch.TrialStageOption,
            Solution = "SpeechMessageCore", Publisher = "SpeechMessagePublisher", Prefix = "new",
            Entities =
            [
                Entity("contact", false, Text("new_lineid", 500)),
                Entity("new_memberinvite", true, Text("new_name", 100)),
                Entity("new_linechannel", true, Text("new_name", 100))
            ]
        };
        SchemaEntityState[] entities =
        [
            State(baseline.Entities[0], ContactId) with { Audit = true },
            State(baseline.Entities[1], InviteId) with { Keys = [Key("new_ak_memberinvite_codehash", "new_codehash")] },
            State(baseline.Entities[2], ChannelId),
            State(Entity("new_auditentry", true, Text("new_name", 100)), Guid.NewGuid()) with
            { Keys = [Key("new_ak_auditevent", "new_eventid", "new_tenantid")] },
            State(Entity("new_roleassignment", true, Text("new_name", 100)), Guid.NewGuid()) with
            { Keys = [Key("new_ak_roleassignment", "new_contactid", "new_roleid")] }
        ];
        var publisher = Guid.NewGuid();
        var snapshot = new SchemaSnapshot
        {
            Organization = "goodshepherd20", OrganizationId = OrganizationId, LanguageCode = 1028,
            Entities = entities,
            Solutions = [new(Guid.NewGuid(), "SpeechMessageCore", false, publisher)],
            Publishers = [new(publisher, "SpeechMessagePublisher", "new")],
            Components = entities.Select(entity => new SchemaComponentState(Guid.NewGuid(), 1, entity.Id) { RootBehavior = 0 }).ToArray()
        };
        return (G1BindingInvitePhase.Extend(baseline), snapshot);
    }

    /// <summary>建立固定長度的合成選填字串，讓實際型別檢查保持開啟。</summary>
    private static SchemaField Text(string name, int size) =>
        new() { LogicalName = name, DisplayName = name, Type = "string", Phase = 9, MaxLength = size };

    /// <summary>對單一欄位純值作決定性契約斷言，不接受同名但型別、長度或必填性不同的宣告。</summary>
    private static void AssertField(SchemaField field, string name, string type, int maxLength, bool required)
    {
        Assert.Equal(name, field.LogicalName);
        Assert.Equal(type, field.Type);
        Assert.Equal(maxLength, field.MaxLength);
        Assert.Equal(required, field.Required);
    }

    /// <summary>使用一個既有欄位表達基線；測試不把已有 Contact 視為新表。</summary>
    private static SchemaEntity Entity(string name, bool isNew, SchemaField field) =>
        new() { LogicalName = name, DisplayName = name, PluralName = name, IsNew = isNew, Audit = isNew,
            OwnershipType = "UserOwned", PrimaryName = field.LogicalName, Fields = [field] };

    /// <summary>將定義轉成已發布合成純值，保留欄型、必要性、owner、稽核與並行政策。</summary>
    private static SchemaEntityState State(SchemaEntity entity, Guid id) =>
        new(id, entity.LogicalName, entity.LogicalName + "id", entity.PrimaryName,
            entity.OwnershipType ?? "UserOwned", entity.Audit, entity.OptimisticConcurrency ?? true, false,
            entity.Fields.Select(field => new SchemaFieldState(Guid.NewGuid(), field.LogicalName, field.Type,
                field.MaxLength, field.Required ? "ApplicationRequired" : "None", field.Secured,
                field.Type == "lookup" ? [field.Target] : [], field.Behavior, field.Format, [], false,
                entity.IsNew && entity.Audit || field.RequiresAudit)).ToArray(), []);

    /// <summary>以完整有序欄位保留既有唯一鍵約束，狀態明記為 Active。</summary>
    private static SchemaKeyState Key(string name, params string[] attributes) => new(Guid.NewGuid(), name, attributes, "Active");

    /// <summary>更換一份測試快照中的單一實體，原來源集合保持完整且不因故障注入被改寫。</summary>
    private static SchemaSnapshot ReplaceEntity(SchemaSnapshot snapshot, string entity, Func<SchemaEntityState, SchemaEntityState> change) =>
        snapshot with { Entities = snapshot.Entities.Select(item => item.LogicalName == entity ? change(item) : item).ToArray() };
}
