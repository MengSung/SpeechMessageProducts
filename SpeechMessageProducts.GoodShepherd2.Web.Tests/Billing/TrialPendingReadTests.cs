/*
 * 檔案整體說明
 * 取消須把五列權限證據與同世代占用一起提交。另核對原單終態、欠費及後續工作在同一交易，注入矛盾證據及晚到未知以保護已提交結果。
 * 目的與定位：G4-2 原試用待查占用的正式讀取邊界。測試以合成 SDK 回覆代表已發布與尚未發布的原商戶欄。
 * 另驗原單對帳占用與排程須同交易建立，舊版本或異命令不可再度送出。
 * 未知結果驗證五列 CAS 與異常同交易，模擬提交衝突後必須歸還租約且不自行重試。
 * 主要流程：在單次測試內建立教會、原名額、付款意圖及占用，注入錯誤世代、跨教會、重複、競爭與缺欄，
 * 確認只有原試用正確時可交付待查快照。已終結的占用不查付款資料，舊租約不會取得重新送出權。
 * 使用邊界與維護：只模擬 SDK，使用正式資料端與嚴格租約核對，無銀行或 D365 連線，不保留測試外狀態。
 */
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;
using SpeechMessageProducts.GoodShepherd2.Web.Billing;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Billing;

/// <summary>從正式入口驗證待查資料只能來自同一個仍有效的試用及原始付款意圖。</summary>
public sealed partial class D365TrialLifecycleStoreTests
{
    /// <summary>各異常都應拒絕，不得自行填補歷史資料。已完成或查無回空值，原占用只讀不寫且歸還唯一租約。</summary>
    [Theory]
    [InlineData("capture")]
    [InlineData("cancel")]
    [InlineData("closed")]
    [InlineData("none")]
    [InlineData("duplicate")]
    [InlineData("stale")]
    [InlineData("inactive-slot")]
    [InlineData("wrong-slot")]
    [InlineData("wrong-order")]
    [InlineData("missing-profile")]
    [InlineData("missing-schema")]
    [InlineData("wrong-generation")]
    [InlineData("changed")]
    public async Task PendingTrial_OnlyReturnsOriginalBoundIntent(string variant)
    {
        var (scenario, claim, profile, channel, order, end) = PendingFixture(variant);
        var op = Guid.Parse(claim.GetAttributeValue<string>("new_operationid"));
        var id = Scope.TenantId;
        Task<TrialMaintenanceClaim?> Read() => scenario.Store.ReadPendingClaimAsync(Scope, id, default);
        if (variant is "none" or "closed") Assert.Null(await Read());
        else if (variant is "capture" or "cancel")
        {
            var result = Assert.IsType<TrialMaintenanceClaim>(await Read());
            Assert.Equal(variant == "cancel" ? TrialMaintenanceAction.Cancel : TrialMaintenanceAction.Capture, result.Action);
            Assert.Equal(op, result.OperationId);
            Assert.Equal(7, result.Generation);
            Assert.Equal(1, result.Fence);
            Assert.Equal(profile, result.Trial.PaymentProfileId);
            Assert.Equal(channel, result.Trial.ChannelId);
            Assert.Equal(order.ToString("N"), result.Trial.OriginalOrderNumber);
            Assert.Equal(end.AddMinutes(1), result.LeaseExpiresAtUtc.UtcDateTime);
        }
        else await Assert.ThrowsAsync<D365TrialLifecycleContractException>(Read);
        Assert.Equal(1, scenario.LeaseDisposals);
        Assert.Equal(0, scenario.BusinessRowWrites);
    }

