/*
檔案整體說明
目的與定位：驗證 G2-1 暫定 D365 經文 adapter 的合成 SDK 呼叫形狀、原子提交與原事件終態讀回。
主要功能與流程：用 strict IOrganizationService 合成原 Contact 歷史、啟用經文、ExecuteTransaction 與交易後收據讀回，
驗證已有歷史使用 RowVersion CAS，收據 Create 與歷史更新同一交易。另注入所有候選近期已用的狀況，驗證
NoVerseAvailable 仍建立原事件收據，原事件重送不會因歷史變動再次選經文。
使用邊界與維護：所有資料列、時間、SDK response 都由單一 fixture 擁有，沒有真實 D365、LINE 或網路連線。
決定性斷言檢查交易請求順序、目標列、版本條件、教會／Contact／Channel／OperationId、收據終態、跨教會原事件重播拒絕與無額外 SDK 寫入。
另核對 receipt 主名稱由同一原 OperationId 穩定產生，不依變動的 Contact 或教會文字。
測試只證明合成 adapter 契約，不代表暫定結構已發布或正式讀回。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Daily;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Daily;

/// <summary>合成 SDK 驗證原子歷史／收據交易及無經文終態的可重播性。</summary>
public sealed class D365VerseReplySourceTests
{
    /// <summary>既有歷史以原 RowVersion 更新，事件收據在相同 ExecuteTransaction 中建立並完整讀回。</summary>
    [Fact]
    public void ExecuteWithChannel_UpdatesHistoryAndCreatesReceiptInOneTransaction()
    {
        var fixture = new Fixture(exhausted: false);

        var verse = D365VerseReplySource.ExecuteWithChannel(fixture.Service.Object, fixture.Scope,
            fixture.ChannelKey, fixture.ChannelId, fixture.ContactId, fixture.OperationId, fixture.UtcNow, default);

        Assert.NotNull(verse);
        Assert.Equal(2, fixture.TransactionRequests.Length);
        var historyUpdate = Assert.IsType<UpdateRequest>(fixture.TransactionRequests[0]);
        Assert.Equal(fixture.HistoryId, historyUpdate.Target.Id);
        Assert.Equal("27", historyUpdate.Target.RowVersion);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, historyUpdate.ConcurrencyBehavior);
        Assert.Equal("new_gs2versehistory", historyUpdate.Target.LogicalName);
        Assert.Equal(fixture.ContactId, historyUpdate.Target.GetAttributeValue<EntityReference>("new_contactid")?.Id);
        var receiptCreate = Assert.IsType<CreateRequest>(fixture.TransactionRequests[1]);
        Assert.Equal("new_gs2versereceipt", receiptCreate.Target.LogicalName);
        Assert.Equal(fixture.Scope.ChurchId,
            receiptCreate.Target.GetAttributeValue<EntityReference>("new_tenantid")?.Id);
        Assert.Equal(fixture.ContactId,
            receiptCreate.Target.GetAttributeValue<EntityReference>("new_contactid")?.Id);
        Assert.Equal(fixture.ChannelId,
            receiptCreate.Target.GetAttributeValue<EntityReference>("new_channelid")?.Id);
        Assert.Equal(fixture.OperationId.ToString("D"), receiptCreate.Target.GetAttributeValue<string>("new_operationid"));
        Assert.Equal($"Gs2VerseReceipt:{fixture.OperationId:N}",
            receiptCreate.Target.GetAttributeValue<string>("new_name"));
        Assert.InRange(receiptCreate.Target.GetAttributeValue<string>("new_name")!.Length, 1, 100);
        Assert.Equal((int)VerseReplySelectionStatus.Selected,
            receiptCreate.Target.GetAttributeValue<OptionSetValue>("new_selectionstatus")?.Value);
        Assert.Equal(1, fixture.TransactionCount);
        Assert.Equal(0, fixture.NonTransactionalWrites);
    }

    /// <summary>候選皆在最近歷史時也建立 NoVerseAvailable receipt，之後歷史變化不會改寫原事件結果。</summary>
    [Fact]
    public void ExecuteWithChannel_NoVerseAvailableCommitsReceiptAndReplaysIt()
    {
        var fixture = new Fixture(exhausted: true);

        var first = D365VerseReplySource.ExecuteWithChannel(fixture.Service.Object, fixture.Scope,
            fixture.ChannelKey, fixture.ChannelId, fixture.ContactId, fixture.OperationId, fixture.UtcNow, default);
        fixture.HistoryRow["new_recentverseids"] = "[]";
        var replay = D365VerseReplySource.ExecuteWithChannel(fixture.Service.Object, fixture.Scope,
            fixture.ChannelKey, fixture.ChannelId, fixture.ContactId, fixture.OperationId,
            fixture.UtcNow.AddMinutes(1), default);

        Assert.Null(first);
        Assert.Null(replay);
        Assert.Single(fixture.TransactionRequests);
        var receipt = Assert.IsType<CreateRequest>(fixture.TransactionRequests[0]).Target;
        Assert.Equal((int)VerseReplySelectionStatus.NoVerseAvailable,
            receipt.GetAttributeValue<OptionSetValue>("new_selectionstatus")?.Value);
        Assert.Null(receipt.GetAttributeValue<EntityReference>("new_verseid"));
        Assert.Equal(1, fixture.TransactionCount);
        Assert.Equal(0, fixture.NonTransactionalWrites);
    }

    /// <summary>原 webhook 事件若在教會改派後以新 scope 重送，必須先按全組織唯一 operation key 找到原收據並拒絕。</summary>
    [Fact]
    public void ExecuteWithChannel_OriginalEventReplayAfterChurchChangeDoesNotCreateSecondReceipt()
    {
        var fixture = new Fixture(exhausted: false);
        var movedChurch = Guid.NewGuid();
        var movedContact = Guid.NewGuid();
        fixture.HistoryReadbackOverride = new Entity("new_gs2versehistory", Guid.NewGuid())
        {
            RowVersion = "28",
            ["new_tenantid"] = new EntityReference("account", movedChurch),
            ["new_contactid"] = new EntityReference("contact", movedContact),
            ["new_recentverseids"] = "[]",
            ["statecode"] = new OptionSetValue(0)
        };
        fixture.ReceiptReadbackOverride = new Entity("new_gs2versereceipt", Guid.NewGuid())
        {
            ["new_tenantid"] = new EntityReference("account", fixture.Scope.ChurchId),
            ["new_contactid"] = new EntityReference("contact", fixture.ContactId),
            ["new_channelid"] = new EntityReference("new_linechannel", fixture.ChannelId),
            ["new_operationid"] = fixture.OperationId.ToString("D"),
            ["new_selectionstatus"] = new OptionSetValue((int)VerseReplySelectionStatus.Selected),
            ["new_verseid"] = new EntityReference("new_verse", fixture.CandidateIds[^1]),
            ["new_selectedon"] = fixture.UtcNow.UtcDateTime,
            ["statecode"] = new OptionSetValue(0)
        };

        Assert.Throws<InvalidOperationException>(() => D365VerseReplySource.ExecuteWithChannel(
            fixture.Service.Object, fixture.Scope with { ChurchId = movedChurch }, fixture.ChannelKey,
            fixture.ChannelId, movedContact, fixture.OperationId, fixture.UtcNow, default));

        Assert.Equal(0, fixture.TransactionCount);
        Assert.Equal(0, fixture.NonTransactionalWrites);
    }

    /// <summary>單案持有合成服務與稽核欄位，注入已用歷史及原子交易讀回。</summary>
    private sealed class Fixture
    {
        internal Fixture(bool exhausted)
        {
            HistoryId = Guid.NewGuid();
            var ids = Enumerable.Range(0, exhausted ? 10 : 10).Select(_ => Guid.NewGuid()).ToArray();
            CandidateIds = exhausted ? ids : [.. ids, Guid.NewGuid(), Guid.NewGuid()];
            HistoryRow = new Entity("new_gs2versehistory", HistoryId)
            {
                RowVersion = "27",
                ["new_tenantid"] = new EntityReference("account", Scope.ChurchId),
                ["new_contactid"] = new EntityReference("contact", ContactId),
                ["new_recentverseids"] = System.Text.Json.JsonSerializer.Serialize(ids),
                ["statecode"] = new OptionSetValue(0)
            };
            Candidates = CandidateIds.Select((id, index) => new Entity("new_verse", id)
            {
                ["new_name"] = $"合成經文 {index + 1}",
                ["new_text"] = $"合成經文正文 {index + 1}",
                ["new_isactive"] = new OptionSetValue(100000001),
                ["statecode"] = new OptionSetValue(0)
            }).ToArray();

            Service = new Mock<IOrganizationService>(MockBehavior.Strict);
            Service.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
                .Returns<QueryBase>(ReadRows);
            Service.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
                .Returns<OrganizationRequest>(Execute);
            Service.Setup(service => service.Retrieve("new_verse", It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns<string, Guid, ColumnSet>((_, id, _) => Candidates.Single(row => row.Id == id));
            Service.Setup(service => service.Create(It.IsAny<Entity>())).Callback(() => NonTransactionalWrites++);
            Service.Setup(service => service.Update(It.IsAny<Entity>())).Callback(() => NonTransactionalWrites++);
        }

        internal AttendanceScope Scope { get; } = new(Guid.NewGuid(), Guid.NewGuid());
        internal Guid ContactId { get; } = Guid.NewGuid();
        internal Guid ChannelId { get; } = Guid.NewGuid();
        internal string ChannelKey { get; } = "synthetic-channel-key";
        internal Guid OperationId { get; } = Guid.NewGuid();
        internal DateTimeOffset UtcNow { get; } = new(2026, 12, 8, 13, 45, 22, TimeSpan.Zero);
        internal Guid HistoryId { get; }
        internal Guid[] CandidateIds { get; }
        internal Entity HistoryRow { get; }
        internal Entity[] Candidates { get; }
        internal Entity? HistoryReadbackOverride { get; set; }
        internal Entity? ReceiptReadbackOverride { get; set; }
        internal OrganizationRequest[] TransactionRequests { get; private set; } = [];
        internal Mock<IOrganizationService> Service { get; }
        internal int TransactionCount { get; private set; }
        internal int NonTransactionalWrites { get; private set; }

        /// <summary>回傳固定兩表及候選列；receipt 只在 ExecuteTransaction 成功後可見。</summary>
        private EntityCollection ReadRows(QueryBase query)
        {
            var expression = Assert.IsType<QueryExpression>(query);
            return expression.EntityName switch
            {
                "new_gs2versereceipt" when ReceiptReadbackOverride is { } original &&
                    (expression.Criteria.Conditions.All(condition => condition.AttributeName != "new_tenantid") ||
                     Equals(expression.Criteria.Conditions.Single(condition => condition.AttributeName == "new_tenantid")
                         .Values.Single(), original.GetAttributeValue<EntityReference>("new_tenantid")?.Id)) =>
                    new EntityCollection([original]),
                "new_gs2versereceipt" when TransactionCount > 0 => new EntityCollection([ReceiptRow()]),
                "new_gs2versereceipt" => new EntityCollection([]),
                "new_gs2versehistory" => new EntityCollection([HistoryReadbackOverride ?? HistoryRow]),
                "new_verse" => new EntityCollection(Candidates),
                _ => throw new InvalidOperationException("Unexpected synthetic query.")
            };
        }

        /// <summary>只接受原子交易，並模擬 transaction commit 後的原收據讀回。</summary>
        private OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is not ExecuteTransactionRequest transaction)
            {
                NonTransactionalWrites++;
                throw new InvalidOperationException("Expected one ExecuteTransactionRequest.");
            }
            Assert.False(transaction.ReturnResponses);
            TransactionCount++;
            TransactionRequests = transaction.Requests.ToArray();
            return new ExecuteTransactionResponse();
        }

        /// <summary>建立交易成功後的完整 Active receipt row。</summary>
        private Entity ReceiptRow()
        {
            var create = Assert.IsType<CreateRequest>(TransactionRequests[^1]).Target;
            return new Entity("new_gs2versereceipt", Guid.NewGuid())
            {
                ["new_tenantid"] = create.GetAttributeValue<EntityReference>("new_tenantid"),
                ["new_contactid"] = create.GetAttributeValue<EntityReference>("new_contactid"),
                ["new_channelid"] = create.GetAttributeValue<EntityReference>("new_channelid"),
                ["new_operationid"] = create.GetAttributeValue<string>("new_operationid"),
                ["new_selectionstatus"] = create.GetAttributeValue<OptionSetValue>("new_selectionstatus"),
                ["new_verseid"] = create.GetAttributeValue<EntityReference>("new_verseid"),
                ["new_selectedon"] = create.GetAttributeValue<DateTime>("new_selectedon"),
                ["statecode"] = new OptionSetValue(0)
            };
        }
    }
}
