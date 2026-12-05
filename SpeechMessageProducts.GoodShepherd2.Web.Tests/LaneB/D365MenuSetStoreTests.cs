/*
檔案整體說明
目的與定位：保護 G1-4 D365MenuSetStore 對規劃書 §4.6.1 new_menuset schema 的離線資料契約。
測試僅使用 Moq IOrganizationService 與合成 Entity，不連線 D365、不建立實體、不修改 metadata，
也不把離線成功描述成線 C G1-0b schema 讀回或實機驗收。
狀態選項整數採測試專用合成值，不構成實際D365 metadata證據；任何真實mapping或資料寫入都必須等待
線 C G1-0b schema readback 通過。
主要功能與流程：驗證讀取 query 同時限制 account tenant 與 new_linechannel，回傳值保留正式 Dataverse
主鍵並完全脫離 Entity；同一主鍵重複、錯誤主鍵、lookup scope 偏移、錯誤欄位型別或未知狀態皆在發布前
拒絕。Upsert 測試核對 C-020 的租戶、Channel、角色、版本四欄 KeyAttributes、new_name、
Channel lookup、new_menustate 及可選欄位，確認重試使用相同替代鍵、保留未指定欄位、只清除明確要求重設的錯誤。另以同教會雙 Channel 驗證鍵隔離。取消與 SDK 故障
測試確認取消前不呼叫 SDK，且同步 SDK 原始例外不被包裝或吞掉。已發布 metadata 案例另用合成回應
驗證 Active 四欄鍵和繁中狀態對應，並在結構矛盾時停止於資料操作前。
建立登記測試注入重送與確認逾時，檢查衝突不覆寫。綁定測試注入錯誤範圍、摘要及競爭，
驗證只有同教會、同 Channel、同角色與版本的已登記列才會以原列版本寫入。
整組發布案例模擬列版本衝突、重送、部分就緒及供應商歸屬錯誤，驗證單次交易與完整候選邊界。
使用邊界與維護：每個測試自行建立 strict Moq service 與記憶體 EntityCollection；store 只借用 mock，
沒有 lease、連線、Stream、Task、timer 或背景工作需要釋放。finally 無外部資源需清理，Moq setup 只在
單一測試生命週期內存在。所有斷言皆為本機合成證據，真實 D365 使用須待線 C G1-0b readback。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd2.Web.LaneB;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.LaneB;

/// <summary>new_menuset Dataverse adapter 的合成 SDK schema、scope、穩定身分及錯誤契約。</summary>
public sealed class D365MenuSetStoreTests
{
    private static readonly Guid TenantId = Guid.Parse("b8e1a019-7915-4e49-8f26-8b166225d681");
    private static readonly Guid ChannelId = Guid.Parse("21bc65ce-d529-4a21-804b-f0f8ccbd6005");
    private static readonly Guid RowId = Guid.Parse("081e5927-8227-4b92-a294-c157683f2ad0");
    private static readonly Guid OtherRowId = Guid.Parse("e608320a-a9bf-4fa1-b9e5-82dd86e385f3");
    private static readonly string[] ScopeAttributes = ["new_tenantid", "new_channelid"];
    private static readonly object[] ScopeIds = [TenantId, ChannelId];
    private static readonly Dictionary<D365MenuSetState, int> SyntheticStateValues =
        new Dictionary<D365MenuSetState, int>
        {
            [D365MenuSetState.Creating] = 811001,
            [D365MenuSetState.Ready] = 811002,
            [D365MenuSetState.Swapping] = 811003,
            [D365MenuSetState.CleanupPending] = 811004,
            [D365MenuSetState.Cleaned] = 811005,
            [D365MenuSetState.Failed] = 811006
        };

    /// <summary>選項以已發布的 1028 標籤映射，SDK 順序與核定清單順序可以不同。</summary>
    [Theory]
    [InlineData("valid")]
    [InlineData("pending-key")]
    [InlineData("missing-channel")]
    [InlineData("duplicate-value")]
    [InlineData("wrong-label")]
    public void OpenPublished_RequiresActiveKeyAndExactLocalizedMapping(string scenario)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var key = new EntityKeyMetadata
        {
            LogicalName = "new_ak_menuset",
            KeyAttributes = scenario == "missing-channel" ? ["new_tenantid", "new_menurole", "new_templateversion"] :
                ["new_templateversion", "new_channelid", "new_menurole", "new_tenantid"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(key.EntityKeyIndexStatus))!.SetValue(key,
            scenario == "pending-key" ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active);
        var metadata = new EntityMetadata { LogicalName = "new_menuset" };
        typeof(EntityMetadata).GetProperty(nameof(metadata.Keys))!.SetValue(metadata, new[] { key });
        var states = new OptionSetMetadata();
        states.Options.Add(new OptionMetadata(new Label("失敗", 1028), 811006));
        states.Options.Add(new OptionMetadata(new Label("待清理", 1028), 811004));
        states.Options.Add(new OptionMetadata(new Label("已清理", 1028), 811005));
        states.Options.Add(new OptionMetadata(new Label("建立中", 1028), 811001));
        states.Options.Add(new OptionMetadata(new Label(scenario == "wrong-label" ? "未知" : "已就緒", 1028),
            scenario == "duplicate-value" ? 811001 : 811002));
        states.Options.Add(new OptionMetadata(new Label("換版中", 1028), 811003));
        typeof(EntityMetadata).GetProperty(nameof(metadata.Attributes))!.SetValue(metadata, new AttributeMetadata[]
        {
            new PicklistAttributeMetadata { LogicalName = "new_menustate", OptionSet = states }
        });
        sdk.Setup(service => service.Execute(It.IsAny<RetrieveEntityRequest>()))
            .Returns<OrganizationRequest>(request =>
            {
                var read = Assert.IsType<RetrieveEntityRequest>(request);
                Assert.Equal("new_menuset", read.LogicalName);
                Assert.Equal(EntityFilters.Entity | EntityFilters.Attributes, read.EntityFilters);
                Assert.False(read.RetrieveAsIfPublished);
                return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = metadata } };
            });
        if (scenario == "valid")
        {
            sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
                .Returns(new EntityCollection(new List<Entity> { Row(RowId) }));
            var store = D365MenuSetStore.OpenPublished(sdk.Object, TenantId, ChannelId, CancellationToken.None);
            Assert.Equal(D365MenuSetState.Ready, Assert.Single(store.ReadAll(CancellationToken.None)).State);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(
                () => D365MenuSetStore.OpenPublished(sdk.Object, TenantId, ChannelId, CancellationToken.None));
        }
        sdk.VerifyAll();
    }

    /// <summary>已取消的唯讀檢查不得向 D365 查詢 metadata。</summary>
    [Fact]
    public void OpenPublished_PreCanceled_DoesNotCallSdk()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        Assert.Throws<OperationCanceledException>(() =>
            D365MenuSetStore.OpenPublished(sdk.Object, TenantId, ChannelId, new CancellationToken(true)));
        sdk.VerifyNoOtherCalls();
    }

    /// <summary>查詢必須同時限制租戶與Channel，並以正式列GUID產生脫離SDK的狀態快照。</summary>
    [Fact]
    public void ReadAll_ScopesByTenantAndChannel_PreservesStableIdentity()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        QueryExpression? captured = null;
        sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query =>
        {
            captured = Assert.IsType<QueryExpression>(query);
            return new EntityCollection(new List<Entity> { Row(RowId) });
        });
        var store = CreateStore(sdk.Object);

        var rows = store.ReadAll(CancellationToken.None);

        var row = Assert.Single(rows);
        Assert.Equal(RowId, row.Id);
        Assert.Equal(TenantId, row.TenantId);
        Assert.Equal(ChannelId, row.ChannelId);
        Assert.Equal("⑤", row.RoleCode);
        Assert.Equal("v3", row.TemplateVersion);
        Assert.Equal(D365MenuSetState.Ready, row.State);
        Assert.Equal(ScopeAttributes, captured!.Criteria.Conditions.Select(value => value.AttributeName));
        Assert.Equal(ScopeIds, captured.Criteria.Conditions.Select(value => value.Values.Single()));
        Assert.Equal(4097, captured.TopCount);
        sdk.VerifyAll();
    }

    /// <summary>同一消費集合中重複的穩定主鍵必須阻止整批發布，而不依其他欄位合併資料。</summary>
    [Fact]
    public void ReadAll_DuplicateStableIdentity_FailsClosed()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns(new EntityCollection(new List<Entity> { Row(RowId), Row(RowId) }));
        var store = CreateStore(sdk.Object);

        Assert.Throws<InvalidOperationException>(() => store.ReadAll(CancellationToken.None));
        sdk.VerifyAll();
    }

    /// <summary>不同實體主鍵即使其他欄位內容相同仍各自保留為不同資料列。</summary>
    [Fact]
    public void ReadAll_SameDisplayValuesWithDifferentIds_KeepsBothRows()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns(new EntityCollection(new List<Entity> { Row(RowId), InvalidRow(row => row["new_templateversion"] = "v4") }));
        var store = CreateStore(sdk.Object);

        var rows = store.ReadAll(CancellationToken.None);

        Assert.Equal(new[] { RowId, OtherRowId }, rows.Select(value => value.Id));
        sdk.VerifyAll();
    }

    /// <summary>同一教會與 Channel 內，兩個主鍵若指向同一角色版本，應拒絕整批並保留衝突供診斷。</summary>
    [Fact]
    public void ReadAll_DuplicateAlternateIdentity_FailsClosed()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns(new EntityCollection(new List<Entity> { Row(RowId), Row(OtherRowId) }));

        var error = Assert.Throws<InvalidOperationException>(() => CreateStore(sdk.Object).ReadAll(CancellationToken.None));
        Assert.Contains("alternate identity", error.Message, StringComparison.Ordinal);
    }

    /// <summary>lookup 與建構時scope不符時拒絕整批，確保查詢結果不跨教會或Channel發布。</summary>
    [Fact]
    public void ReadAll_ScopeMismatch_FailsClosed()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var row = Row(RowId);
        row["new_channelid"] = new EntityReference("new_linechannel", Guid.NewGuid());
        sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns(new EntityCollection(new List<Entity> { row }));
        var store = CreateStore(sdk.Object);

        Assert.Throws<InvalidOperationException>(() => store.ReadAll(CancellationToken.None));
        sdk.VerifyAll();
    }

    /// <summary>空主鍵、未知選項與欄位型別漂移均拒絕讀取，不發布不完整候選。</summary>
    [Fact]
    public void ReadAll_InvalidIdentityStateOrFieldType_FailsClosed()
    {
        var invalidRows = new[]
        {
            new Entity("new_menuset")
            {
                ["new_tenantid"] = new EntityReference("account", TenantId),
                ["new_channelid"] = new EntityReference("new_linechannel", ChannelId),
                ["new_menurole"] = "⑤",
                ["new_templateversion"] = "v3",
                ["new_menustate"] = new OptionSetValue(SyntheticStateValues[D365MenuSetState.Ready])
            },
            InvalidRow(row => row["new_menustate"] = new OptionSetValue(819999)),
            InvalidRow(row => row["new_menurole"] = 5)
        };

        foreach (var invalidRow in invalidRows)
        {
            var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
            sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>()))
                .Returns(new EntityCollection(new List<Entity> { invalidRow }));
            var store = CreateStore(sdk.Object);
            Assert.Throws<InvalidOperationException>(() => store.ReadAll(CancellationToken.None));
            sdk.VerifyAll();
        }
    }

    /// <summary>拒絕缺態、額外狀態及重複整數，並證明建構後不受來源字典變更影響。</summary>
    [Fact]
    public void Constructor_ValidatesAndCopiesStateOptionMapping()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var missing = SyntheticStateValues.ToDictionary(pair => pair.Key, pair => pair.Value);
        missing.Remove(D365MenuSetState.Failed);
        var duplicate = SyntheticStateValues.ToDictionary(pair => pair.Key, pair => pair.Value);
        duplicate[D365MenuSetState.Failed] = duplicate[D365MenuSetState.Ready];
        var extra = SyntheticStateValues.ToDictionary(pair => pair.Key, pair => pair.Value);
        extra.Remove(D365MenuSetState.Failed);
        extra[(D365MenuSetState)99] = 811099;
        Assert.Throws<ArgumentException>(() => new D365MenuSetStore(sdk.Object, TenantId, ChannelId, missing));
        Assert.Throws<ArgumentException>(() => new D365MenuSetStore(sdk.Object, TenantId, ChannelId, duplicate));
        Assert.Throws<ArgumentException>(() => new D365MenuSetStore(sdk.Object, TenantId, ChannelId, extra));

        var mutable = SyntheticStateValues.ToDictionary(pair => pair.Key, pair => pair.Value);
        var store = new D365MenuSetStore(sdk.Object, TenantId, ChannelId, mutable);
        mutable[D365MenuSetState.Ready] = 819999;
        sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>()))
            .Returns(new EntityCollection(new List<Entity> { Row(RowId) }));
        Assert.Equal(D365MenuSetState.Ready, Assert.Single(store.ReadAll(CancellationToken.None)).State);
        sdk.VerifyAll();
    }

    /// <summary>alternate key 必須逐欄符合規劃書，且Upsert保存固定Channel與所有schema狀態欄。</summary>
    [Fact]
    public void Upsert_UsesDeclaredAlternateKeyAndSchemaFields()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        Entity? captured = null;
        sdk.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
        {
            var upsert = Assert.IsType<UpsertRequest>(request);
            captured = upsert.Target;
            return new UpsertResponse { Results = { ["Target"] = new EntityReference("new_menuset", RowId) } };
        });
        var store = CreateStore(sdk.Object);

        var id = store.Upsert("⑤", "v3", D365MenuSetState.Swapping,
            "rich-001", "alias-001", "0123456789abcdef", "synthetic-failure", CancellationToken.None);

        Assert.Equal(RowId, id);
        Assert.Equal("new_menuset", captured!.LogicalName);
        Assert.Equal(4, captured.KeyAttributes.Count);
        Assert.Equal(new EntityReference("new_linechannel", ChannelId), captured.KeyAttributes["new_channelid"]);
        Assert.Equal(new EntityReference("account", TenantId), captured.KeyAttributes["new_tenantid"]);
        Assert.Equal("⑤", captured.KeyAttributes["new_menurole"]);
        Assert.Equal("v3", captured.KeyAttributes["new_templateversion"]);
        Assert.Equal(new EntityReference("account", TenantId), captured["new_tenantid"]);
        Assert.Equal(new EntityReference("new_linechannel", ChannelId), captured["new_channelid"]);
        Assert.Equal("⑤", captured["new_menurole"]);
        Assert.Equal("v3", captured["new_templateversion"]);
        Assert.Equal(new OptionSetValue(SyntheticStateValues[D365MenuSetState.Swapping]), captured["new_menustate"]);
        Assert.Equal("rich-001", captured["new_richmenuid"]);
        Assert.Equal("alias-001", captured["new_aliasid"]);
        Assert.Equal("0123456789abcdef", captured["new_imagehash"]);
        Assert.Equal("synthetic-failure", captured["new_lasterror"]);
        Assert.Contains(TenantId.ToString("N"), Assert.IsType<string>(captured["new_name"]), StringComparison.Ordinal);
        sdk.VerifyAll();
    }

    /// <summary>資料庫以四欄唯一鍵取得發起權。收到逾時後重送只會再次嘗試新增，衝突不能覆寫原列。</summary>
    [Fact]
    public void RecordCreateAttempt_ConflictingRetryNeverOverwrites()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var digest = new string('a', 64);
        var lostResponse = new TimeoutException("合成已寫入但回覆遺失");
        var collision = new InvalidOperationException("合成四欄唯一鍵衝突");
        var attempts = 0;
        sdk.Setup(x => x.Execute(It.IsAny<CreateRequest>())).Returns<OrganizationRequest>(request =>
        {
            var target = Assert.IsType<CreateRequest>(request).Target;
            Assert.Equal(new EntityReference("account", TenantId), target["new_tenantid"]);
            Assert.Equal(new EntityReference("new_linechannel", ChannelId), target["new_channelid"]);
            Assert.Equal("⑤", target["new_menurole"]);
            Assert.Equal("v3", target["new_templateversion"]);
            Assert.Equal(digest, target["new_imagehash"]);
            Assert.Equal(new OptionSetValue(SyntheticStateValues[D365MenuSetState.Creating]), target["new_menustate"]);
            Assert.False(target.Attributes.ContainsKey("new_richmenuid"));
            throw ++attempts == 1 ? lostResponse : collision;
        });
        var store = CreateStore(sdk.Object);

        Assert.Same(lostResponse, Assert.Throws<TimeoutException>(() => store.RecordCreateAttempt("⑤", "v3", digest, default)));
        Assert.Same(collision, Assert.Throws<InvalidOperationException>(() => store.RecordCreateAttempt("⑤", "v3", digest, default)));
        Assert.Equal(2, attempts);
    }

    /// <summary>LINE 正式識別僅綁定到讀回後的原列版本，未知結果可讀回驗證，跨範圍及內容錯配不得更新。</summary>
    [Theory]
    [InlineData("fresh")]
    [InlineData("same")]
    [InlineData("different-id")]
    [InlineData("wrong-channel")]
    [InlineData("wrong-hash")]
    [InlineData("wrong-version")]
    [InlineData("stale")]
    public void BindCreatedMenu_RequiresReadBackAndCompareAndSet(string scenario)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var digest = new string('a', 64);
        var row = Row(RowId);
        row.RowVersion = "42";
        row["new_menustate"] = new OptionSetValue(SyntheticStateValues[D365MenuSetState.Creating]);
        row["new_templateversion"] = scenario == "wrong-version" ? "v4" : "v3";
        row["new_channelid"] = new EntityReference("new_linechannel", scenario == "wrong-channel" ? OtherRowId : ChannelId);
        row["new_imagehash"] = scenario == "wrong-hash" ? new string('b', 64) : digest;
        row["new_richmenuid"] = scenario switch
        {
            "same" => "richmenu-original",
            "different-id" => "richmenu-different",
            _ => null
        };
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal(2, query.TopCount);
            Assert.Equal(new object[] { TenantId, ChannelId, "⑤", "v3" },
                query.Criteria.Conditions.Select(condition => Assert.Single(condition.Values)));
            Assert.Contains("versionnumber", query.ColumnSet.Columns);
            return new EntityCollection(new List<Entity> { row });
        });
        var conflict = new InvalidOperationException("合成列版本衝突");
        if (scenario is "fresh" or "stale")
            sdk.Setup(x => x.Execute(It.IsAny<UpdateRequest>())).Returns<OrganizationRequest>(request =>
            {
                var update = Assert.IsType<UpdateRequest>(request);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                Assert.Equal(RowId, update.Target.Id);
                Assert.Equal("42", update.Target.RowVersion);
                Assert.Equal("richmenu-original", update.Target["new_richmenuid"]);
                Assert.Single(update.Target.Attributes);
                return scenario == "stale" ? throw conflict : new UpdateResponse();
            });

        var store = CreateStore(sdk.Object);
        if (scenario is "fresh" or "same")
            store.BindCreatedMenu("⑤", "v3", digest, "richmenu-original", default);
        else
        {
            var error = Assert.Throws<InvalidOperationException>(() =>
                store.BindCreatedMenu("⑤", "v3", digest, "richmenu-original", default));
            if (scenario == "stale") Assert.Same(conflict, error);
        }
        sdk.Verify(x => x.Execute(It.IsAny<UpdateRequest>()), scenario is "fresh" or "stale" ? Times.Once() : Times.Never());
    }

    /// <summary>只有已確認的空集合是未發起，重複或不完整查詢維持結果未知，以免重送供應商建立。</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("found")]
    [InlineData("duplicate")]
    [InlineData("partial")]
    public void ReadCreateAttempt_OnlyCompleteEmptyResultIsMissing(string scenario)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var row = Row(RowId);
        row["new_templateversion"] = "v3";
        row["new_menustate"] = new OptionSetValue(SyntheticStateValues[D365MenuSetState.Creating]);
        var rows = new EntityCollection(scenario switch
        {
            "duplicate" => new List<Entity> { row, row },
            "found" => new List<Entity> { row },
            _ => new List<Entity>()
        }) { MoreRecords = scenario == "partial" };
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns(rows);
        var store = CreateStore(sdk.Object);

        if (scenario == "missing")
            Assert.Null(store.ReadCreateAttempt("⑤", "v3", default));
        else if (scenario == "found")
            Assert.Equal(RowId, store.ReadCreateAttempt("⑤", "v3", default)?.Id);
        else
            Assert.Throws<InvalidOperationException>(() => store.ReadCreateAttempt("⑤", "v3", default));
        sdk.Verify(x => x.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Once);
    }

    /// <summary>同版本的全部宮格一起轉為就緒，交易失敗可沿用原候選，重跑時確認同一整組。</summary>
    [Theory]
    [InlineData("fresh")]
    [InlineData("replay")]
    [InlineData("without-alias")]
    [InlineData("conflict")]
    [InlineData("partial")]
    [InlineData("wrong-provider")]
    [InlineData("wrong-alias")]
    [InlineData("incomplete")]
    public void PublishPreparedVersion_UsesOneConditionalTransaction(string scenario)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var prepared = new[]
        {
            new D365PreparedMenu("⑤", "richmenu-first", "g201-menu5", new string('a', 64)),
            new D365PreparedMenu("②", "richmenu-second", scenario == "without-alias" ? null : "g201-menu2", new string('b', 64))
        };
        var rows = new[] { Row(RowId), Row(OtherRowId) };
        for (var index = 0; index < rows.Length; index++)
        {
            var item = prepared[index];
            var ready = scenario is "replay" or "wrong-alias" || (scenario == "partial" && index == 0);
            rows[index].RowVersion = (42 + index).ToString(System.Globalization.CultureInfo.InvariantCulture);
            rows[index]["new_menurole"] = item.RoleCode;
            rows[index]["new_templateversion"] = "v3";
            rows[index]["new_richmenuid"] = scenario == "wrong-provider" && index == 1 ? "richmenu-foreign" : item.RichMenuId;
            rows[index]["new_imagehash"] = item.ImageHash;
            rows[index]["new_aliasid"] = scenario == "wrong-alias" && index == 1 ? "foreign-alias" : ready ? item.AliasId : null;
            rows[index]["new_menustate"] = new OptionSetValue(SyntheticStateValues[
                ready ? D365MenuSetState.Ready : D365MenuSetState.Creating]);
        }

        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
        {
            var query = Assert.IsType<QueryExpression>(request);
            Assert.Equal(new object[] { TenantId, ChannelId, "v3" },
                query.Criteria.Conditions.Select(condition => Assert.Single(condition.Values)));
            return new EntityCollection(scenario == "incomplete" ? [rows[0]] : rows.ToList());
        });
        var conflict = new InvalidOperationException("合成交易列版本衝突");
        if (scenario is "fresh" or "without-alias" or "conflict")
            sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
            {
                var transaction = Assert.IsType<ExecuteTransactionRequest>(request);
                Assert.False(transaction.ReturnResponses);
                Assert.Equal(2, transaction.Requests.Count);
                for (var index = 0; index < rows.Length; index++)
                {
                    var update = Assert.IsType<UpdateRequest>(transaction.Requests[index]);
                    Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                    Assert.Equal(rows[index].Id, update.Target.Id);
                    Assert.Equal(rows[index].RowVersion, update.Target.RowVersion);
                    Assert.Equal(prepared[index].AliasId, update.Target.GetAttributeValue<string>("new_aliasid"));
                    Assert.Equal(prepared[index].AliasId is not null, update.Target.Contains("new_aliasid"));
                    Assert.Equal(new OptionSetValue(SyntheticStateValues[D365MenuSetState.Ready]), update.Target["new_menustate"]);
                }
                return scenario == "conflict" ? throw conflict : new ExecuteTransactionResponse();
            });

        var store = CreateStore(sdk.Object);
        if (scenario is "fresh" or "replay" or "without-alias")
            store.PublishPreparedVersion("v3", prepared, default);
        else
        {
            var error = Assert.Throws<InvalidOperationException>(() => store.PublishPreparedVersion("v3", prepared, default));
            if (scenario == "conflict") Assert.Same(conflict, error);
        }
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()),
            scenario is "fresh" or "without-alias" or "conflict" ? Times.Once() : Times.Never());
    }

    /// <summary>清理標記須比較原組合，並以當次列版本在同一交易更新。重送及範圍失配不寫入。</summary>
    [Theory]
    [InlineData("pending")]
    [InlineData("cleaned")]
    [InlineData("replay")]
    [InlineData("changed")]
    [InlineData("skip-pending")]
    public void CleanupTransition_UsesOriginalGroupAndConditionalWrite(string scenario)
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var row = Row(RowId);
        row.RowVersion = "42";
        row["new_templateversion"] = "v3";
        row["new_richmenuid"] = "richmenu-original";
        var state = scenario is "cleaned" or "replay" ? D365MenuSetState.CleanupPending : D365MenuSetState.Ready;
        var destination = scenario is "cleaned" or "skip-pending" ? D365MenuSetState.Cleaned : D365MenuSetState.CleanupPending;
        row["new_menustate"] = new OptionSetValue(SyntheticStateValues[state]);
        sdk.Setup(x => x.RetrieveMultiple(It.IsAny<QueryBase>())).Returns(new EntityCollection([row]));
        var store = CreateStore(sdk.Object);
        var snapshot = store.ReadOperationVersion("v3", default);
        if (scenario == "changed") row["new_richmenuid"] = "richmenu-changed";
        if (scenario is "pending" or "cleaned")
        {
            sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns<OrganizationRequest>(request =>
            {
                var update = Assert.IsType<UpdateRequest>(Assert.Single(Assert.IsType<ExecuteTransactionRequest>(request).Requests));
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                Assert.Equal(RowId, update.Target.Id);
                Assert.Equal("42", update.Target.RowVersion);
                Assert.Equal(new OptionSetValue(SyntheticStateValues[destination]), update.Target["new_menustate"]);
                Assert.Single(update.Target.Attributes);
                return new ExecuteTransactionResponse();
            });
        }

        if (scenario is "changed" or "skip-pending")
            Assert.Throws<InvalidOperationException>(() => store.TransitionCleanup("v3", snapshot, destination, default));
        else
            store.TransitionCleanup("v3", snapshot, destination, default);
        sdk.Verify(x => x.Execute(It.IsAny<ExecuteTransactionRequest>()),
            scenario is "pending" or "cleaned" ? Times.Once() : Times.Never());
    }

    /// <summary>重試仍使用相同alternate key，且未提供的欄位全部省略，避免重試清除供應商識別及狀態。</summary>
    [Fact]
    public void Upsert_RetryUsesSameAlternateKey_AndOmitsNullOptionals()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var keys = new List<Dictionary<string, object>>();
        var targets = new List<Entity>();
        sdk.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
        {
            var target = Assert.IsType<UpsertRequest>(request).Target;
            keys.Add(new Dictionary<string, object>(target.KeyAttributes));
            targets.Add(target);
            return new UpsertResponse { Results = { ["Target"] = new EntityReference("new_menuset", RowId) } };
        });
        var store = CreateStore(sdk.Object);

        var first = store.Upsert("②", "v7", D365MenuSetState.Creating,
            null, null, null, null, CancellationToken.None);
        var retry = store.Upsert("②", "v7", D365MenuSetState.Creating,
            null, null, null, null, CancellationToken.None);

        Assert.Equal(first, retry);
        Assert.Equal(2, keys.Count);
        Assert.Equal(keys[0], keys[1]);
        Assert.Equal("②", keys[0]["new_menurole"]);
        Assert.Equal(2, targets.Count);
        foreach (var target in targets)
        {
            Assert.False(target.Attributes.ContainsKey("new_richmenuid"));
            Assert.False(target.Attributes.ContainsKey("new_aliasid"));
            Assert.False(target.Attributes.ContainsKey("new_imagehash"));
            Assert.False(target.Attributes.ContainsKey("new_lasterror"));
        }
        sdk.VerifyAll();
    }

    /// <summary>同教會相同角色版本在兩個 Channel 使用不同替代鍵，SDK 請求維持各自 Channel 範圍。</summary>
    [Fact]
    public void Upsert_SameTenantInTwoChannels_UsesSeparateKeys()
    {
        var secondChannel = Guid.Parse("a83065c3-683e-4789-80d7-d8567ba3d33c");
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var requests = new List<Entity>();
        sdk.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
        {
            requests.Add(Assert.IsType<UpsertRequest>(request).Target);
            return new UpsertResponse
            {
                Results = { ["Target"] = new EntityReference("new_menuset", requests.Count == 1 ? RowId : OtherRowId) }
            };
        });

        CreateStore(sdk.Object).Upsert("⑤", "v3", D365MenuSetState.Creating, null, null, null, null, CancellationToken.None);
        new D365MenuSetStore(sdk.Object, TenantId, secondChannel, SyntheticStateValues)
            .Upsert("⑤", "v3", D365MenuSetState.Creating, null, null, null, null, CancellationToken.None);

        Assert.Collection(requests,
            row => Assert.Equal(new EntityReference("new_linechannel", ChannelId), row.KeyAttributes["new_channelid"]),
            row => Assert.Equal(new EntityReference("new_linechannel", secondChannel), row.KeyAttributes["new_channelid"]));
    }

    /// <summary>完成狀態可明確清除舊錯誤，且維持供應商識別；禁止同時設定與清除。</summary>
    [Fact]
    public void Upsert_ClearLastError_OnlyClearsError()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
        {
            var row = Assert.IsType<UpsertRequest>(request).Target;
            Assert.Contains("new_lasterror", row.Attributes.Keys);
            Assert.Null(row["new_lasterror"]);
            Assert.DoesNotContain("new_richmenuid", row.Attributes.Keys);
            Assert.DoesNotContain("new_aliasid", row.Attributes.Keys);
            Assert.DoesNotContain("new_imagehash", row.Attributes.Keys);
            return new UpsertResponse { Results = { ["Target"] = new EntityReference("new_menuset", RowId) } };
        });
        var store = CreateStore(sdk.Object);

        Assert.Equal(RowId, store.Upsert("⑤", "v3", D365MenuSetState.Ready,
            null, null, null, null, CancellationToken.None, clearLastError: true));
        Assert.Throws<ArgumentException>(() => store.Upsert("⑤", "v3", D365MenuSetState.Ready,
            null, null, null, "synthetic-failure", CancellationToken.None, clearLastError: true));
        sdk.Verify(value => value.Execute(It.IsAny<OrganizationRequest>()), Times.Once);
    }

    /// <summary>未知共用角色、超欄位長度及未宣告狀態均在呼叫SDK前拒絕。</summary>
    [Fact]
    public void Upsert_InvalidRoleLengthOrState_DoesNotCallSdk()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var store = CreateStore(sdk.Object);

        Assert.Throws<ArgumentException>(() => store.Upsert("M0", "v1",
            D365MenuSetState.Ready, null, null, null, null, CancellationToken.None));
        Assert.Throws<ArgumentException>(() => store.Upsert("②", new string('x', 33),
            D365MenuSetState.Ready, null, null, null, null, CancellationToken.None));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Upsert("②", "v1",
            (D365MenuSetState)999, null, null, null, null, CancellationToken.None));
        sdk.Verify(value => value.Execute(It.IsAny<OrganizationRequest>()), Times.Never);
    }

    /// <summary>取消在SDK呼叫開始前生效，SDK故障則保留原始例外實例，不留下背景操作。</summary>
    [Fact]
    public void ReadOrUpsert_CancellationAndSdkFailure_AreObserved()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        var store = CreateStore(sdk.Object);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        Assert.Throws<OperationCanceledException>(() => store.ReadAll(canceled.Token));
        Assert.Throws<OperationCanceledException>(() => store.Upsert("②", "v1",
            D365MenuSetState.Creating, null, null, null, null, canceled.Token));
        sdk.Verify(value => value.RetrieveMultiple(It.IsAny<QueryBase>()), Times.Never);
        sdk.Verify(value => value.Execute(It.IsAny<OrganizationRequest>()), Times.Never);

        var failure = new IOException("synthetic-dataverse-failure");
        sdk.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Throws(failure);
        Assert.Same(failure, Assert.Throws<IOException>(() => store.ReadAll(CancellationToken.None)));
        sdk.VerifyAll();
    }

    /// <summary>以完整schema型別建立純合成 row，不透過網路或正式組織取得資料。</summary>
    /// <param name="id">此合成資料列的穩定Dataverse主鍵。</param>
    /// <returns>固定Tenant與Channel、角色和狀態均完整的new_menuset Entity。</returns>
    private static Entity Row(Guid id) => new("new_menuset", id)
    {
        ["new_tenantid"] = new EntityReference("account", TenantId),
        ["new_name"] = "menu-set-test",
        ["new_channelid"] = new EntityReference("new_linechannel", ChannelId),
        ["new_menurole"] = "⑤",
        ["new_templateversion"] = "v3",
        ["new_richmenuid"] = "rich-001",
        ["new_aliasid"] = "alias-001",
        ["new_imagehash"] = "0123456789abcdef",
        ["new_menustate"] = new OptionSetValue(SyntheticStateValues[D365MenuSetState.Ready]),
        ["new_lasterror"] = ""
    };

    /// <summary>複製本測試持有的合成有效列，再僅替換一個故障欄位。</summary>
    /// <param name="mutate">本測試專用的欄位故障注入。</param>
    /// <returns>帶穩定主鍵且含單一指定故障的 Entity。</returns>
    private static Entity InvalidRow(Action<Entity> mutate)
    {
        var row = Row(OtherRowId);
        mutate(row);
        return row;
    }

    /// <summary>建立使用本測試合成選項整數的離線store，不代表組織metadata已讀回。</summary>
    /// <param name="service">本測試擁有的strict SDK mock。</param>
    /// <returns>固定scope、複製測試選項映射並借用service的store。</returns>
    private static D365MenuSetStore CreateStore(IOrganizationService service) =>
        new(service, TenantId, ChannelId, SyntheticStateValues);
}