    /// <summary>合成原名額、原意圖與單一占用的嚴格 SDK 場景，每案自行持有，不分享可變業務物件。</summary>
    private static (Scenario Scenario, Entity Claim, Guid Profile, Guid Channel, Guid Order, DateTime End)
        PendingFixture(string variant)
    {
        var scenario = new Scenario(string.Empty, "reconcile-ready");
        var org = scenario.Sdk;
        var id = Scope.TenantId;
        var slotId = Guid.NewGuid();
        var channel = Guid.NewGuid();
        var profile = Guid.NewGuid();
        var order = Guid.NewGuid();
        var op = Guid.NewGuid();
        const string generation = "0000000000000000007";
        var end = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var account = new Entity("account", id)
        {
            RowVersion = "101", ["new_trialgeneration"] = generation, ["new_product"] = "GoodShepherd2",
            ["new_istenant"] = new OptionSetValue(100000001), ["new_istesttenant"] = new OptionSetValue(100000001),
            ["statecode"] = new OptionSetValue(0), ["new_lifecyclestatus"] = new OptionSetValue(variant == "retained" ? 100000005 : 100000002),
            ["new_reserveuntil"] = end.AddDays(30),
            ["new_trialenddate"] = end, ["new_channelslot"] = new EntityReference("new_channelslot", slotId)
        };
        var slot = new Entity("new_channelslot", slotId)
        {
            RowVersion = "102", ["statecode"] = new OptionSetValue(variant == "inactive-slot" ? 1 : 0),
            ["new_tenant"] = variant == "wrong-slot" ? new EntityReference("account", Guid.NewGuid()) : account.ToEntityReference(),
            ["new_channel"] = new EntityReference("new_linechannel", channel),
            ["new_slotstatus"] = new OptionSetValue((int)SlotStatus.Allocated)
        };
        var claim = new Entity("new_gs2trialclaim", Guid.NewGuid())
        {
            RowVersion = "103", ["new_tenantid"] = account.ToEntityReference(), ["new_trialid"] = account.ToEntityReference(),
            ["new_generation"] = variant == "stale" ? "0000000000000000006" : generation,
            ["new_operationid"] = op.ToString("D"), ["new_fence"] = "0000000000000000001",
            ["new_claimstatus"] = new OptionSetValue(variant == "closed" ? 100000002 : 100000001),
            ["new_action"] = new OptionSetValue(variant == "cancel" ? 100000001 : 100000000),
            ["new_claimedon"] = end, ["new_leaseexpireson"] = end.AddMinutes(1), ["statecode"] = new OptionSetValue(0)
        };
        var intent = new Entity("new_paymentintent", order)
        {
            RowVersion = "104", ["new_tenantid"] = account.ToEntityReference(), ["new_product"] = "GoodShepherd2",
            ["new_trialgeneration"] = variant == "wrong-generation" ? "7" : generation,
            ["new_merchantorderno"] = (variant == "wrong-order" ? Guid.NewGuid() : order).ToString("N"),
            ["new_amount"] = 1, ["new_purpose"] = new OptionSetValue(100000000),
            ["new_activationmode"] = new OptionSetValue(100000000), ["new_intentstatus"] = new OptionSetValue(100000002),
            ["new_trialsubmissionstage"] = new OptionSetValue(100000003), ["statecode"] = new OptionSetValue(0)
        };
        if (variant != "missing-profile") intent["new_originalpaymentprofileid"] = profile.ToString("D");
        var metadata = new EntityMetadata { LogicalName = "new_paymentintent" };
        StringAttributeMetadata Field(string name, int length) => new()
        {
            LogicalName = name, MaxLength = length, IsAuditEnabled = new BooleanManagedProperty(true),
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
        };
        typeof(EntityMetadata).GetProperty(nameof(metadata.Attributes))!.SetValue(metadata, new AttributeMetadata[]
        {
            Field("new_trialgeneration", 19), Field("new_originalpaymentprofileid", variant == "missing-schema" ? 32 : 36)
        });
        org.Setup(o => o.Execute(It.Is<RetrieveEntityRequest>(r => r.LogicalName == "new_paymentintent" &&
            !r.RetrieveAsIfPublished))).Returns(new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } });
        org.Setup(o => o.Retrieve("new_gs2trialclaim", claim.Id, It.IsAny<ColumnSet>())).Returns(claim);
        org.Setup(o => o.Retrieve("new_paymentintent", order, It.IsAny<ColumnSet>())).Returns(intent);
        int accountReads = 0;
        org.Setup(o => o.Retrieve("account", id, It.IsAny<ColumnSet>())).Returns(() =>
            ++accountReads > 1 && variant == "changed" ? new Entity("account", id) { RowVersion = "105" } : account);
        org.Setup(o => o.Retrieve("new_channelslot", slotId, It.IsAny<ColumnSet>())).Returns(slot);
        org.Setup(o => o.RetrieveMultiple(It.IsAny<QueryBase>())).Returns((QueryBase raw) =>
        {
            var q = Assert.IsType<QueryExpression>(raw);
            Assert.Equal(2, q.TopCount);
            Assert.Contains(q.Criteria.Conditions, c => c.AttributeName == "new_tenantid" && id.Equals(c.Values.Single()));
            if (q.EntityName == "new_paymentintent")
            {
                Assert.False(variant is "closed" or "none" or "missing-schema");
                return new EntityCollection([intent]);
            }
            Assert.Equal("new_gs2trialclaim", q.EntityName);
            return variant switch
            {
                "none" => new EntityCollection(),
                "duplicate" => new EntityCollection([claim, claim]),
                _ => new EntityCollection([claim])
            };
        });
        var opText = claim.GetAttributeValue<string>("new_operationid");
        var job = new Entity("new_gs2trialjob", Guid.NewGuid())
        {
            RowVersion = "105", ["new_trialid"] = claim["new_trialid"], ["new_tenantid"] = claim["new_tenantid"],
            ["new_generation"] = claim["new_generation"], ["new_operationid"] = variant == "wrong-operation" ? Guid.NewGuid().ToString("D") : opText,
            ["new_jobkey"] = "trial-payment-reconcile-" + opText, ["new_jobkind"] = new OptionSetValue(100000006),
            ["new_fence"] = variant == "wrong-fence" ? "0000000000000000002" : claim["new_fence"],
            ["new_dueon"] = end.AddMinutes(1), ["statecode"] = new OptionSetValue(0),
            ["new_jobstatus"] = new OptionSetValue(variant switch { "completed-job" => 100000002, "no-lease" => 100000001, _ => 100000000 })
        };
        if (variant == "leased")
        {
            job["new_jobstatus"] = new OptionSetValue(100000001);
            job["new_leaseexpireson"] = end.AddMinutes(2);
        }
        scenario.Sdk.Setup(o => o.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "new_gs2trialjob" &&
            q.TopCount == 2 && q.Criteria.Conditions.Any(c => c.AttributeName == "new_tenantid" && Scope.TenantId.Equals(c.Values.Single())))))
            .Returns(variant == "missing-job" ? new EntityCollection() : new EntityCollection([job]));
        return (scenario, claim, profile, channel, order, end);
    }

    /// <summary>驗同命令只交原占用且不給送出權，反向命令不能轉為查詢。確認空租約、缺排程與錯世代均拒絕。</summary>
    [Theory]
    [InlineData("replay")]
    [InlineData("cancel")]
    [InlineData("missing-job")]
    [InlineData("wrong-operation")]
    [InlineData("wrong-fence")]
    [InlineData("no-lease")]
    [InlineData("completed-job")]
    public async Task CaptureReplay_RequiresOriginalReconciliationJob(string variant)
    {
        var (scenario, claim, _, _, _, end) = PendingFixture(variant);
        Task<TrialClaimResult> Replay() => scenario.Store.ClaimAsync(Scope, TrialMaintenanceAction.Capture, null, end.AddDays(1), default);
        if (variant == "replay")
        {
            var result = await Replay();
            Assert.False(result.MaySubmit);
            Assert.Equal(TrialLifecycleOutcome.Processing, result.Outcome);
            Assert.Equal(claim.Id, result.Claim!.ClaimId);
        }
        else if (variant == "cancel") Assert.Equal(new TrialClaimResult(TrialLifecycleOutcome.Conflict), await Replay());
        else await Assert.ThrowsAsync<D365TrialLifecycleContractException>(Replay);
        Assert.Equal(1, scenario.LeaseDisposals);
        Assert.Equal(0, scenario.BusinessRowWrites);
    }

    /// <summary>以真實讀回快照送回未知結果；不同原單或過期欄標不得寫入，交易故障只傳回原例外且無第二次提交。</summary>
    [Theory]
    [InlineData("unknown")]
    [InlineData("changed-fence")]
    [InlineData("foreign-evidence")]
    [InlineData("leased")]
    [InlineData("fault")]
    [InlineData("missing-job")]
    public async Task UnknownMaintenance_RequiresOriginalSnapshotAndAtomicIncident(string variant)
    {
        var (scenario, claim, profile, _, order, _) = PendingFixture(variant);
        var sdk = scenario.Sdk;
        sdk.Setup(o => o.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "new_gs2lifecycleincident")))
            .Returns(new EntityCollection());
        int writes = 0;
        sdk.Setup(o => o.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns((OrganizationRequest raw) =>
        {
            writes++;
            var tx = Assert.IsType<ExecuteTransactionRequest>(raw);
            Assert.Equal(6, tx.Requests.Count);
            var patches = tx.Requests.Take(5).Cast<UpdateRequest>().ToArray();
            Assert.All(patches, u => Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, u.ConcurrencyBehavior));
            Assert.Equal("101,102,104,103,105", string.Join(",", patches.Select(u => u.Target.RowVersion)));
            Assert.Equal(100000001, patches[3].Target.GetAttributeValue<OptionSetValue>("new_claimstatus").Value);
            Assert.Equal("1C400", patches[3].Target.GetAttributeValue<string>("new_providerstatus"));
            Assert.Equal(100000000, patches[4].Target.GetAttributeValue<OptionSetValue>("new_jobstatus").Value);
            var incident = Assert.IsType<CreateRequest>(tx.Requests.Last()).Target;
            Assert.Equal("new_gs2lifecycleincident", incident.LogicalName);
            Assert.Equal(claim["new_operationid"], incident["new_operationid"]);
            Assert.Equal(Scope.TenantId, incident.GetAttributeValue<EntityReference>("new_tenantid").Id);
            if (variant == "fault") throw new TimeoutException("合成交易逾時");
            return new ExecuteTransactionResponse();
        });
        if (variant == "missing-job")
        {
            await Assert.ThrowsAsync<D365TrialLifecycleContractException>(() =>
                scenario.Store.ReadPendingClaimAsync(Scope, Scope.TenantId, default));
            Assert.Equal(0, writes);
            Assert.Equal(1, scenario.LeaseDisposals);
            return;
        }
        var current = Assert.IsType<TrialMaintenanceClaim>(await scenario.Store.ReadPendingClaimAsync(Scope, Scope.TenantId, default));
        var evidence = new TrialBankEvidence(true, order.ToString("N"), current.Action, 1, null, TrialBankState.Unknown,
            ProviderStatus: "1C400") { PaymentProfileId = variant == "foreign-evidence" ? Guid.NewGuid() : profile };
        Task<TrialLifecycleOutcome> Record() => scenario.Store.RecordAsync(variant == "changed-fence" ? current with { Fence = 2 } : current,
            TrialLifecycleOutcome.Unknown, evidence, null, default);
        if (variant == "unknown") Assert.Equal(TrialLifecycleOutcome.Unknown, await Record());
        else if (variant == "fault") await Assert.ThrowsAsync<TimeoutException>(Record);
        else await Assert.ThrowsAsync<D365TrialLifecycleContractException>(Record);
        Assert.Equal(variant is "unknown" or "fault" ? 1 : 0, writes);
        Assert.Equal(2, scenario.LeaseDisposals);
    }
    /// <summary>保留快照只接受同教會有效同工；無權限主體直接回空，不讀取帳戶、名額或原付款意圖。</summary>
    [Fact]
    public async Task RetainedRead_UnknownActorReturnsNotFoundWithoutBusinessReads()
    {
        var scenario = new Scenario(string.Empty, "reconcile-ready");
        scenario.Sdk.Setup(o => o.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "new_staffprofile")))
            .Returns(new EntityCollection());
        var result = await scenario.Store.ReadAsync(Scope, ActorId, CancellationToken.None);
        Assert.Null(result);
        Assert.Equal(0, scenario.BusinessRowWrites);
        Assert.Equal(1, scenario.LeaseDisposals);
    }


    /// <summary>嚴格 SDK 只接受一筆五列條件更新與必要工作。命令、金額、幣別、拒絕碼不符時不得寫入。</summary>
    [Theory]
    [InlineData("capture")]
    [InlineData("cancel")]
    [InlineData("capture-rejected")]
    [InlineData("cancel-rejected")]
    [InlineData("missing-currency")]
    [InlineData("foreign-order")]
    [InlineData("unknown-code")]
    [InlineData("contradiction")]
    [InlineData("amount")]
    [InlineData("timeout")]
    [InlineData("late")]
    [InlineData("late-rejected")]
    public async Task MaintenanceTerminal_OnlyCommitsConfirmedOriginal(string variant)
    {
        bool cancel = variant.StartsWith("cancel", StringComparison.Ordinal);
        bool rejected = variant.EndsWith("rejected", StringComparison.Ordinal) || variant == "unknown-code";
        var (scenario, row, profile, _, order, _) = PendingFixture(cancel ? "cancel" : "capture");
        var claim = Assert.IsType<TrialMaintenanceClaim>(await scenario.Store.ReadPendingClaimAsync(Scope, Scope.TenantId, default));
        var evidence = new TrialBankEvidence(true, variant == "foreign-order" ? "other" : order.ToString("N"),
            claim.Action, variant == "amount" ? 2 : 1, rejected || variant == "missing-currency" ? null : "TWD",
            rejected ? TrialBankState.ExplicitlyRejected : cancel ? TrialBankState.Cancelled : TrialBankState.Captured,
            rejected, rejected ? "F" : cancel || variant == "contradiction" ? "1C351" : "1C400",
            rejected ? variant == "unknown-code" ? "X" : "E0602" : null) { PaymentProfileId = profile };
        var outcome = rejected ? TrialLifecycleOutcome.Rejected : TrialLifecycleOutcome.Applied;
        DateTimeOffset? until = cancel && !rejected ? DateTimeOffset.UtcNow.AddDays(30) : null;
        var writes = 0;
        scenario.Sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns((OrganizationRequest raw) =>
        {
            writes++;
            var tx = Assert.IsType<ExecuteTransactionRequest>(raw);
            var updates = tx.Requests.OfType<UpdateRequest>().ToArray();
            Assert.Equal(5, updates.Length);
            Assert.All(updates, u => Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, u.ConcurrencyBehavior));
            Assert.Equal("101,102,104,103,105", string.Join(",", updates.Select(u => u.Target.RowVersion)));
            if (cancel && rejected) Assert.False(updates[0].Target.Contains("new_lifecyclestatus"));
            else Assert.Equal(rejected ? 100000007 : cancel ? 100000005 : 100000003,
                updates[0].Target.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value);
            Assert.Equal(until?.UtcDateTime, updates[0].Target.GetAttributeValue<DateTime?>("new_reserveuntil"));
            Assert.Equal(rejected ? 100000003 : 100000002, updates[3].Target.GetAttributeValue<OptionSetValue>("new_claimstatus").Value);
            Assert.Equal(100000002, updates[4].Target.GetAttributeValue<OptionSetValue>("new_jobstatus").Value);
            var jobs = tx.Requests.OfType<CreateRequest>().Select(x => x.Target).ToArray();
            Assert.Equal(rejected ? 0 : cancel ? 1 : 2, jobs.Length);
            Assert.Equal(rejected ? "" : cancel ? "100000007" : "100000008,100000009",
                string.Join(",", jobs.Select(j => j.GetAttributeValue<OptionSetValue>("new_jobkind").Value)));
            Assert.All(jobs, j =>
            {
                Assert.Equal("new_gs2trialjob", j.LogicalName);
                Assert.Equal(claim.OperationId.ToString("D"), j["new_operationid"]);
                Assert.Equal(Scope.TenantId, j.GetAttributeValue<EntityReference>("new_tenantid").Id);
                Assert.Equal("0000000000000000007", j["new_generation"]);
                if (until.HasValue) Assert.Equal(until.Value.UtcDateTime, j["new_dueon"]);
            });
            if (variant == "timeout") throw new TimeoutException("合成回覆遺失");
            return new ExecuteTransactionResponse();
        });
        Task<TrialLifecycleOutcome> Record() => scenario.Store.RecordAsync(claim, outcome, evidence, until, default);
        if (variant.StartsWith("late", StringComparison.Ordinal))
        {
            row["new_claimstatus"] = new OptionSetValue(rejected ? 100000003 : 100000002);
            Assert.Equal(outcome, await scenario.Store.RecordAsync(claim, TrialLifecycleOutcome.Unknown, null, null, default));
        }
        else if (variant == "timeout") await Assert.ThrowsAsync<TimeoutException>(Record);
        else if (variant is "capture" or "cancel" or "capture-rejected" or "cancel-rejected")
            Assert.Equal(outcome, await Record());
        else await Assert.ThrowsAsync<D365TrialLifecycleContractException>(Record);
        Assert.Equal(variant is "capture" or "cancel" or "capture-rejected" or "cancel-rejected" or "timeout" ? 1 : 0, writes);
        Assert.Equal(2, scenario.LeaseDisposals);
    }

    /// <summary>模擬首領與同世代重入，驗證只有提交並讀回成功者能送出。注入提交後回覆遺失時也不可重送。</summary>
    [Theory]
    [InlineData("stop")]
    [InlineData("revoked")]
    [InlineData("foreign")]
    [InlineData("first")]
    [InlineData("lost")]
    [InlineData("early")]
    [InlineData("stale")]
    public async Task FirstCapture_CommitsSingleClaimAndJobBeforePermission(string mode)
    {
        var (scenario, _, _, _, _, end) = PendingFixture("capture");
        var sdk = scenario.Sdk;
        bool stop = mode is "stop" or "revoked" or "foreign";
        if (stop) AddTrialActor(scenario, mode);
        Entity? occupied = null, job = null;
        var writes = 0;
        sdk.Setup(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "new_gs2trialclaim")))
            .Returns(() => occupied == null ? new EntityCollection() : new EntityCollection([occupied]));
        sdk.Setup(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == "new_gs2trialjob")))
            .Returns(() => new EntityCollection([job!]));
        sdk.Setup(x => x.Retrieve("new_gs2trialclaim", It.IsAny<Guid>(), It.IsAny<ColumnSet>())).Returns(() => occupied!);
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns((OrganizationRequest raw) =>
        {
            Assert.Equal(1, ++writes);
            var requests = ((ExecuteTransactionRequest)raw).Requests;
            int offset = stop ? 5 : 0;
            Assert.Equal(5 + offset, requests.Count);
            if (stop)
            {
                var grant = requests.Take(offset).Cast<UpdateRequest>().ToArray();
                Assert.Equal("contact,new_staffprofile,new_roleassignment,new_role,new_rolepermission",
                    string.Join(",", grant.Select(u => u.Target.LogicalName)));
                Assert.All(grant, u => Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, u.ConcurrencyBehavior));
            }
            var guards = requests.Skip(offset).Take(3).Cast<UpdateRequest>().ToArray();
            Assert.Equal("101,102,104", string.Join(",", guards.Select(u => u.Target.RowVersion)));
            Assert.All(guards, u => Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, u.ConcurrencyBehavior));
            occupied = Assert.IsType<CreateRequest>(requests[offset + 3]).Target;
            Assert.Equal(stop ? 100000001 : 100000000, occupied.GetAttributeValue<OptionSetValue>("new_action").Value);
            job = Assert.IsType<CreateRequest>(requests[offset + 4]).Target;
            Assert.Equal("new_gs2trialclaim", occupied.LogicalName);
            Assert.Equal("new_gs2trialjob", job.LogicalName);
            Assert.Equal(occupied["new_operationid"], job["new_operationid"]);
            Assert.Equal(occupied["new_leaseexpireson"], job["new_dueon"]);
            occupied["statecode"] = job["statecode"] = new OptionSetValue(0);
            occupied.RowVersion = "106";
            job.RowVersion = "107";
            if (mode == "lost") throw new TimeoutException();
            if (mode == "stale") occupied["new_claimstatus"] = new OptionSetValue(100000001);
            return new ExecuteTransactionResponse();
        });
        var now = stop || mode == "early" ? end.AddSeconds(-1) : end;
        Task<TrialClaimResult> Claim() => scenario.Store.ClaimAsync(Scope,
            stop ? TrialMaintenanceAction.Cancel : TrialMaintenanceAction.Capture, stop ? ActorId : null, now, default);
        if (mode is "revoked" or "foreign")
        {
            await Assert.ThrowsAsync<D365TrialLifecycleContractException>(Claim);
            Assert.Equal(0, writes);
            return;
        }
        if (mode == "early")
        {
            Assert.Equal(TrialLifecycleOutcome.NotDue, (await Claim()).Outcome);
            Assert.Equal(0, writes);
            return;
        }
        if (mode == "lost") await Assert.ThrowsAsync<TimeoutException>(Claim);
        else if (mode == "stale") await Assert.ThrowsAsync<D365TrialLifecycleContractException>(Claim);
        else Assert.True((await Claim()).MaySubmit);
        var replay = await Claim();
        Assert.False(replay.MaySubmit);
        Assert.Equal(occupied!.Id, replay.Claim!.ClaimId);
        Assert.Equal(1, writes);
        Assert.Equal(2, scenario.LeaseDisposals);
    }

    /// <summary>保留期唯讀入口亦須在租約建立前尊重預先取消，不得讀取身分。</summary>
    [Fact]
    public async Task RetainedRead_CanceledBeforeAcquiringLease()
    {
        var scenario = new Scenario(string.Empty, "reconcile-ready");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            scenario.Store.ReadAsync(Scope, ActorId, new CancellationToken(true)));
        Assert.Equal(0, scenario.LeaseDisposals);
        Assert.Equal(0, scenario.PublishedMetadataReads);
    }

    /// <summary>透過真實 SDK 呼叫形狀回傳合成的權限鏈。角色權限可於關聯查詢後撤回，過期結果不能支撐取消。</summary>
    private static void AddTrialActor(Scenario scenario, string mode)
    {
        var sdk = scenario.Sdk;
        var tenant = new EntityReference("account", Scope.TenantId);
        var person = new Entity("contact", ActorId)
        {
            RowVersion = "201", ["statecode"] = new OptionSetValue(0),
            ["parentcustomerid"] = mode == "foreign" ? new EntityReference("account", Guid.NewGuid()) : tenant
        };
        var staff = new Entity("new_staffprofile", Guid.NewGuid())
        {
            RowVersion = "202", ["statecode"] = new OptionSetValue(0), ["new_isemployee"] = new OptionSetValue(100000001),
            ["new_tenantid"] = tenant, ["new_contactid"] = person.ToEntityReference()
        };
        var role = new Entity("new_role", Guid.NewGuid())
        {
            RowVersion = "203", ["statecode"] = new OptionSetValue(0), ["new_tenantid"] = tenant
        };
        var grant = new Entity("new_rolepermission", Guid.NewGuid())
        {
            RowVersion = "204", ["statecode"] = new OptionSetValue(mode == "revoked" ? 1 : 0),
            ["new_roleid"] = role.ToEntityReference(), ["new_feature"] = "billing_lifecycle_manage",
            ["new_operation"] = new OptionSetValue(100000000 + (int)SpeechMessage.Access.AccessOperation.Update),
            ["new_scope"] = new OptionSetValue(100000000 + (int)SpeechMessage.Access.ScopeLevel.Tenant)
        };
        var assignment = new Entity("new_roleassignment", Guid.NewGuid())
        {
            RowVersion = "205", ["statecode"] = new OptionSetValue(0), ["new_contactid"] = person.ToEntityReference(),
            ["new_roleid"] = role.ToEntityReference(),
            ["grant.new_rolepermissionid"] = new AliasedValue("new_rolepermission", "new_rolepermissionid", grant.Id)
        };
        foreach (var row in new[] { person, staff, role, grant })
            sdk.Setup(x => x.Retrieve(row.LogicalName, row.Id, It.IsAny<ColumnSet>())).Returns(row);
        foreach (var row in new[] { staff, assignment })
            sdk.Setup(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == row.LogicalName)))
                .Returns(new EntityCollection([row]));
    }

    /// <summary>保留狀態及會友必須同時有效，跨教會的 Contact 即使有表面正確的同工列也拿不到原單。</summary>
    [Theory]
    [InlineData("retained")]
    [InlineData("foreign")]
    public async Task RetainedRead_RechecksContactAndSlot(string mode)
    {
        var (scenario, _, _, _, _, end) = PendingFixture("retained");
        AddTrialActor(scenario, mode);
        var trial = await scenario.Store.ReadAsync(Scope, ActorId, default);
        if (mode == "foreign") Assert.Null(trial);
        else
        {
            Assert.Equal(TrialLifecycleState.Retained, trial!.State);
            Assert.Equal(new DateTimeOffset(end.AddDays(30)), trial.RetainUntilUtc);
        }
        Assert.Equal(1, scenario.LeaseDisposals);
        Assert.Equal(0, scenario.BusinessRowWrites);
    }

    /// <summary>恢復只接受唯一關聯的同教會已付款事件。缺欄、錯誤教會、舊版本及工作已開始一律零寫入。</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("stale")]
    [InlineData("paid")]
    [InlineData("other")]
    [InlineData("started")]
    public async Task Restore_RequiresBoundSettlementAndCancelsOnlyOriginalJob(string mode)
    {
        var (scenario, claim, _, _, _, end) = PendingFixture("retained");
        AddTrialActor(scenario, "retained");
        var sdk = scenario.Sdk;
        var now = DateTimeOffset.UtcNow;
        var until = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds()).AddDays(20);
        var account = sdk.Object.Retrieve("account", Scope.TenantId, new ColumnSet());
        account["new_reserveuntil"] = until.UtcDateTime;
        var current = Assert.IsType<TrialLifecycleSnapshot>(await scenario.Store.ReadAsync(Scope, ActorId, default));
        if (mode == "stale") current = current with { Version = "older" };
        if (mode != "missing")
        {
            var response = (RetrieveEntityResponse)sdk.Object.Execute(new RetrieveEntityRequest
                { LogicalName = "new_gs2trialclaim", RetrieveAsIfPublished = false });
            var metadata = response.EntityMetadata;
            var field = new LookupAttributeMetadata
            {
                LogicalName = "new_restoreeventid", Targets = ["new_gs2billingeventoutbox"],
                IsAuditEnabled = new BooleanManagedProperty(true),
                RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
            };
            var key = new EntityKeyMetadata { LogicalName = "new_ak_trialclaim_restoreevent", KeyAttributes = ["new_restoreeventid"] };
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!.SetValue(key, EntityKeyIndexStatus.Active);
            typeof(EntityMetadata).GetProperty(nameof(metadata.Attributes))!.SetValue(metadata, metadata.Attributes.Append(field).ToArray());
            typeof(EntityMetadata).GetProperty(nameof(metadata.Keys))!.SetValue(metadata, metadata.Keys.Append(key).ToArray());
            sdk.Setup(x => x.Execute(It.Is<RetrieveEntityRequest>(q => q.LogicalName == "new_gs2trialclaim" &&
                !q.RetrieveAsIfPublished))).Returns(response);
        }
        var tenant = account.ToEntityReference();
        var period = new Entity("new_billingperiod", Guid.NewGuid())
        {
            RowVersion = "301", ["new_tenantid"] = tenant, ["statecode"] = new OptionSetValue(0),
            ["new_periodstatus"] = new OptionSetValue(100000002), ["new_amount"] = 100,
            ["new_currency"] = "TWD", ["new_paidon"] = now.AddMinutes(-5).UtcDateTime
        };
        var attempt = new Entity("new_paymentattempt", Guid.NewGuid())
        {
            RowVersion = "302", ["new_tenantid"] = tenant, ["statecode"] = new OptionSetValue(0),
            ["new_billingperiodid"] = period.ToEntityReference(), ["new_outcome"] = new OptionSetValue(100000000),
            ["new_merchantorderno"] = period.Id.ToString("N")
        };
        var paid = new Entity("new_gs2billingeventoutbox", Guid.NewGuid())
        {
            RowVersion = "303", ["statecode"] = new OptionSetValue(0),
            ["new_tenantid"] = mode == "other" ? new EntityReference("account", Guid.NewGuid()) : tenant,
            ["new_eventid"] = Guid.NewGuid().ToString("D"), ["new_amount"] = 100, ["new_currency"] = "TWD",
            ["new_billingperiodid"] = period.ToEntityReference(), ["new_paymentattemptid"] = attempt.ToEntityReference(),
            ["new_paidon"] = period["new_paidon"], ["new_deliverystatus"] = new OptionSetValue(100000001)
        };
        claim["new_claimstatus"] = new OptionSetValue(100000002);
        claim["new_action"] = new OptionSetValue(100000001);
        claim["new_providerstatus"] = "1C351";
        claim["new_restoreeventid"] = paid.ToEntityReference();
        var job = new Entity("new_gs2trialjob", Guid.NewGuid())
        {
            RowVersion = "304", ["new_trialid"] = tenant, ["new_tenantid"] = tenant, ["statecode"] = new OptionSetValue(0),
            ["new_generation"] = claim["new_generation"], ["new_operationid"] = claim["new_operationid"],
            ["new_jobkey"] = "trial-retention-cleanup-" + claim["new_operationid"], ["new_jobkind"] = new OptionSetValue(100000007),
            ["new_fence"] = claim["new_fence"], ["new_dueon"] = until.UtcDateTime,
            ["new_jobstatus"] = new OptionSetValue(mode == "started" ? 100000001 : 100000000)
        };
        foreach (var row in new[] { paid, period, attempt })
            sdk.Setup(x => x.Retrieve(row.LogicalName, row.Id, It.IsAny<ColumnSet>())).Returns(row);
        foreach (var row in new[] { job, attempt })
            sdk.Setup(x => x.RetrieveMultiple(It.Is<QueryExpression>(q => q.EntityName == row.LogicalName)))
                .Returns(new EntityCollection([row]));
        int writes = 0;
        sdk.Setup(x => x.Execute(It.IsAny<ExecuteTransactionRequest>())).Returns((OrganizationRequest raw) =>
        {
            writes++;
            var updates = ((ExecuteTransactionRequest)raw).Requests.Cast<UpdateRequest>().ToArray();
            Assert.Equal(13, updates.Length);
            Assert.All(updates, request => Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior));
            var restored = updates.Single(r => r.Target.Id == Scope.TenantId).Target;
            Assert.Equal(100000003, restored.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value);
            Assert.False(restored.Contains("new_channelslot"));
            Assert.Null(restored["new_reserveuntil"]);
            Assert.Equal(100000003, updates.Single(r => r.Target.Id == job.Id).Target.GetAttributeValue<OptionSetValue>("new_jobstatus").Value);
            return new ExecuteTransactionResponse();
        });
        Task<TrialLifecycleOutcome> Restore() => scenario.Store.TryRestoreAsync(current, ActorId, now, default);
        if (mode == "paid") Assert.Equal(TrialLifecycleOutcome.Applied, await Restore());
        else if (mode == "stale") Assert.Equal(TrialLifecycleOutcome.Conflict, await Restore());
        else await Assert.ThrowsAsync<D365TrialLifecycleContractException>(Restore);
        Assert.Equal(mode == "paid" ? 1 : 0, writes);
        Assert.Equal(2, scenario.LeaseDisposals);
    }
}
