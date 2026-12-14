/*
 * 檔案整體說明
 * 對帳重播場景另提供 CR-A-021 完整選項及兩個選填稽核欄，原五值仍供既有資料層驗證。
 * CR-A-015 八把鍵依 goodshepherd20 SDK 逐一讀回的原始欄序比對，不排序收到的鍵，也不忽略租戶欄。
 * 依 CR-A-015 清冊模擬換版操作鍵、排程雙鍵與異常租戶鍵，缺鍵、查閱稽核停用或狀態截短須在資料存取前拒絕。
 * 目的與定位：驗證 G4-2 D365 試用生命週期候選在 CR-A-015 結構尚未發布或形狀不符時拒絕所有權威資料列操作。
 * 主要流程：使用嚴格合成 IDataverseConnectionManager、短效 lease、固定測試組織身分及可控 RetrieveEntityResponse，
 * 直接呼叫四個 Core port，確認六項生命週期表與 Channel／MenuSet 兩個 Lookup 目標的 Published metadata、
 * 子端 ManyToOne 與目標端 OneToMany 關聯身份均核對之前，不讀取或寫入任何業務資料列；metadata gate 通過後的業務操作仍刻意 fail closed。
 * 信任邊界與隔離：測試不連線真實 D365、銀行、LINE 或排程，不執行 LiveGS2，也不建立 schema 或業務資料；
 * 每個案例獨佔合成 SDK 與 lease，結束時確認 lease 被確定歸還，沒有跨案例狀態。
 * 故障注入與決定性斷言：缺少實體、主鍵／Owner／Audit／RowVersion、必要欄位、Lookup 目標或 Active key 時，
 * 必須回固定 fail-closed 例外，且 business Retrieve／RetrieveMultiple／Create／Update／ExecuteTransaction 次數皆為零。
 * 另以合成占用列注入回覆遺失、雙鍵衝突及跨租戶讀回，驗證重播不覆寫、不重送；本檔只證明離線守門與資料映射，不代表 CR-A-015 已核准、已發布、已讀回或具備真實同交易能力。
 */
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>確認未發布的 G4-2 中繼資料在任何業務資料列 I/O 前封閉四個 Core port。</summary>
public sealed partial class D365TrialLifecycleStoreTests
{
    private static readonly (string Child, string Attribute, string Parent)[] LookupRequirements =
    [
        ("new_gs2trialclaim", "new_tenantid", "account"),
        ("new_gs2trialclaim", "new_trialid", "account"),
        ("new_gs2cleanupresource", "new_tenantid", "account"),
        ("new_gs2cleanupresource", "new_trialid", "account"),
        ("new_gs2menuswap", "new_tenantid", "account"),
        ("new_gs2menuswap", "new_trialid", "account"),
        ("new_gs2menuswap", "new_originalchannelid", "new_linechannel"),
        ("new_gs2menuswap", "new_targetchannelid", "new_linechannel"),
        ("new_gs2menuswap", "new_originalmenusetid", "new_menuset"),
        ("new_gs2menuswap", "new_targetmenusetid", "new_menuset"),
        ("new_gs2trialjob", "new_tenantid", "account"),
        ("new_gs2trialjob", "new_trialid", "account"),
        ("new_gs2lifecycleincident", "new_tenantid", "account"),
        ("new_gs2lifecycleincident", "new_trialid", "account")
    ];

