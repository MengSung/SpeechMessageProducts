/*
檔案整體說明
目的與定位：離線驗證 M1 c001 接上實際 F9 建單入口，並以獨立的 D365 租約確認正式資料。
主要功能與流程：每案建立合成 F12 清冊、已啟用的測試租戶與會友、T01 配發、F8 角色指派及 F9 中繼資料。重用正式建單服務，先確認 F8 寫前證據與獨立讀回，再確認 F9 建單與獨立讀回。送卡案例以合成 F9 解析及 Gateway 驗證手機歸屬與寫前批次鍵。
使用邊界與維護：替身沒有網路、秘密或共用狀態；同一案例序列處理 SDK 租約，所有檔案與合成資料僅在本案使用。診斷由單一測試 owner 排空，測試最後移除自己建立的清冊、收據及暫存目錄。
驗證方式：核對兩種 Create 各一次、正式 ID 與租戶角色一致、確認後才前進、所有 SDK 租約關閉。注入外租戶角色、缺指派、舊授權、讀回歧異和未知提交，斷言停止或保留證據。送卡須拒絕錯會友、清理已認領或傳輸結果不明；核對發送正負案及批次重複。除發送紀錄外，另驗原待審單的寫前收據、條件刪除及新租約查無，用版本漂移、晚到決定、手機意圖與殘留故障證明不盲目刪除或重送。核准和手機送達另行實機驗收。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Line.Messaging;
using LineMessagingProcessor.Core;
using LineMessagingProcessor.Core.ChannelPool;
using LineMessagingProcessor.Core.Gateway;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Access;
using SpeechMessage.Approvals;
using SpeechMessage.Dynamics.Deployment.TestTenants;
using ToolUtilityNameSpace.Diagnostics;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live;

/// <summary>保護 M1 組合入口對組織與正式 F12 範圍的驗證，以及一次性寫入和讀回順序。</summary>
[Trait("Category", "Offline")]
[Trait("WP", "M1")]
public sealed class M1ShepherdApprovalCreateTests
{
    /// <summary>未送卡的原待審單只刪一次，再用新租約確認原主鍵與原事件均已消失。</summary>
    [Fact]
    public async Task MachinePendingCleanup_DeletesOriginalOnce()
    {
        using var test = new FakeOrganization();
        var card = await test.RunAsync();
        test.DeletePendingApproval();

        Assert.Equal(1, test.ApprovalDeletes);
        Assert.Equal(1, test.ApprovalAbsenceReads);
        Assert.Equal(6, test.Connections);
        Assert.Equal(test.Connections, test.Disposals);
        Assert.Single(Directory.GetFiles(test.Root, "*.approval-machine-delete-confirmed.json"));
        Assert.Throws<InvalidDataException>(test.DeletePendingApproval);
        Assert.Equal(1, test.ApprovalDeletes);
        using var observation = new BLinePushLiveObservation(new CardTransport(false));
        var delivery = new UncertainCardDelivery(test.Root);
        await Assert.ThrowsAsync<InvalidDataException>(() => test.LoadConfirmedRun().SendCardOnceAsync(
            card, UncertainCardDelivery.Phone, new CardResolver(new Actor(test.Contact, test.Tenant, "GoodShepherd2")),
            delivery, observation, CancellationToken.None));
        Assert.Equal(0, delivery.Calls);
        Assert.Empty(Directory.GetFiles(test.Root, "*.approval-delivery-intent.json"));
    }

    /// <summary>讀回列、版本、決定或手機證據偏離原待審證據時不得刪除。</summary>
    [Theory]
    [InlineData("version")]
    [InlineData("decision")]
    [InlineData("id")]
    [InlineData("delivery-intent")]
    [InlineData("first-decision")]
    public async Task MachinePendingCleanup_RefusesScopeOrPhaseDrift(string fault)
    {
        using var test = new FakeOrganization();
        _ = await test.RunAsync();
        test.DriftPendingApproval(fault);

        Assert.Throws<InvalidDataException>(test.DeletePendingApproval);
        Assert.Equal(0, test.ApprovalDeletes);
        Assert.Equal(test.Connections, test.Disposals);
        Assert.Empty(Directory.GetFiles(test.Root, "*.approval-machine-delete-*.json"));
    }

    /// <summary>晚到決定造成版本衝突，或刪除後查到同事件殘留時，保留意圖且不重送。</summary>
    [Theory]
    [InlineData("approval-cas-conflict")]
    [InlineData("approval-residual")]
    public async Task MachinePendingCleanup_UnconfirmedDeleteIsNotRepeated(string fault)
    {
        using var test = new FakeOrganization(fault);
        _ = await test.RunAsync();

        Assert.Throws<InvalidDataException>(test.DeletePendingApproval);
        Assert.Throws<InvalidDataException>(test.DeletePendingApproval);
        Assert.Equal(1, test.ApprovalDeletes);
        Assert.Equal(test.Connections, test.Disposals);
        Assert.Single(Directory.GetFiles(test.Root, "*.approval-machine-delete-intent.json"));
        Assert.Empty(Directory.GetFiles(test.Root, "*.approval-machine-delete-confirmed.json"));
    }

    /// <summary>讓正式 F9 服務建立，再由新租約按事件讀回並保存兩份證明。</summary>
    [Fact]
    public async Task FixedC001_PersistsIntentBeforeCreateAndConfirmsWithNewLease()
    {
        using var test = new FakeOrganization();
        var returned = await test.RunAsync();

        Assert.Equal(test.ApprovalId, returned.ApprovalId);
        Assert.Equal(1, test.Writes);
        Assert.Equal(1, test.PermissionWrites);
        Assert.Equal(4, test.Connections);
        Assert.Equal(test.Connections, test.Disposals);
        Assert.Equal(4, Directory.GetFiles(test.Root, "*.approval-*.json").Length);
    }

    /// <summary>異組織、非本租戶與錯 Channel 都在建單及寫前清冊之前拒絕。</summary>
    [Theory]
    [InlineData("organization")]
    [InlineData("channel")]
    [InlineData("contact")]
    [InlineData("foreign-role")]
    [InlineData("missing-assignment")]
    [InlineData("existing-permission")]
    public async Task UnconfirmedScope_StopsBeforeWrite(string fault)
    {
        using var test = new FakeOrganization(fault);
        await Assert.ThrowsAsync<InvalidDataException>(test.RunAsync);
        Assert.Equal(0, test.Writes);
        Assert.Equal(0, test.PermissionWrites);
        Assert.Equal(test.Connections, test.Disposals);
        Assert.Empty(Directory.GetFiles(test.Root, "*.approval-*.json"));
    }

    /// <summary>建單可能已提交時，即使找不到原結果也保留清冊，同一回合第二次進入不再寫。</summary>
    [Fact]
    public async Task UnknownSubmit_PreservesIntentAndBlocksSameRunRetry()
    {
        using var test = new FakeOrganization("timeout");
        await Assert.ThrowsAsync<TimeoutException>(test.RunAsync);
        Assert.Equal(3, Directory.GetFiles(test.Root, "*.approval-*.json").Length);
        await Assert.ThrowsAsync<InvalidDataException>(test.RunAsync);
        Assert.Equal(1, test.Writes);
        Assert.Equal(1, test.PermissionWrites);
        Assert.Equal(test.Connections, test.Disposals);
    }

    /// <summary>權限回應不明或讀回指向別的角色時，保全原候選並停止建單與重複授權。</summary>
    [Theory]
    [InlineData("permission-timeout")]
    [InlineData("permission-readback")]
    public async Task UnconfirmedGrant_BlocksApprovalAndPreservesIntent(string fault)
    {
        using var test = new FakeOrganization(fault);
        var failure = await Record.ExceptionAsync(test.RunAsync);
        if (fault == "permission-timeout")
            Assert.IsType<TimeoutException>(failure);
        else
            Assert.IsType<InvalidDataException>(failure);
        Assert.Equal(0, test.Writes);
        Assert.Equal(1, test.PermissionWrites);
        Assert.Single(Directory.GetFiles(test.Root, "*.approval-permission-intent.json"));
        Assert.Empty(Directory.GetFiles(test.Root, "*.approval-permission-confirmed.json"));
        await Assert.ThrowsAsync<InvalidDataException>(test.RunAsync);
        Assert.Equal(1, test.PermissionWrites);
        Assert.Equal(test.Connections, test.Disposals);
    }

    /// <summary>讀回的手機必須解析為原 c001 會友；一旦開始傳輸，未知結果只能保留原批次對帳。</summary>
    [Fact]
    public async Task CardSend_RechecksActorAndKeepsUncertainIntent()
    {
        using var test = new FakeOrganization();
        var card = await test.RunAsync();
        var delivery = new UncertainCardDelivery(test.Root);
        using var observation = new BLinePushLiveObservation(new CardTransport(false));
        var run = test.LoadConfirmedRun();
        var other = new Actor(Guid.NewGuid(), test.Tenant, "GoodShepherd2");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            run.SendCardOnceAsync(card, UncertainCardDelivery.Phone, new CardResolver(other), delivery, observation, CancellationToken.None));
        Assert.Equal(0, delivery.Calls);
        Assert.Empty(Directory.GetFiles(test.Root, "*.approval-delivery-intent.json"));

        var original = new CardResolver(new Actor(test.Contact, test.Tenant, "GoodShepherd2"));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            run.SendCardOnceAsync(card, UncertainCardDelivery.Phone, original, delivery, observation, CancellationToken.None));
        Assert.Equal(1, delivery.Calls);
        Assert.Single(Directory.GetFiles(test.Root, "*.approval-delivery-intent.json"));
        Assert.Empty(Directory.GetFiles(test.Root, "*.approval-delivery-accepted.json"));
        await Assert.ThrowsAnyAsync<IOException>(() =>
            run.SendCardOnceAsync(card, UncertainCardDelivery.Phone, original, delivery, observation, CancellationToken.None));
        Assert.Equal(1, delivery.Calls);
    }

    /// <summary>共用 Gateway 與觀察器都證實接受時才落檔，且僅保存正式批次、紀錄與收據雜湊。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CardSend_RequiresNewHttpReceiptToRecordAcceptance(bool hasRequestId)
    {
        using var test = new FakeOrganization();
        var card = await test.RunAsync();
        var resolver = new CardResolver(new Actor(test.Contact, test.Tenant, "GoodShepherd2"));
        var transport = new CardTransport(hasRequestId);
        using var observation = new BLinePushLiveObservation(transport, "synthetic-card-channel");
        using var client = new HttpClient(observation, disposeHandler: false);
        var store = new CardGatewayStore(test.Tenant);
        var gateway = new LinePushGateway("GoodShepherd2", store, new LinePushClient(client), store, store,
            (error, _) => throw new InvalidOperationException("Unexpected synthetic push failure.", error));
        var run = test.LoadConfirmedRun();

        Task SendAsync() => run.SendCardOnceAsync(card, UncertainCardDelivery.Phone, resolver, gateway, observation, CancellationToken.None);
        if (hasRequestId)
        {
            await SendAsync();
            var path = Assert.Single(Directory.GetFiles(test.Root, "*.approval-delivery-accepted.json"));
            var receipt = File.ReadAllText(path);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(CardTransport.RequestId)));
            Assert.Contains(hash, receipt, StringComparison.Ordinal);
            Assert.Contains(store.Record.ToString("D"), receipt, StringComparison.Ordinal);
            Assert.DoesNotContain(CardTransport.RequestId, receipt, StringComparison.Ordinal);
            Assert.DoesNotContain(UncertainCardDelivery.Phone, receipt, StringComparison.Ordinal);

            var query = run.QueryDelivery();
            Assert.Equal("new_sendrecord", query.EntityName);
            Assert.Equal(2, query.TopCount);
            var filter = Assert.Single(query.Criteria.Conditions);
            Assert.Equal("new_batchkey", filter.AttributeName);
            Assert.Equal(ConditionOperator.Equal, filter.Operator);
            Assert.Equal(store.BatchKey, Assert.Single(filter.Values));
            Assert.False(query.ColumnSet.AllColumns);

            var row = store.Readback();
            var deletion = run.PrepareDeliveryDelete(new EntityCollection([row]));
            Assert.Equal(store.Record, deletion.Target.Id);
            Assert.Equal("2", deletion.Target.RowVersion);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, deletion.ConcurrencyBehavior);
            run.RecordDeliveryReadback(new EntityCollection([row]));
            Assert.Equal("2", run.RequireOriginalDeliveryDelete(new EntityCollection([row])).Target.RowVersion);
            row.RowVersion = "3";
            Assert.Throws<InvalidDataException>(() => run.RequireOriginalDeliveryDelete(new EntityCollection([row])));
            row.RowVersion = "2";
            Assert.Throws<InvalidDataException>(() => run.PrepareDeliveryDelete(new EntityCollection([row, row])));
            row["new_tenant"] = new EntityReference("account", Guid.NewGuid());
            Assert.Throws<InvalidDataException>(() => run.PrepareDeliveryDelete(new EntityCollection([row])));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(SendAsync);
            Assert.Empty(Directory.GetFiles(test.Root, "*.approval-delivery-accepted.json"));
        }
        Assert.Single(Directory.GetFiles(test.Root, "*.approval-delivery-intent.json"));
        Assert.Equal(1, transport.Calls);
    }

    /// <summary>不開啟網路。只驗證正確的 HTTP 入口，再將合成回應所有權交給 Gateway。</summary>
    private sealed class CardTransport(bool hasRequestId) : HttpMessageHandler
    {
        /// <summary>合成 provider 收據，測試持久檔只保存其雜湊。</summary>
        internal const string RequestId = "card-synthetic-receipt";
        /// <summary>只計數本輪傳輸次數，無請求保留。</summary>
        internal int Calls { get; private set; }

        /// <summary>只接受已通過外層 T01 檢查的一次傳輸，缺收據時仍回合成 HTTP 200。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Post, request.Method);
            Calls++;
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (hasRequestId) response.Headers.Add("x-line-request-id", RequestId);
            return Task.FromResult(response);
        }
    }

    /// <summary>每案獨占的合成 F5 依賴，實際 Gateway 驗證名單及唯一批次，沒有網路、資料列或背景資源。</summary>
    private sealed class CardGatewayStore(Guid tenant) : ILineCredentialExecutor, IRecipientMembership, ISendRecordStore
    {
        /// <summary>只給本案例的正式批次主鍵，供接受檔核對。</summary>
        internal Guid Record { get; } = Guid.NewGuid();

        /// <summary>僅供本案模擬發送後的競爭更新。後續精確快照必須對照原證據版本。</summary>
        internal string ReadbackVersion { get; set; } = "2";

        private readonly Dictionary<Guid, SendBatchCompletion> completed = [];

        /// <summary>實際 Gateway 傳給單一測試 store 的正式批次，依原順序保存至測試結束。</summary>
        internal List<SendBatchClaim> Claims { get; } = [];

        /// <summary>重用實際 Gateway 傳給合成 store 的單筆批次，供驗證送卡查詢範圍。</summary>
        internal string BatchKey => Assert.Single(Claims).Identity.BatchKey;

        /// <summary>僅產生 T01 的合成憑證，沒有實機秘密。</summary>
        public bool TryGetCredential(string channelKey, out LineChannelCredential? credential)
        {
            credential = channelKey == "2012804957" ? new("synthetic-card-channel") : null;
            return credential is not null;
        }

        /// <summary>本輪直接委派，呼叫結束後沒有 credential cache 或背景作業。</summary>
        public Task<LinePushResult> ExecuteAsync(string channelKey,
            Func<LineChannelCredential, CancellationToken, Task<LinePushResult>> send, CancellationToken ct)
        {
            Assert.True(TryGetCredential(channelKey, out var credential));
            return send(credential!, ct);
        }

        /// <summary>只提供本案 F12 租戶的權威名稱及測試分類。</summary>
        public Task<TenantPushFacts?> ReadTenantAsync(PushScope scope, CancellationToken ct) =>
            Task.FromResult<TenantPushFacts?>(scope.TenantId == tenant ? new("測試甲教會", null, true) : null);

        /// <summary>要求本案唯一合成聯絡人，避免測試替身遮住異租戶。</summary>
        public Task<bool> AreAllMembersAsync(PushScope scope, IReadOnlyList<string> recipientUserIds, CancellationToken ct) =>
            Task.FromResult(scope.TenantId == tenant && Assert.Single(recipientUserIds) == UncertainCardDelivery.Phone);

        /// <summary>只認定同一測試租戶。</summary>
        public Task<bool> IsTestTenantAsync(Guid tenantId, CancellationToken ct) => Task.FromResult(tenantId == tenant);

        /// <summary>以原身份回傳本次合成正式主鍵及待完成版本。</summary>
        public Task<SendBatchClaim> ClaimBatchAsync(SendBatchIdentity identity, CancellationToken ct)
        {
            var claim = new SendBatchClaim(identity, Claims.Count == 0 ? Record : Guid.NewGuid(), "1", SendClaimDisposition.Acquired);
            Claims.Add(claim);
            return Task.FromResult(claim);
        }

        /// <summary>驗證真 Gateway 以同一正式列完成接受，合成寫入不產生額外資料。</summary>
        public Task CompleteBatchAsync(SendBatchClaim claim, SendBatchCompletion completion, CancellationToken ct)
        {
            Assert.Contains(claim, Claims);
            completed.Add(claim.RecordId, completion);
            return Task.CompletedTask;
        }

        /// <summary>只用正式 Gateway 的已宣告範圍建立合成讀回列，呼叫端可注入隔離或重複錯誤。</summary>
        internal Entity Readback(string? batchKey = null)
        {
            var claim = batchKey is null ? Assert.Single(Claims) : Assert.Single(Claims, x => x.Identity.BatchKey == batchKey);
            var identity = claim.Identity;
            var terminal = completed[claim.RecordId];
            return new Entity("new_sendrecord", claim.RecordId)
            {
                RowVersion = ReadbackVersion,
                ["new_sendrecordid"] = claim.RecordId,
                ["new_tenant"] = new EntityReference("account", identity.TenantId),
                ["new_product"] = identity.Product,
                ["new_channelkey"] = identity.ChannelKey,
                ["new_correlationid"] = identity.CorrelationId,
                ["new_batchkey"] = identity.BatchKey,
                ["new_batchindex"] = identity.BatchIndex,
                ["new_batchcount"] = identity.BatchCount,
                ["new_recipientcount"] = identity.RecipientCount,
                ["new_messagecount"] = identity.MessageCount,
                ["new_category"] = new OptionSetValue((int)identity.Category),
                ["new_result"] = new OptionSetValue((int)terminal.Outcome),
                ["new_attempts"] = terminal.Attempts,
                ["new_errorcode"] = terminal.ErrorCode
            };
        }
    }

    /// <summary>機器預演使用真 Gateway 與合成 SDK，證明正案送出、負案零 HTTP，且兩份正式列均可精確清理。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MachinePush_ProvesAcceptedAndForeignRecipient(bool duplicateReadback)
    {
        using var test = new FakeOrganization(duplicateReadback ? "duplicate-batch" : null);
        var transport = new CardTransport(true);
        using var observation = new BLinePushLiveObservation(transport, "synthetic-card-channel");
        using var client = new HttpClient(observation, disposeHandler: false);
        var store = new CardGatewayStore(test.Tenant);
        test.PushStore = store;
        var gateway = new LinePushGateway("GoodShepherd2", store, new LinePushClient(client), store, store,
            (error, _) => throw new InvalidOperationException("Unexpected synthetic push failure.", error));

        if (duplicateReadback)
        {
            await Assert.ThrowsAsync<InvalidDataException>(Execute);
            Assert.Single(store.Claims);
            Assert.Empty(Directory.GetFiles(test.Root, "*.machine-push-accepted.json"));
        }
        else
        {
            var deletes = await Execute();
            Assert.Equal(2, deletes.Length);
            Assert.Equal(store.Claims.Select(claim => claim.RecordId), deletes.Select(delete => delete.Target.Id));
            Assert.All(deletes, delete => Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, delete.ConcurrencyBehavior));
            Assert.Single(Directory.GetFiles(test.Root, "*.machine-push-accepted.json"));
            Assert.Single(Directory.GetFiles(test.Root, "*.machine-push-rejected.json"));
            await Assert.ThrowsAnyAsync<IOException>(Execute);
        }

        Assert.Equal(1, transport.Calls);
        Assert.Equal(duplicateReadback ? 2 : 3, test.Connections);
        Assert.Equal(test.Connections, test.Disposals);
        var intent = Assert.Single(Directory.GetFiles(test.Root, "*.machine-push-intent.json"));
        Assert.DoesNotContain(UncertainCardDelivery.Phone, File.ReadAllText(intent), StringComparison.Ordinal);
        Task<DeleteRequest[]> Execute() => test.RunMachinePushAsync(gateway, observation);
    }

    /// <summary>身分異常或合成 ID 已在名單時，在清冊和任何 HTTP 或資料寫入之前關閉租約並拒絕。</summary>
    [Theory]
    [InlineData("contact", 1)]
    [InlineData("synthetic-collision", 1)]
    [InlineData("organization", 1)]
    public async Task MachinePush_InvalidRecipientScopeHasNoJournalOrDelivery(string fault, int leases)
    {
        using var test = new FakeOrganization(fault);
        var transport = new CardTransport(false);
        using var observation = new BLinePushLiveObservation(transport);
        var store = new CardGatewayStore(test.Tenant);
        test.PushStore = store;
        var delivery = new UncertainCardDelivery(test.Root);

        await Assert.ThrowsAsync<InvalidDataException>(() => test.RunMachinePushAsync(delivery, observation));

        Assert.Empty(Directory.GetFiles(test.Root, "*.machine-push-*.json"));
        Assert.Equal(0, delivery.Calls);
        Assert.Equal(0, transport.Calls);
        Assert.Equal(leases, test.Connections);
        Assert.Equal(test.Connections, test.Disposals);
    }

    /// <summary>丟棄第一次發送的記憶體候選，再從本輪兩份收據及新的唯讀租約重建清理候選。</summary>
    [Theory]
    [InlineData("complete")]
    [InlineData("missing-rejection")]
    [InlineData("different-run")]
    [InlineData("repeated-property")]
    [InlineData("version-changed")]
    public async Task MachinePush_CleanupPreparationRequiresTwoOriginalReceiptsAndFreshRows(string scenario)
    {
        using var test = new FakeOrganization();
        var store = new CardGatewayStore(test.Tenant);
        test.PushStore = store;
        var transport = new CardTransport(hasRequestId: true);
        using (var observation = new BLinePushLiveObservation(transport, "synthetic-card-channel"))
        using (var client = new HttpClient(observation, disposeHandler: false))
        {
            var gateway = new LinePushGateway("GoodShepherd2", store, new LinePushClient(client), store, store,
                (error, _) => throw new InvalidOperationException("Unexpected synthetic push failure.", error));
            _ = await test.RunMachinePushAsync(gateway, observation);
        }

        var rejection = Assert.Single(Directory.GetFiles(test.Root, "*.machine-push-rejected.json"));
        switch (scenario)
        {
            case "missing-rejection":
                File.Delete(rejection);
                break;
            case "different-run":
                var document = JsonNode.Parse(File.ReadAllText(rejection))!.AsObject();
                document["run"] = Guid.NewGuid();
                File.WriteAllText(rejection, document.ToJsonString());
                break;
            case "repeated-property":
                var body = File.ReadAllText(rejection).TrimEnd();
                File.WriteAllText(rejection, body[..^1] + ",\"httpAttempts\":0}");
                break;
            case "version-changed":
                store.ReadbackVersion = "3";
                break;
        }

        if (scenario == "complete")
        {
            var deletes = test.PrepareMachineCleanup();
            Assert.Equal(store.Claims.Select(claim => claim.RecordId), deletes.Select(delete => delete.Target.Id));
            Assert.All(deletes, delete =>
            {
                Assert.Equal("2", delete.Target.RowVersion);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, delete.ConcurrencyBehavior);
            });
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => test.PrepareMachineCleanup());
        }

        Assert.Equal(scenario is "complete" or "version-changed" ? 4 : 3, test.Connections);
        Assert.Equal(test.Connections, test.Disposals);
        Assert.Equal(1, transport.Calls);
        Assert.Equal(0, test.Writes);
    }

    /// <summary>先用原 Gateway 建兩個終態，再注入交易回應不全或殘留；只有兩筆均由獨立租約驗回才發確認收據。</summary>
    [Theory]
    [InlineData("complete")]
    [InlineData("incomplete-response")]
    [InlineData("replacement-by-batch")]
    public async Task MachinePush_CleanupConfirmsAtomicDeleteOrStopsWithOriginalIntent(string scenario)
    {
        using var test = new FakeOrganization(scenario);
        var transport = new CardTransport(hasRequestId: true);
        var store = new CardGatewayStore(test.Tenant);
        test.PushStore = store;
        using (var observation = new BLinePushLiveObservation(transport, "synthetic-card-channel"))
        using (var client = new HttpClient(observation, disposeHandler: false))
        {
            var gateway = new LinePushGateway("GoodShepherd2", store, new LinePushClient(client), store, store,
                (error, _) => throw new InvalidOperationException("Unexpected synthetic push failure.", error));
            _ = await test.RunMachinePushAsync(gateway, observation);
        }

        if (scenario == "complete")
            test.DeleteMachineRecords();
        else
            Assert.Throws<InvalidDataException>(test.DeleteMachineRecords);

        Assert.Single(Directory.GetFiles(test.Root, "*.machine-push-cleanup-intent.json"));
        Assert.Equal(scenario == "complete" ? 1 : 0,
            Directory.GetFiles(test.Root, "*.machine-push-cleanup-confirmed.json").Length);
        Assert.Equal(scenario == "incomplete-response" ? 0 : scenario == "complete" ? 2 : 1, test.AbsenceReads);
        var leases = test.Connections;
        Assert.Throws<InvalidDataException>(test.DeleteMachineRecords);
        Assert.Equal(leases, test.Connections);
        Assert.Equal(1, test.CleanupTransactions);
        Assert.Equal(test.Connections, test.Disposals);
        Assert.Equal(1, transport.Calls);
    }

    /// <summary>只回傳本案的合成會友身分，檢查解析端確實收到 T01 與固定測試手機。</summary>
    private sealed class CardResolver(Actor actor) : IApprovalActorResolver
    {
        /// <summary>沒有連線或狀態讀寫，離線只驗證發送前對正式解析結果的處理。</summary>
        public Task<Actor?> ResolveAsync(Guid approvalId, string verifiedChannelKey, string sourceLineUserId, CancellationToken ct)
        {
            Assert.NotEqual(Guid.Empty, approvalId);
            Assert.Equal("2012804957", verifiedChannelKey);
            Assert.Equal(UncertainCardDelivery.Phone, sourceLineUserId);
            return Task.FromResult<Actor?>(actor);
        }
    }

    /// <summary>只保留次數與合成證據路徑，模擬 Gateway 已進入但結果未知，沒有實際 HTTP。</summary>
    private sealed class UncertainCardDelivery(string root) : ILinePushGateway
    {
        /// <summary>固定合成收件人，不屬於任何實機 Channel。</summary>
        internal const string Phone = "U" + "00000000000000000000000000000001";
        /// <summary>用來確認不允許同回合重送。</summary>
        internal int Calls { get; private set; }

        /// <summary>只在事前檔存在且包含同一批次鍵時才視為真的進入傳輸邊界。</summary>
        public Task<LinePushGatewayResult> SendAsync(PushScope scope, IReadOnlyList<string> recipientUserIds,
            IReadOnlyList<ISendMessage> messages, MessageCategory category, string correlationId, CancellationToken ct)
        {
            Calls++;
            Assert.Equal("GoodShepherd2", scope.Product);
            Assert.Equal("2012804957", scope.ChannelKey);
            Assert.Equal(Phone, Assert.Single(recipientUserIds));
            Assert.IsType<FlexMessage>(Assert.Single(messages));
            Assert.Equal(MessageCategory.Transactional, category);
            var path = Assert.Single(Directory.GetFiles(root, "*.approval-delivery-intent.json"));
            Assert.Contains(SendBatchKeys.Create(scope.Product, scope.ChannelKey, scope.TenantId, correlationId, 0), File.ReadAllText(path), StringComparison.Ordinal);
            Assert.DoesNotContain(Phone, File.ReadAllText(path), StringComparison.Ordinal);
            throw new TimeoutException("Synthetic uncertain delivery.");
        }
    }

    /// <summary>合成組織與 F12／F9 操作的唯一測試替身，不覆寫其他測試的資料或資源。</summary>
    private sealed class FakeOrganization : IOrganizationConnector, IOrganizationService, IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("speechmessage-m1-approval-create-");
        private readonly Guid run = Guid.NewGuid();
        private readonly Guid org = Guid.NewGuid();
        private readonly Guid user = Guid.NewGuid();
        private readonly Guid tenant = Guid.NewGuid();
        private readonly Guid contact = Guid.NewGuid();
        private readonly Guid adminRole = Guid.NewGuid();
        private readonly Guid memberRole = Guid.NewGuid();
        private readonly Guid adminAssignment = Guid.NewGuid();
        private readonly Guid memberAssignment = Guid.NewGuid();
        private readonly Guid slot = Guid.NewGuid();
        private readonly Guid channel = Guid.NewGuid();
        private readonly string? fault;
        private Entity? approval;
        private Entity? permission;
        private bool approvalDeleted;
        private int approvalDeleteLease;

        /// <summary>用來證明刪除送出後不因回傳不明而重送。</summary>
        internal int ApprovalDeletes { get; private set; }

        /// <summary>只計刪除後用另一租約核對原正式主鍵及事件的次數。</summary>
        internal int ApprovalAbsenceReads { get; private set; }

        /// <summary>只借用本案核定合成組織以及原待審收據。</summary>
        internal void DeletePendingApproval() => LoadConfirmedRun().DeleteMachinePending(
            new OrganizationDefinition("goodshepherd20", "test", "https://goodshepherd20.speechmessage.com.tw", "test"),
            this, CancellationToken.None);

        /// <summary>在原確認後改變目前正式列或階段，模擬另一步先行。</summary>
        internal void DriftPendingApproval(string kind)
        {
            var row = Assert.IsType<Entity>(approval);
            switch (kind)
            {
                case "version": row.RowVersion = "3"; break;
                case "decision": row["new_decidedat"] = DateTime.UtcNow; break;
                case "id": row.Id = Guid.NewGuid(); break;
                case "delivery-intent":
                case "first-decision":
                    File.WriteAllText(Path.Combine(Root, $"{run:N}.approval-{kind}.json"), "{}");
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        /// <summary>當前案例唯一的證據根。</summary>
        internal string Root => directory.FullName;
        /// <summary>本案唯一正式租戶，供卡片解析故障注入使用。</summary>
        internal Guid Tenant => tenant;
        /// <summary>本案寫前預記的正式會友，供卡片解析證據比對。</summary>
        internal Guid Contact => contact;

        /// <summary>從同一證據根載入，不從合成 HTTP 或卡片內容推論寫前範圍。</summary>
        internal M1ShepherdApprovalRun LoadConfirmedRun() => M1ShepherdApprovalRun.Load(Root, run, org, tenant, contact);

        /// <summary>本案例的 Gateway 資料庫替身；唯讀租約用正式批次鍵獨立取回。</summary>
        internal CardGatewayStore? PushStore { get; set; }

        /// <summary>用同一合成 F12 清冊與會員，進入 c001 機器預演。</summary>
        internal Task<DeleteRequest[]> RunMachinePushAsync(ILinePushGateway gateway, BLinePushLiveObservation observation) =>
            M1ShepherdMachinePush.RunAsync(Root, Root, run,
                new OrganizationDefinition("goodshepherd20", "test", "https://goodshepherd20.speechmessage.com.tw", "test"),
                org, UncertainCardDelivery.Phone, this, gateway, observation, CancellationToken.None);

        /// <summary>只從 F12 清冊和持久收據核對本案的候選，重開唯讀租約且不借用發送 owner。</summary>
        internal DeleteRequest[] PrepareMachineCleanup() => M1ShepherdMachinePush.PrepareCleanup(Root, Root, run,
            new OrganizationDefinition("goodshepherd20", "test", "https://goodshepherd20.speechmessage.com.tw", "test"),
            org, this, CancellationToken.None);

        /// <summary>只借本案已確認清冊、兩份發送證據與合成組織執行清理，沒有遠端寫入。</summary>
        internal void DeleteMachineRecords() => M1ShepherdMachinePush.DeleteMachineRecords(Root, Root, run,
            new OrganizationDefinition("goodshepherd20", "test", "https://goodshepherd20.speechmessage.com.tw", "test"),
            org, this, CancellationToken.None);

        /// <summary>只記本案清理交易的發送次數。</summary>
        internal int CleanupTransactions { get; private set; }
        /// <summary>只計交易後新租約的核對查詢。</summary>
        internal int AbsenceReads { get; private set; }
        private int transactionLease;
        private readonly HashSet<Guid> cleaned = [];

        /// <summary>SDK 假資料由正式 F9 服務的 Create 候選取得主鍵。</summary>
        internal Guid ApprovalId => approval?.Id ?? Guid.Empty;
        /// <summary>每個呼叫必須是空閒時的新租約。</summary>
        internal int Connections { get; private set; }
        /// <summary>所有租約均先釋放才能下一步或退出。</summary>
        internal int Disposals { get; private set; }
        /// <summary>用來證明未知結果和錯 scope 零重送。</summary>
        internal int Writes { get; private set; }
        /// <summary>證明只有 c001 的核准功能列能寫入一次。</summary>
        internal int PermissionWrites { get; private set; }

        /// <summary>只用合成正式 F12 欄位建清冊，為故障注入保留固定分類。</summary>
        internal FakeOrganization(string? fault = null)
        {
            this.fault = fault;
            var manifest = TestTenantManifest.Create("goodshepherd20", "GoodShepherd2", "c001",
                [new("account", tenant), new("contact", contact), new("new_slotrequest", Guid.NewGuid()),
                    new("new_role", adminRole), new("new_role", memberRole),
                    new("new_roleassignment", adminAssignment), new("new_roleassignment", memberAssignment)]);
            _ = manifest.Save(Root);
            _ = manifest.RecordCreationOutcome(Root, TestTenantCreationOutcome.Confirmed);
        }

        /// <summary>同一案例只借用本替身及無輸出的測試診斷，完成才釋放。</summary>
        internal async Task<SpeechMessage.Approvals.ApprovalCard> RunAsync()
        {
            await using var diagnostics = new ExceptionDiagnostics(Root, outputOptions: new(false, false));
            return await M1ShepherdApprovalRun.CreateAsync(Root, run,
                new OrganizationDefinition("goodshepherd20", "test", "https://goodshepherd20.speechmessage.com.tw", "test"),
                org, Root, this, diagnostics, CancellationToken.None);
        }

        /// <summary>只有核定組織才接受；若前一租約仍開啟，測試直接失敗。</summary>
        public OrganizationLease Connect(string organization)
        {
            Assert.Equal("goodshepherd20", organization);
            Assert.Equal(Connections, Disposals);
            Connections++;
            return new OrganizationLease(this, () => Disposals++);
        }

        /// <summary>只回傳核定組織身分、發布能力，以及本案明確攔截的兩筆原子清理交易。</summary>
        public OrganizationResponse Execute(OrganizationRequest request) => request switch
        {
            RetrieveCurrentOrganizationRequest => new RetrieveCurrentOrganizationResponse
            {
                Results = { ["Detail"] = new OrganizationDetail { OrganizationId = org, UniqueName = "goodshepherd20" } }
            },
            WhoAmIRequest => new WhoAmIResponse
            {
                Results = { ["OrganizationId"] = fault == "organization" ? Guid.NewGuid() : org, ["UserId"] = user }
            },
            RetrieveEntityRequest { LogicalName: "new_approval", RetrieveAsIfPublished: false } =>
                new RetrieveEntityResponse { Results = { ["EntityMetadata"] = ApprovalMetadata() } },
            DeleteRequest delete => ExecuteApprovalDelete(delete),
            ExecuteTransactionRequest transaction => ExecuteCleanup(transaction),
            _ => throw new NotSupportedException()
        };

        /// <summary>驗 SDK 請求引用原待審版本與寫前意圖，模擬比較更新衝突。</summary>
        private DeleteResponse ExecuteApprovalDelete(DeleteRequest request)
        {
            Assert.Equal(Connections - 1, Disposals);
            Assert.Equal("new_approval", request.Target.LogicalName);
            Assert.Equal(ApprovalId, request.Target.Id);
            Assert.Equal("2", request.Target.RowVersion);
            Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior);
            Assert.Single(Directory.GetFiles(Root, "*.approval-machine-delete-intent.json"));
            approvalDeleteLease = Connections;
            ApprovalDeletes++;
            if (fault == "approval-cas-conflict")
                throw new InvalidDataException("Synthetic late decision caused a CAS conflict.");
            approvalDeleted = true;
            return new DeleteResponse();
        }

        /// <summary>驗兩份同輪正式版本與寫前落檔；合成交易只變更本案兩筆清理狀態，故障時可回不完整應答。</summary>
        private ExecuteTransactionResponse ExecuteCleanup(ExecuteTransactionRequest transaction)
        {
            Assert.Equal(Connections - 1, Disposals);
            transactionLease = Connections;
            CleanupTransactions++;
            Assert.True(transaction.ReturnResponses);
            Assert.Equal(2, transaction.Requests.Count);
            Assert.NotNull(PushStore);
            var ordered = transaction.Requests.Select(request => Assert.IsType<DeleteRequest>(request)).ToArray();
            Assert.Equal(PushStore.Claims.Select(claim => claim.RecordId), ordered.Select(item => item.Target.Id));
            var intent = File.ReadAllText(Assert.Single(Directory.GetFiles(Root, "*.machine-push-cleanup-intent.json")));
            foreach (var item in ordered)
            {
                Assert.Equal("new_sendrecord", item.Target.LogicalName);
                Assert.Equal("2", item.Target.RowVersion);
                Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, item.ConcurrencyBehavior);
                Assert.Contains(item.Target.Id.ToString("D"), intent, StringComparison.Ordinal);
            }
            foreach (var item in ordered) Assert.True(cleaned.Add(item.Target.Id));
            var responses = new OrganizationResponseCollection { new DeleteResponse() };
            if (fault != "incomplete-response") responses.Add(new DeleteResponse());
            return new ExecuteTransactionResponse { Results = { ["Responses"] = responses } };
        }

        /// <summary>對照正式 lookup 鏈；只回傳本例所需的有限集合，黏錯租戶或 Channel 時故意偏離。</summary>
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            Assert.Equal(Connections - 1, Disposals);
            Assert.False(columnSet.AllColumns);
            return (entityName, id) switch
            {
                ("account", var key) when key == tenant => new("account", id)
                {
                    ["accountid"] = id, ["new_tenantcode"] = "c001", ["statecode"] = new OptionSetValue(0),
                    ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
                    ["new_channelslot"] = new EntityReference("new_channelslot", slot)
                },
                ("contact", var key) when key == contact => new("contact", id)
                {
                    ["contactid"] = id, ["statecode"] = new OptionSetValue(0),
                    ["new_lineid"] = UncertainCardDelivery.Phone,
                    ["parentcustomerid"] = new EntityReference("account", fault == "contact" ? Guid.NewGuid() : tenant)
                },
                ("new_role", var key) when key == adminRole || key == memberRole => new("new_role", id)
                {
                    ["new_roleid"] = id, ["statecode"] = new OptionSetValue(0),
                    ["new_code"] = key == adminRole ? "admin" : "member",
                    ["new_isadmin"] = new OptionSetValue(key == adminRole ? 100000001 : 100000000),
                    ["new_tenantid"] = new EntityReference("account", fault == "foreign-role" ? Guid.NewGuid() : tenant)
                },
                ("new_roleassignment", var key) when key == adminAssignment || key == memberAssignment => new("new_roleassignment", id)
                {
                    ["new_roleassignmentid"] = id, ["statecode"] = new OptionSetValue(0),
                    ["new_contactid"] = new EntityReference("contact", fault == "missing-assignment" ? Guid.NewGuid() : contact),
                    ["new_roleid"] = new EntityReference("new_role", key == adminAssignment ? adminRole : memberRole)
                },
                ("new_channelslot", var key) when key == slot => new("new_channelslot", id)
                {
                    ["new_tenant"] = new EntityReference("account", tenant), ["new_channel"] = new EntityReference("new_linechannel", channel)
                },
                ("new_linechannel", var key) when key == channel => new("new_linechannel", id)
                {
                    ["new_product"] = "GoodShepherd2", ["new_channelid"] = fault == "channel" ? "2012804966" : "2012804957"
                },
                _ => throw new NotSupportedException()
            };
        }

        /// <summary>只有正式建立進入目前唯一租約、且寫前檔已存在時才接受，未知結果故意回傳超時。</summary>
        public Guid Create(Entity entity)
        {
            if (entity.LogicalName == "new_rolepermission")
            {
                var intent = Assert.Single(Directory.GetFiles(Root, "*.approval-permission-intent.json"));
                Assert.Contains(entity.Id.ToString(), File.ReadAllText(intent), StringComparison.Ordinal);
                Assert.Equal(adminRole, entity.GetAttributeValue<EntityReference>("new_roleid").Id);
                Assert.Equal("m1_live_approvals", entity.GetAttributeValue<string>("new_feature"));
                Assert.Equal(100000002, entity.GetAttributeValue<OptionSetValue>("new_operation").Value);
                Assert.Equal(100000002, entity.GetAttributeValue<OptionSetValue>("new_scope").Value);
                PermissionWrites++;
                if (fault == "permission-timeout") throw new TimeoutException("Synthetic uncertain permission.");
                permission = entity;
                permission["new_rolepermissionid"] = entity.Id;
                permission["statecode"] = new OptionSetValue(0);
                if (fault == "permission-readback")
                    permission["new_roleid"] = new EntityReference("new_role", memberRole);
                return entity.Id;
            }
            Assert.Equal("new_approval", entity.LogicalName);
            Assert.Equal(run.ToString("N"), entity.GetAttributeValue<string>("new_subjectid"));
            Assert.Equal(tenant, entity.GetAttributeValue<EntityReference>("new_tenantid").Id);
            Assert.Single(Directory.GetFiles(Root, "*.approval-permission-confirmed.json"));
            Assert.Equal(3, Directory.GetFiles(Root, "*.approval-*.json").Length);
            Assert.Equal(2, Disposals);
            Writes++;
            if (fault == "timeout") throw new TimeoutException("Synthetic uncertain create.");
            approval = entity;
            approval["new_approvalid"] = entity.Id;
            approval["statecode"] = new OptionSetValue(0);
            approval.RowVersion = "2";
            return approval.Id;
        }

        /// <summary>區別正式 F9 的單筆確認與 M1 獨立租約的四鍵讀回，後者不要求 hash。</summary>
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            var read = Assert.IsType<QueryExpression>(query);
            if (read.EntityName == "new_rolepermission")
            {
                Assert.Equal(2, read.TopCount);
                var roleScope = Assert.Single(read.Criteria.Conditions, condition => condition.AttributeName == "new_roleid");
                Assert.Equal(ConditionOperator.In, roleScope.Operator);
                Assert.Equal(new[] { adminRole, memberRole }, roleScope.Values.Cast<Guid>());
                Assert.Contains(read.Criteria.Conditions, condition => condition.AttributeName == "new_feature" &&
                    (string)Assert.Single(condition.Values) == "m1_live_approvals");
                if (fault == "existing-permission")
                    return new EntityCollection([new Entity("new_rolepermission", Guid.NewGuid())]);
                if (permission is not null && Connections == 2)
                    Assert.Equal(1, Disposals);
                return permission is null ? new EntityCollection() : new EntityCollection([permission]);
            }
            if (read.EntityName == "contact" && PushStore is not null)
            {
                Assert.Equal(1, read.TopCount);
                Assert.Equal(2, read.Criteria.Conditions.Count);
                Assert.Contains(read.Criteria.Conditions, condition => condition.AttributeName == "parentcustomerid" &&
                    Assert.IsType<Guid>(Assert.Single(condition.Values)) == tenant && condition.Operator == ConditionOperator.Equal);
                Assert.Contains(read.Criteria.Conditions, condition => condition.AttributeName == "new_lineid" &&
                    Assert.IsType<string>(Assert.Single(condition.Values)) == "U00000000000000000000000000000000" &&
                    condition.Operator == ConditionOperator.Equal);
                return fault == "synthetic-collision"
                    ? new EntityCollection([new Entity("contact", Guid.NewGuid())])
                    : new EntityCollection();
            }
            if (read.EntityName == "new_sendrecord" && PushStore is not null)
            {
                Assert.Equal(2, read.TopCount);
                if (read.Criteria.FilterOperator == LogicalOperator.Or)
                {
                    Assert.True(Connections > transactionLease && transactionLease > 0);
                    Assert.Equal(Connections - 1, Disposals);
                    var claim = PushStore.Claims[AbsenceReads++];
                    Assert.Equal(2, read.Criteria.Conditions.Count);
                    Assert.All(read.Criteria.Conditions, condition => Assert.Equal(ConditionOperator.Equal, condition.Operator));
                    Assert.Contains(read.Criteria.Conditions, condition => condition.AttributeName == "new_sendrecordid" &&
                        Assert.IsType<Guid>(Assert.Single(condition.Values)) == claim.RecordId);
                    Assert.Contains(read.Criteria.Conditions, condition => condition.AttributeName == "new_batchkey" &&
                        Assert.IsType<string>(Assert.Single(condition.Values)) == claim.Identity.BatchKey);
                    Assert.Contains(claim.RecordId, cleaned);
                    return fault == "replacement-by-batch"
                        ? new EntityCollection([new Entity("new_sendrecord", Guid.NewGuid())])
                        : new EntityCollection();
                }
                var filter = Assert.Single(read.Criteria.Conditions);
                Assert.Equal("new_batchkey", filter.AttributeName);
                var row = PushStore.Readback(Assert.IsType<string>(Assert.Single(filter.Values)));
                return new EntityCollection(fault == "duplicate-batch" ? [row, row] : [row]);
            }
            Assert.Equal("new_approval", read.EntityName);
            if (read.Criteria.FilterOperator == LogicalOperator.Or)
            {
                Assert.True(approvalDeleted && Connections > approvalDeleteLease);
                Assert.Equal(Connections - 1, Disposals);
                Assert.Equal(2, read.TopCount);
                var key = Assert.Single(read.Criteria.Conditions);
                Assert.Equal("new_approvalid", key.AttributeName);
                Assert.Equal(ConditionOperator.Equal, key.Operator);
                Assert.Equal(ApprovalId, Assert.Single(key.Values));
                var eventFilter = Assert.Single(read.Criteria.Filters);
                Assert.Equal(LogicalOperator.And, eventFilter.FilterOperator);
                Assert.Collection(eventFilter.Conditions,
                    item => RequireFilter(item, "new_tenantid", tenant),
                    item => RequireFilter(item, "new_type", "m1_live"),
                    item => RequireFilter(item, "new_subjectentity", "new_approval"),
                    item => RequireFilter(item, "new_subjectid", run.ToString("N")));
                ApprovalAbsenceReads++;
                return fault == "approval-residual"
                    ? new EntityCollection([new Entity("new_approval", Guid.NewGuid())])
                    : new EntityCollection();
            }
            if (read.Criteria.Conditions.Count == 4)
            {
                Assert.True(Connections >= 4);
                Assert.Equal(Connections - 1, Disposals);
                Assert.DoesNotContain("new_tokenhash", read.ColumnSet.Columns);
            }
            else
            {
                Assert.Equal("new_approvalid", Assert.Single(read.Criteria.Conditions).AttributeName);
            }
            return approval is null ? new EntityCollection() : new EntityCollection([approval]);
        }

        /// <summary>驗清理後查詢仍釘住原正式事件，不接受空值或任意其他條件。</summary>
        private static void RequireFilter(ConditionExpression item, string field, object value)
        {
            Assert.Equal(field, item.AttributeName);
            Assert.Equal(ConditionOperator.Equal, item.Operator);
            Assert.Equal(value, Assert.Single(item.Values));
        }

        /// <summary>建單前所需最小發布能力，完全使用合成中繼資料。</summary>
        private static EntityMetadata ApprovalMetadata()
        {
            var entity = new EntityMetadata { LogicalName = "new_approval", OwnershipType = OwnershipTypes.UserOwned };
            var key = new EntityKeyMetadata { LogicalName = "new_ak_approval_event",
                KeyAttributes = ["new_tenantid", "new_type", "new_subjectentity", "new_subjectid"] };
            entity.GetType().GetProperty("IsOptimisticConcurrencyEnabled")!.SetValue(entity, true);
            key.GetType().GetProperty("EntityKeyIndexStatus")!.SetValue(key, EntityKeyIndexStatus.Active);
            entity.GetType().GetProperty("Keys")!.SetValue(entity, new[] { key });
            return entity;
        }

        /// <summary>本案只允許 Create，其他寫入全部 fail closed。</summary>
        public void Update(Entity entity) => throw new NotSupportedException();
        /// <summary>本案沒有刪除入口。</summary>
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        /// <summary>本案不變更任何關聯。</summary>
        public void Associate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        /// <summary>本案不變更任何關聯。</summary>
        public void Disassociate(string entityName, Guid id, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();

        /// <summary>只清除測試本身擁有的暫存檔及 F12 子目錄，退出時沒有仍存活的租約。</summary>
        public void Dispose()
        {
            foreach (var file in directory.EnumerateFiles()) file.Delete();
            var manifests = new DirectoryInfo(Path.Combine(Root, "test-tenants"));
            foreach (var file in manifests.EnumerateFiles()) file.Delete();
            manifests.Delete();
            directory.Delete();
        }
    }
}