    /// <summary>合成首次建立、傳輸逾時或衝突讀回。重入只可返回原主鍵，範圍與狀態漂移不得重設原列或再送；每次租約均須歸還。</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("timeout")]
    [InlineData("tenant")]
    [InlineData("generation")]
    [InlineData("action")]
    [InlineData("id")]
    [InlineData("duplicate")]
    [InlineData("operation")]
    [InlineData("status")]
    [InlineData("lease")]
    public void PersistClaimRow_ReplaysOnlyExactIdentity(string fault)
    {
        var scenario = new Scenario(string.Empty);
        var rows = new EntityCollection();
        scenario.Sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase raw) =>
        {
            var query = Assert.IsType<QueryExpression>(raw);
            Assert.Equal("new_gs2trialclaim", query.EntityName);
            Assert.Equal(2, query.TopCount);
            Assert.Equal(Scope.TenantId, Assert.Single(Assert.Single(query.Criteria.Conditions).Values));
            Assert.Equal(LogicalOperator.Or, Assert.Single(query.Criteria.Filters).FilterOperator);
            return rows;
        });
        scenario.Sdk.Setup(s => s.Create(It.IsAny<Entity>())).Returns((Entity row) =>
        {
            Assert.Equal("0000000000000000001", row["new_fence"]);
            Assert.Equal("0000000000000000042", row["new_generation"]);
            Assert.Equal(100000000, ((OptionSetValue)row["new_action"]).Value);
            Assert.Equal(100000000, ((OptionSetValue)row["new_claimstatus"]).Value);
            Assert.Equal(MaintenanceClaim.OperationId.ToString("D"), row["new_operationid"]);
            var response = new Entity(row.LogicalName, row.Id);
            foreach (var item in row.Attributes) response[item.Key] = item.Value;
            rows.Entities.Add(response);
            switch (fault)
            {
                case "timeout": throw new TimeoutException();
                case "tenant": response["new_tenantid"] = new EntityReference("account", Guid.NewGuid()); break;
                case "generation": response["new_generation"] = "0000000000000000002"; break;
                case "action": response["new_action"] = new OptionSetValue(100000001); break;
                case "id": response.Id = Guid.NewGuid(); break;
                case "duplicate": rows.Entities.Add(response); break;
                case "operation": response["new_operationid"] = Guid.NewGuid().ToString("D"); break;
                case "status": response["new_claimstatus"] = new OptionSetValue(100000002); break;
                case "lease": response.Attributes.Remove("new_leaseexpireson"); break;
            }
            return row.Id;
        });

        (Guid ClaimId, bool Created) Persist() => scenario.Store.PersistClaimRow(Scope, Scope.TenantId, 42,
            MaintenanceClaim.ClaimId, MaintenanceClaim.OperationId, TrialMaintenanceAction.Capture,
            DateTimeOffset.UnixEpoch, CancellationToken.None);
        if (fault == "timeout") Assert.Throws<TimeoutException>(() => Persist());
        else if (fault == "none") Assert.Equal((MaintenanceClaim.ClaimId, true), Persist());
        else Assert.Throws<D365TrialLifecycleContractException>(() => Persist());
        if (fault is "timeout" or "none") Assert.Equal((MaintenanceClaim.ClaimId, false), Persist());
        else Assert.Throws<D365TrialLifecycleContractException>(() => Persist());
        scenario.Sdk.Verify(s => s.Create(It.IsAny<Entity>()), Times.Once);
        Assert.Equal(2, scenario.LeaseDisposals);
    }

    /// <summary>
    /// 兩個獨立租約以不同命令競爭同一世代。合成資料庫用原子比較模擬 Active key，
    /// 允許敗方先讀到贏家或建立時撞鍵；只有一筆能發布，雙方租約均須排空。
    /// </summary>
    [Fact]
    public async Task PersistClaimRow_ConcurrentOppositeActionsHaveOneWinner()
    {
        var first = new Scenario(string.Empty);
        var second = new Scenario(string.Empty);
        Entity? winner = null;
        var collision = new InvalidOperationException("Synthetic duplicate key.");
        foreach (var scenario in new[] { first, second })
        {
            scenario.Sdk.Setup(s => s.RetrieveMultiple(It.IsAny<QueryBase>())).Returns(() =>
            {
                var result = new EntityCollection();
                if (Volatile.Read(ref winner) is { } row) result.Entities.Add(row);
                return result;
            });
            scenario.Sdk.Setup(s => s.Create(It.IsAny<Entity>())).Returns((Entity row) =>
            {
                if (Interlocked.CompareExchange(ref winner, row, null) is not null) throw collision;
                return row.Id;
            });
        }

        Guid? Attempt(Scenario scenario, TrialMaintenanceAction action)
        {
            try
            {
                var result = scenario.Store.PersistClaimRow(Scope, Scope.TenantId, 42, Guid.NewGuid(),
                    Guid.NewGuid(), action, DateTimeOffset.UnixEpoch, CancellationToken.None);
                Assert.True(result.Created);
                return result.ClaimId;
            }
            catch (D365TrialLifecycleContractException) { return null; }
            catch (InvalidOperationException ex) when (ReferenceEquals(ex, collision)) { return null; }
        }

        var outcomes = await Task.WhenAll(Task.Run(() => Attempt(first, TrialMaintenanceAction.Capture)),
            Task.Run(() => Attempt(second, TrialMaintenanceAction.Cancel)));
        Assert.NotNull(winner);
        Assert.Equal(winner.Id, Assert.Single(outcomes, value => value.HasValue));
        Assert.Equal(1, first.LeaseDisposals);
        Assert.Equal(1, second.LeaseDisposals);
    }

    /// <summary>拒絕將外組織或外教會當作試用案件；錯誤範圍不應取得連線。</summary>
    [Fact]
    public void PersistClaimRow_InvalidScopeDoesNotBorrow()
    {
        var scenario = new Scenario(string.Empty);
        foreach (var scope in new[] { Scope, Scope with { OrganizationId = Guid.NewGuid() } })
        {
            Assert.Throws<D365TrialLifecycleContractException>(() => scenario.Store.PersistClaimRow(scope,
                scope == Scope ? TrialId : Scope.TenantId, 1, MaintenanceClaim.ClaimId,
                MaintenanceClaim.OperationId, TrialMaintenanceAction.Capture, DateTimeOffset.UnixEpoch,
                CancellationToken.None));
        }
        scenario.Manager.Verify(m => m.Acquire(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>十二個方法都要核對六表與兩個查閱目標。未開放的方法及試用主鍵不符的異常紀錄都應在業務查詢前拒絕。</summary>
    [Fact]
    public async Task EveryAuthorityMethod_ValidatesAllPublishedMetadataThenFailsClosed()
    {
        foreach (var invoke in AuthorityCalls)
        {
            var scenario = new Scenario(string.Empty);

            await Assert.ThrowsAsync<D365TrialLifecycleContractException>(() => invoke(scenario)(CancellationToken.None));

            Assert.Equal(8, scenario.PublishedMetadataReads);
            Assert.Equal(0, scenario.BusinessRowReads);
            Assert.Equal(0, scenario.BusinessRowWrites);
            Assert.Equal(1, scenario.LeaseDisposals);
        }
    }

    /// <summary>呼叫端預先取消時不應借用 SDK lease、讀 metadata 或產生業務列副作用。</summary>
    [Fact]
    public async Task EveryAuthorityMethod_PreCanceled_DoesNotAcquireLease()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        foreach (var invoke in AuthorityCalls)
        {
            var scenario = new Scenario(string.Empty);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => invoke(scenario)(cancellation.Token));

            Assert.Equal(0, scenario.PublishedMetadataReads);
            Assert.Equal(0, scenario.BusinessRowReads);
            Assert.Equal(0, scenario.BusinessRowWrites);
            Assert.Equal(0, scenario.LeaseDisposals);
        }
    }

    /// <summary>CR-A-015 候選須以世代區分 claim，並核對所有 Lookup 的雙端 Published 關聯身份。</summary>
    [Fact]
    public void PublishedContract_AcceptsGenerationScopedAndEntityQualifiedKeys()
    {
        var scenario = new Scenario(string.Empty);

        scenario.ValidatePublishedContract();

        Assert.Equal(8, scenario.PublishedMetadataReads);
        Assert.Equal(0, scenario.BusinessRowReads);
        Assert.Equal(0, scenario.BusinessRowWrites);
    }

    private static readonly Func<Scenario, Func<CancellationToken, Task>>[] AuthorityCalls =
    [
        scenario => cancellationToken => scenario.Store.ClaimAsync(Scope, TrialMaintenanceAction.Capture, null,
            DateTimeOffset.UnixEpoch, cancellationToken),
        scenario => cancellationToken => scenario.Store.ReadPendingClaimAsync(Scope, TrialId, cancellationToken),
        scenario => cancellationToken => scenario.Store.RecordAsync(MaintenanceClaim!, TrialLifecycleOutcome.Unknown,
            null, null, cancellationToken),
        scenario => cancellationToken => scenario.Store.ReadAsync(Scope, ActorId, cancellationToken),
        scenario => cancellationToken => scenario.Store.TryRestoreAsync(Snapshot!, ActorId, DateTimeOffset.UnixEpoch,
            cancellationToken),
        scenario => cancellationToken => scenario.Store.ClaimCleanupAsync(Scope, TrialId, DateTimeOffset.UnixEpoch,
            cancellationToken),
        scenario => cancellationToken => scenario.Store.ProcessResourceAsync(CleanupPlan!, CleanupResource, cancellationToken),
        scenario => cancellationToken => scenario.Store.RecordCleanupFailureAsync(CleanupPlan!, Anomaly!, cancellationToken),
        scenario => cancellationToken => scenario.Store.PrepareDestinationAsync(Scope, TrialId, cancellationToken),
        scenario => cancellationToken => scenario.Store.LinkAndVerifyAsync(MenuSwapPlan!, cancellationToken),
        scenario => cancellationToken => scenario.Store.RetireOriginalAsync(MenuSwapPlan!, cancellationToken),
        scenario => cancellationToken => scenario.Store.RecordSwapFailureAsync(MenuSwapPlan!, Anomaly!, cancellationToken)
    ];

    private static readonly LifecycleScope Scope = new(D365TenantApplicationAccountLookup.TestOrganizationId,
        Guid.NewGuid());
    private static readonly Guid TrialId = Guid.NewGuid();
    private static readonly Guid ActorId = Guid.NewGuid();
    private static readonly TrialLifecycleSnapshot Snapshot = new(Scope, TrialId, Guid.NewGuid(), Guid.NewGuid(),
        "SYNTHETIC-ORDER", 1m, "TWD", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(30),
        "1", TrialLifecycleState.Retained) { Generation = 1 };
    private static readonly TrialMaintenanceClaim MaintenanceClaim = new(Snapshot, Guid.NewGuid(),
        TrialMaintenanceAction.Cancel) { Generation = 1, OperationId = Guid.NewGuid(), Fence = 1,
            LeaseExpiresAtUtc = DateTimeOffset.UnixEpoch.AddMinutes(1) };
    private static readonly TenantCleanupPlan CleanupPlan = new(Snapshot, Guid.NewGuid(),
        [new CleanupResource(Scope, TrialId, Snapshot.ChannelId, Snapshot.SlotId, CleanupResourceKind.UnlinkMenu,
            Guid.NewGuid()) { EntityLogicalName = "new_menuset" }])
        { Generation = 1, OperationId = Guid.NewGuid(), Fence = 1, LeaseExpiresAtUtc = DateTimeOffset.UnixEpoch.AddMinutes(1) };
    private static readonly CleanupResource CleanupResource = CleanupPlan.Resources[0];
    private static readonly TrialMenuSwapPlan MenuSwapPlan = new(Scope, TrialId, Snapshot.SlotId, Snapshot.ChannelId,
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())
        { Generation = 1, OperationId = Guid.NewGuid(), Fence = 1, LeaseExpiresAtUtc = DateTimeOffset.UnixEpoch.AddMinutes(1) };
    private static readonly LifecycleAnomaly Anomaly = new(Scope, TrialId, LifecycleAnomalyKind.CleanupFailed);

    /// <summary>測試逐個移除或扭曲 CR-A-015 的必要 Published metadata，並斷言業務資料列操作為零。</summary>
    [Theory]
    [InlineData("account", 1)]
    [InlineData("new_gs2trialclaim", 2)]
    [InlineData("new_gs2cleanupresource", 3)]
    [InlineData("new_gs2menuswap", 4)]
    [InlineData("new_gs2trialjob", 5)]
    [InlineData("new_gs2lifecycleincident", 6)]
    [InlineData("new_linechannel", 7)]
    [InlineData("new_menuset", 8)]
    public async Task MissingPublishedEntity_RejectsBeforeBusinessRows(string missingEntity, int expectedMetadataReads)
    {
        var scenario = new Scenario(missingEntity);
        var exception = await Assert.ThrowsAsync<D365TrialLifecycleContractException>(() =>
            scenario.Store.ReadAsync(new LifecycleScope(D365TenantApplicationAccountLookup.TestOrganizationId, Guid.NewGuid()),
                Guid.NewGuid(), CancellationToken.None));

        Assert.Contains("G4-2", exception.Message, StringComparison.Ordinal);
        Assert.Equal(expectedMetadataReads, scenario.PublishedMetadataReads);
        Assert.Equal(0, scenario.BusinessRowReads);
        Assert.Equal(0, scenario.BusinessRowWrites);
        Assert.Equal(1, scenario.LeaseDisposals);
    }

    /// <summary>Published metadata 的識別、Owner、Audit、並行、欄型或 Active key 不符時都不得讀寫業務列。</summary>
    [Theory]
    [InlineData("swap-operation-missing")]
    [InlineData("target-unaudited")]
    [InlineData("incident-no-tenant")]
    [InlineData("job-key-missing")]
    [InlineData("incident-short-status")]
    [InlineData("primary-id")]
    [InlineData("ownership")]
    [InlineData("audit")]
    [InlineData("concurrency")]
    [InlineData("generation-type")]
    [InlineData("claim-generation-type")]
    [InlineData("tenant-lookup-target")]
    [InlineData("missing-key-field")]
    [InlineData("key-pending")]
    [InlineData("key-order")]
    [InlineData("support-primary-id")]
    [InlineData("support-primary-name")]
    [InlineData("support-ownership")]
    [InlineData("support-audit")]
    [InlineData("support-concurrency")]
    [InlineData("support-key-order")]
    [InlineData("support-key-pending")]
    [InlineData("support-key-name")]
    [InlineData("support-jobkind-type")]
    [InlineData("support-generation-type")]
    [InlineData("support-incidentkey-type")]
    [InlineData("support-missing-key-field")]
    [InlineData("support-lookup-target")]
    [InlineData("support-not-required")]
    [InlineData("support-dueon-type")]
    [InlineData("support-dueon-behavior")]
    [InlineData("support-choice-values")]
    [InlineData("support-jobkey-length")]
    [InlineData("support-operationid-length")]
    [InlineData("claim-scope-key-without-generation")]
    [InlineData("claim-operation-key-missing")]
    [InlineData("cleanup-key-without-entity")]
    [InlineData("menu-channel-target")]
    [InlineData("menu-menuset-target")]
    [InlineData("relationship-child-missing")]
    [InlineData("relationship-parent-missing")]
    [InlineData("relationship-id-mismatch")]
    [InlineData("relationship-schema-mismatch")]
    [InlineData("relationship-referenced-attribute-mismatch")]
    [InlineData("relationship-referenced-entity-mismatch")]
    [InlineData("relationship-referencing-attribute-mismatch")]
    [InlineData("relationship-child-duplicate")]
    [InlineData("relationship-parent-duplicate")]
    [InlineData("channel-primary-id")]
    [InlineData("menuset-primary-id")]
    public async Task MismatchedPublishedMetadata_RejectsBeforeBusinessRows(string metadataFault)
    {
        var scenario = new Scenario(string.Empty, metadataFault);

        Assert.Throws<D365TrialLifecycleContractException>(() => scenario.ValidatePublishedContract());
        await Assert.ThrowsAsync<D365TrialLifecycleContractException>(() => scenario.Store.ReadAsync(
            new LifecycleScope(D365TenantApplicationAccountLookup.TestOrganizationId, Guid.NewGuid()),
            Guid.NewGuid(), CancellationToken.None));

        Assert.Equal(0, scenario.BusinessRowReads);
        Assert.Equal(0, scenario.BusinessRowWrites);
        Assert.Equal(1, scenario.LeaseDisposals);
    }

    /// <summary>寫入型原單 claim 在缺少 account 世代 metadata 時拒絕，且不呼叫任何業務列寫入 API。</summary>
    [Fact]
    public async Task Claim_MissingAccountGeneration_RejectsBeforeBusinessWrites()
    {
        var scenario = new Scenario("account");
        var scope = new LifecycleScope(D365TenantApplicationAccountLookup.TestOrganizationId, Guid.NewGuid());

        await Assert.ThrowsAsync<D365TrialLifecycleContractException>(() => scenario.Store.ClaimAsync(scope,
            TrialMaintenanceAction.Capture, null, DateTimeOffset.UtcNow, CancellationToken.None));

        Assert.Equal(0, scenario.BusinessRowReads);
        Assert.Equal(0, scenario.BusinessRowWrites);
        Assert.Equal(1, scenario.LeaseDisposals);
    }

    /// <summary>合成唯一 lease，只允許 WhoAmI 與 metadata request，並計數所有業務資料列 API。</summary>
    private sealed class Scenario
    {
        private readonly Mock<IClientLease> lease = new(MockBehavior.Strict);
        private readonly string missingEntity;
        private readonly string? metadataFault;
        private readonly Dictionary<string, Guid> relationshipIds = new(StringComparer.Ordinal);

        /// <summary>建立與 goodshepherd20 固定主鍵相符的合成租約，不存取外部系統。</summary>
        internal Scenario(string missingEntity, string? metadataFault = null)
        {
            this.missingEntity = missingEntity;
            this.metadataFault = metadataFault;
            Sdk.Setup(service => service.Execute(It.IsAny<OrganizationRequest>()))
                .Returns((OrganizationRequest request) => Execute(request));
            Sdk.Setup(service => service.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Callback(() => BusinessRowReads++).Throws(new InvalidOperationException("Unexpected business row read."));
            Sdk.Setup(service => service.RetrieveMultiple(It.IsAny<QueryBase>()))
                .Callback(() => BusinessRowReads++).Throws(new InvalidOperationException("Unexpected business query."));
            Sdk.Setup(service => service.Create(It.IsAny<Entity>()))
                .Callback(() => BusinessRowWrites++).Throws(new InvalidOperationException("Unexpected business create."));
            Sdk.Setup(service => service.Update(It.IsAny<Entity>()))
                .Callback(() => BusinessRowWrites++).Throws(new InvalidOperationException("Unexpected business update."));
            Sdk.Setup(service => service.Delete(It.IsAny<string>(), It.IsAny<Guid>()))
                .Callback(() => BusinessRowWrites++).Throws(new InvalidOperationException("Unexpected business delete."));
            lease.SetupGet(item => item.Service).Returns(Sdk.Object);
            lease.Setup(item => item.MarkFaulted());
            lease.Setup(item => item.Dispose()).Callback(() => LeaseDisposals++);
            Manager.Setup(item => item.Acquire(It.IsAny<CancellationToken>())).Returns(lease.Object);
            Store = new D365TrialLifecycleStore(Manager.Object, new SchedulingOptions("GoodShepherd2",
                D365TenantApplicationAccountLookup.TestOrganizationId,
                "Server=localhost;Database=G4CandidateTests;Encrypt=True;TrustServerCertificate=False"));
        }

        /// <summary>嚴格檢查服務；任何業務列存取均記錄，供 gate 前置斷言使用。</summary>
        internal Mock<IOrganizationService> Sdk { get; } = new(MockBehavior.Strict);
        /// <summary>提供本案例唯一借用的 SDK 租約。</summary>
        internal Mock<IDataverseConnectionManager> Manager { get; } = new(MockBehavior.Strict);
        /// <summary>直接測試本次建立的候選 D365 adapter。</summary>
        internal D365TrialLifecycleStore Store { get; }
        /// <summary>已 Dispose 的 lease 數，檢查單一 owner 的確定性清理。</summary>
        internal int LeaseDisposals { get; private set; }
        /// <summary>已讀取的非 AsIfPublished entity metadata 數，含六張生命週期表及兩個 Lookup 目標。</summary>
        internal int PublishedMetadataReads { get; private set; }
        /// <summary>在任何 metadata gate 通過前不得發生的業務 Retrieve 數。</summary>
        internal int BusinessRowReads { get; private set; }
        /// <summary>在任何 metadata gate 通過前不得發生的業務寫入數。</summary>
        internal int BusinessRowWrites { get; private set; }

        /// <summary>直接驗證完整 metadata gate，避免 authority 方法最後固定拒絕掩蓋候選結構未被檢查的情況。</summary>
        internal void ValidatePublishedContract() => D365TrialLifecycleStore.RequirePublishedContract(Sdk.Object);

        /// <summary>回傳本案例指定的缺失 metadata，並記錄其他業務列讀寫以確保 fail closed 次序。</summary>
        private OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["OrganizationId"] = D365TenantApplicationAccountLookup.TestOrganizationId,
                    ["UserId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid() } };
            if (request is RetrieveCurrentOrganizationRequest)
                return new RetrieveCurrentOrganizationResponse
                {
                    Results = { ["Detail"] = new OrganizationDetail
                    {
                        UniqueName = "goodshepherd20",
                        OrganizationId = D365TenantApplicationAccountLookup.TestOrganizationId
                    } }
                };
            if (request is RetrieveEntityRequest metadataRequest)
            {
                if (!metadataRequest.RetrieveAsIfPublished)
                    PublishedMetadataReads++;
                if (metadataRequest.RetrieveAsIfPublished || metadataRequest.LogicalName == missingEntity)
                    return new RetrieveEntityResponse();
                return PublishedShape(metadataRequest.LogicalName, metadataFault);
            }

            BusinessRowWrites++;
            throw new InvalidOperationException("Unexpected synthetic business write.");
        }

        /// <summary>建立八個合成 Published metadata 形狀及一致的雙端關聯，故障向量可在任一端製造漂移。</summary>
        private RetrieveEntityResponse PublishedShape(string logicalName, string? metadataFault)
        {
            bool faulty(string value) => metadataFault == value;
            bool account = logicalName == "account";
            var metadata = new EntityMetadata
            {
                LogicalName = logicalName,
                OwnershipType = faulty("ownership") ||
                    logicalName is "new_gs2trialjob" or "new_gs2lifecycleincident" && faulty("support-ownership")
                        ? OwnershipTypes.OrganizationOwned : OwnershipTypes.UserOwned,
                IsAuditEnabled = new BooleanManagedProperty(!faulty("audit") &&
                    !(logicalName is "new_gs2trialjob" or "new_gs2lifecycleincident" && faulty("support-audit")))
            };
            bool supportEntity = logicalName is "new_gs2trialjob" or "new_gs2lifecycleincident";
            SetMetadata(metadata, nameof(EntityMetadata.PrimaryIdAttribute), faulty("primary-id") || supportEntity && faulty("support-primary-id") ||
                logicalName == "new_linechannel" && faulty("channel-primary-id") ||
                logicalName == "new_menuset" && faulty("menuset-primary-id")
                    ? "wrongid" : account ? "accountid" : logicalName + "id");
            SetMetadata(metadata, nameof(EntityMetadata.PrimaryNameAttribute),
                supportEntity && faulty("support-primary-name") ? string.Empty : account ? "name" : "new_name");
            SetMetadata(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled),
                !faulty("concurrency") && !(supportEntity && faulty("support-concurrency")));
            if (account)
                SetMetadata(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
                {
                    new StringAttributeMetadata { LogicalName = "name" },
                    faulty("generation-type")
                        ? new IntegerAttributeMetadata { LogicalName = "new_trialgeneration" }
                        : SupportRequired(new StringAttributeMetadata { LogicalName = "new_trialgeneration", MaxLength = 19 }, optional: true)
                });
            else if (supportEntity)
            {
                string[] supportKeyFields = logicalName == "new_gs2trialjob"
                    ? ["new_generation", "new_jobkind", "new_tenantid", "new_trialid"]
                    : faulty("incident-no-tenant") ? ["new_incidentkey"] : ["new_incidentkey", "new_tenantid"];
                if (faulty("support-key-order") && logicalName == "new_gs2trialjob")
                    Array.Reverse(supportKeyFields);
                var supportKey = new EntityKeyMetadata
                {
                    LogicalName = faulty("support-key-name") ? logicalName + "_wrongkey" :
                        logicalName == "new_gs2trialjob"
                            ? "new_ak_gs2trialjob_scope" : "new_ak_gs2lifecycleincident_key",
                    KeyAttributes = supportKeyFields
                };
                typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
                    .SetValue(supportKey, faulty("support-key-pending")
                        ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active);
                var supportKeys = new List<EntityKeyMetadata> { supportKey };
                if (logicalName == "new_gs2trialjob" && !faulty("job-key-missing"))
                {
                    var jobKey = new EntityKeyMetadata
                    {
                        LogicalName = "new_ak_gs2trialjob_jobkey",
                        KeyAttributes = ["new_jobkey", "new_tenantid"]
                    };
                    typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
                        .SetValue(jobKey, EntityKeyIndexStatus.Active);
                    supportKeys.Add(jobKey);
                }
                SetMetadata(metadata, nameof(EntityMetadata.Keys), supportKeys.ToArray());
                var supportAttributes = new List<AttributeMetadata>();
                if (logicalName == "new_gs2trialjob")
                {
                    supportAttributes.Add(SupportRequired(new LookupAttributeMetadata
                    {
                        LogicalName = "new_tenantid",
                        Targets = faulty("support-lookup-target") ? ["contact"] : ["account"]
                    }, faulty("support-not-required")));
                    supportAttributes.Add(SupportRequired(new LookupAttributeMetadata { LogicalName = "new_trialid", Targets = ["account"] }));
                    supportAttributes.Add(faulty("support-generation-type")
                        ? new IntegerAttributeMetadata { LogicalName = "new_generation" }
                        : SupportString("new_generation", 19));
                    supportAttributes.Add(SupportString("new_jobkey", faulty("support-jobkey-length") ? 99 : 100));
                    if (faulty("reconcile-ready"))
                    {
                        supportAttributes.Add(SupportChoice("new_jobkind", Enumerable.Range(100000000, 10).ToArray()));
                        supportAttributes.Add(SupportRequired(new StringAttributeMetadata
                        {
                            LogicalName = "new_fence", MaxLength = 19, IsAuditEnabled = new BooleanManagedProperty(true)
                        }, optional: true));
                        supportAttributes.Add(SupportRequired(new DateTimeAttributeMetadata
                        {
                            LogicalName = "new_leaseexpireson", DateTimeBehavior = DateTimeBehavior.UserLocal,
                            Format = DateTimeFormat.DateAndTime, IsAuditEnabled = new BooleanManagedProperty(true)
                        }, optional: true));
                    }
                    else
                    {
                        supportAttributes.Add(faulty("support-jobkind-type")
                            ? new StringAttributeMetadata { LogicalName = "new_jobkind" }
                            : SupportChoice("new_jobkind", faulty("support-choice-values")
                                ? [100000000, 100000001, 100000004] : [100000000, 100000001, 100000002, 100000003, 100000004]));
                    }
                    supportAttributes.Add(faulty("support-dueon-type")
                        ? new StringAttributeMetadata { LogicalName = "new_dueon" }
                        : SupportDateTime("new_dueon", faulty("support-dueon-behavior")
                            ? DateTimeBehavior.TimeZoneIndependent : DateTimeBehavior.UserLocal));
                    supportAttributes.Add(SupportString("new_operationid", faulty("support-operationid-length") ? 35 : 36));
                    supportAttributes.Add(SupportChoice("new_jobstatus", [100000000, 100000001, 100000002, 100000003, 100000004]));
                }
                else
                {
                    supportAttributes.Add(SupportRequired(new LookupAttributeMetadata
                    {
                        LogicalName = "new_tenantid",
                        Targets = faulty("support-lookup-target") ? ["contact"] : ["account"]
                    }, faulty("support-not-required")));
                    supportAttributes.Add(SupportRequired(new LookupAttributeMetadata { LogicalName = "new_trialid", Targets = ["account"] }));
                    supportAttributes.Add(faulty("support-generation-type")
                        ? new IntegerAttributeMetadata { LogicalName = "new_generation" }
                        : SupportString("new_generation", 19));
                    supportAttributes.Add(SupportString("new_operationid", 36));
                    supportAttributes.Add(faulty("support-incidentkey-type")
                        ? new BigIntAttributeMetadata { LogicalName = "new_incidentkey" }
                        : SupportString("new_incidentkey", 128));
                    supportAttributes.Add(SupportChoice("new_incidentkind", [100000000, 100000001, 100000002, 100000003, 100000004]));
                    supportAttributes.Add(SupportString("new_resourcekey", 160));
                    supportAttributes.Add(SupportString("new_incidentstatus", faulty("incident-short-status") ? 399 : 400));
                    supportAttributes.Add(SupportChoice("new_notificationintent", [100000000, 100000001, 100000002]));
                    supportAttributes.Add(SupportDateTime("new_createdonutc", DateTimeBehavior.UserLocal));
                }
                supportAttributes.Add(SupportString("new_name", 100));
                if (faulty("support-missing-key-field"))
                    supportAttributes.RemoveAll(attribute => attribute.LogicalName == supportKeyFields[0]);
                SetMetadata(metadata, nameof(EntityMetadata.Attributes), supportAttributes.ToArray());
            }
            else
            {
                string[][] keyFields = logicalName switch
                {
                    "new_gs2trialclaim" =>
                    [
                        ["new_generation", "new_tenantid", "new_trialid"],
                        ["new_operationid", "new_tenantid"]
                    ],
                    "new_gs2cleanupresource" =>
                    [
                        ["new_entitylogicalname", "new_generation", "new_resourceid", "new_resourcekind", "new_tenantid", "new_trialid"]
                    ],
                    _ => [["new_generation", "new_tenantid", "new_trialid"], ["new_operationid", "new_tenantid"]]
                };
                if (faulty("key-order")) Array.Reverse(keyFields[0]);
                var keys = new List<EntityKeyMetadata>();
                for (var index = 0; index < keyFields.Length; index++)
                {
                    if (logicalName == "new_gs2trialclaim" && index == 1 && faulty("claim-operation-key-missing"))
                        continue;
                    if (logicalName == "new_gs2menuswap" && index == 1 && faulty("swap-operation-missing"))
                        continue;
                    var fields = keyFields[index];
                    if (logicalName == "new_gs2trialclaim" && faulty("claim-scope-key-without-generation") && index == 0)
                        fields = ["new_tenantid", "new_trialid"];
                    if (logicalName == "new_gs2cleanupresource" && faulty("cleanup-key-without-entity"))
                        fields = ["new_generation", "new_resourceid", "new_resourcekind", "new_tenantid", "new_trialid"];
                    var key = new EntityKeyMetadata
                    {
                        LogicalName = logicalName switch
                        {
                            "new_gs2trialclaim" when index == 0 => "new_ak_gs2trialclaim_scope",
                            "new_gs2trialclaim" => "new_ak_gs2trialclaim_operation",
                            "new_gs2cleanupresource" => "new_ak_gs2cleanupresource_resource",
                            "new_gs2menuswap" when index == 1 => "new_ak_gs2menuswap_operation",
                            _ => "new_ak_gs2menuswap_trialgeneration"
                        },
                        KeyAttributes = fields
                    };
                    typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
                        .SetValue(key, faulty("key-pending") ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active);
                    keys.Add(key);
                }
                SetMetadata(metadata, nameof(EntityMetadata.Keys), keys.ToArray());
                var attributes = new List<AttributeMetadata>();
                attributes.Add(SupportString("new_name", 100));
                foreach (var field in keyFields.SelectMany(fields => fields).Distinct(StringComparer.Ordinal))
                {
                    if (field is "new_tenantid" or "new_trialid")
                        attributes.Add(SupportRequired(new LookupAttributeMetadata
                            {
                                LogicalName = field,
                                Targets = field == "new_tenantid" && faulty("tenant-lookup-target") ? ["contact"] : ["account"]
                            }));
                    else if (field == "new_generation")
                        attributes.Add(faulty("claim-generation-type") && logicalName == "new_gs2trialclaim"
                            ? new IntegerAttributeMetadata { LogicalName = field }
                            : SupportString(field, 19));
                    else if (field == "new_resourcekind")
                        attributes.Add(SupportChoice(field, [100000000, 100000001, 100000002, 100000003, 100000004]));
                    else
                        attributes.Add(SupportString(field, field == "new_entitylogicalname" ? 128 : 36));
                }
                if (!attributes.Any(attribute => attribute.LogicalName == "new_operationid"))
                    attributes.Add(SupportString("new_operationid", 36));
                attributes.Add(SupportString("new_fence", 19));
                attributes.Add(SupportDateTime("new_leaseexpireson", DateTimeBehavior.UserLocal));
                if (logicalName == "new_gs2trialclaim")
                {
                    attributes.Add(SupportChoice("new_action", [100000000, 100000001]));
                    attributes.Add(SupportChoice("new_claimstatus", [100000000, 100000001, 100000002, 100000003, 100000004]));
                    attributes.Add(SupportDateTime("new_claimedon", DateTimeBehavior.UserLocal));
                }
                else if (logicalName == "new_gs2cleanupresource")
                {
                    attributes.Add(SupportChoice("new_cleanupstatus", [100000000, 100000001, 100000002, 100000003]));
                }
                else
                {
                    attributes.Add(SupportRequired(new LookupAttributeMetadata { LogicalName = "new_originalchannelid", Targets = faulty("menu-channel-target") ? ["account"] : ["new_linechannel"] }));
                    attributes.Add(SupportRequired(new LookupAttributeMetadata { LogicalName = "new_targetchannelid", Targets = ["new_linechannel"] }));
                    attributes.Add(SupportRequired(new LookupAttributeMetadata { LogicalName = "new_originalmenusetid", Targets = faulty("menu-menuset-target") ? ["account"] : ["new_menuset"] }));
                    attributes.Add(SupportRequired(new LookupAttributeMetadata { LogicalName = "new_targetmenusetid", Targets = ["new_menuset"] }));
                    attributes.Add(SupportDateTime("new_preparedon", DateTimeBehavior.UserLocal));
                    attributes.Add(SupportChoice("new_swapstatus", [100000000, 100000001, 100000002, 100000003, 100000004]));
                }
                if (faulty("missing-key-field")) attributes.RemoveAt(attributes.Count - 1);
                if (logicalName == "new_gs2menuswap" && faulty("target-unaudited"))
                    attributes.Single(a => a.LogicalName == "new_targetchannelid").IsAuditEnabled = new BooleanManagedProperty(false);
                SetMetadata(metadata, nameof(EntityMetadata.Attributes), attributes.ToArray());
            }
            SetMetadata(metadata, nameof(EntityMetadata.ManyToOneRelationships), RelationshipsFor(logicalName, childSide: true));
            SetMetadata(metadata, nameof(EntityMetadata.OneToManyRelationships), RelationshipsFor(logicalName, childSide: false));
            return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } };
        }

        /// <summary>合成同一外鍵在子端與目標端的 metadata；兩端只共用測試案例私有的關聯 GUID。</summary>
        private OneToManyRelationshipMetadata[] RelationshipsFor(string logicalName, bool childSide)
        {
            var requirements = LookupRequirements.Where(requirement =>
                (childSide ? requirement.Child : requirement.Parent) == logicalName).ToList();
            if (requirements.Count == 0)
                return [];

            bool firstRelationship((string Child, string Attribute, string Parent) requirement) =>
                requirement.Child == "new_gs2trialclaim" && requirement.Attribute == "new_tenantid";

            if (metadataFault == (childSide ? "relationship-child-missing" : "relationship-parent-missing"))
                requirements.RemoveAt(0);

            var relationships = requirements.Select(requirement =>
            {
                string key = $"{requirement.Child}|{requirement.Attribute}|{requirement.Parent}";
                if (!relationshipIds.TryGetValue(key, out Guid relationshipId))
                {
                    relationshipId = Guid.NewGuid();
                    relationshipIds.Add(key, relationshipId);
                }

                string schemaName = $"{requirement.Child}_{requirement.Attribute}_{requirement.Parent}";
                string referencingEntity = requirement.Child;
                string referencingAttribute = requirement.Attribute;
                string referencedEntity = requirement.Parent;
                string referencedAttribute = PrimaryId(requirement.Parent);
                if (firstRelationship(requirement))
                {
                    if (!childSide && metadataFault == "relationship-id-mismatch") relationshipId = Guid.NewGuid();
                    if (!childSide && metadataFault == "relationship-schema-mismatch") schemaName += "_drift";
                    if (!childSide && metadataFault == "relationship-referenced-attribute-mismatch") referencedAttribute += "_drift";
                    if (!childSide && metadataFault == "relationship-referenced-entity-mismatch") referencedEntity = "contact";
                    if (childSide && metadataFault == "relationship-referencing-attribute-mismatch") referencingAttribute += "_drift";
                }

                return new OneToManyRelationshipMetadata
                {
                    MetadataId = relationshipId,
                    SchemaName = schemaName,
                    ReferencingEntity = referencingEntity,
                    ReferencingAttribute = referencingAttribute,
                    ReferencedEntity = referencedEntity,
                    ReferencedAttribute = referencedAttribute
                };
            }).ToList();

            if (firstRelationship(requirements[0]) && metadataFault ==
                (childSide ? "relationship-child-duplicate" : "relationship-parent-duplicate"))
                relationships.Add(relationships[0]);

            return relationships.ToArray();
        }

        /// <summary>合成測試所需的三個正式目標主鍵，只用於建立一致或故障的關聯回應。</summary>
        private static string PrimaryId(string logicalName) => logicalName switch
        {
            "account" => "accountid",
            "new_linechannel" => "new_linechannelid",
            "new_menuset" => "new_menusetid",
            _ => throw new InvalidOperationException("Unexpected synthetic relationship target.")
        };

        /// <summary>SDK metadata DTO 的唯讀屬性只由此合成測試設定，不改變產品執行中的 metadata。</summary>
        private static void SetMetadata(EntityMetadata metadata, string propertyName, object value) =>
            typeof(EntityMetadata).GetProperty(propertyName)!.SetValue(metadata, value);

        /// <summary>替支援實體合成欄位設定 CR-A-015 暫定的必填 RequiredLevel。</summary>
        private static T SupportRequired<T>(T attribute, bool optional = false) where T : AttributeMetadata
        {
            typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.RequiredLevel))!.SetValue(attribute,
                new AttributeRequiredLevelManagedProperty(optional
                    ? AttributeRequiredLevel.None : AttributeRequiredLevel.ApplicationRequired));
            if (attribute is LookupAttributeMetadata)
                attribute.IsAuditEnabled = new BooleanManagedProperty(true);
            return attribute;
        }

        /// <summary>建立具暫定最大長度與 RequiredLevel 的合成字串欄。</summary>
        private static StringAttributeMetadata SupportString(string logicalName, int maxLength) =>
            SupportRequired(new StringAttributeMetadata { LogicalName = logicalName, MaxLength = maxLength });

        /// <summary>建立選項值精確對應 CR-A-015 候選的必填 Choice 欄。</summary>
        private static PicklistAttributeMetadata SupportChoice(string logicalName, int[] values)
        {
            var attribute = new PicklistAttributeMetadata { LogicalName = logicalName, OptionSet = new OptionSetMetadata() };
            foreach (int value in values)
                attribute.OptionSet.Options.Add(new OptionMetadata(new Label(value.ToString(CultureInfo.InvariantCulture), 1028), value));
            return SupportRequired(attribute);
        }

        /// <summary>建立指定時間語意的必填 DateTime 欄，標籤為可讀的測試假值。</summary>
        private static DateTimeAttributeMetadata SupportDateTime(string logicalName, DateTimeBehavior behavior) =>
            SupportRequired(new DateTimeAttributeMetadata
            {
                LogicalName = logicalName,
                DateTimeBehavior = behavior,
                Format = DateTimeFormat.DateAndTime
            });
    }
}
