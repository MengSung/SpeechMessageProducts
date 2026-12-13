/*
檔案整體說明
目的與定位：驗證 G2-3 D365 CareTask transaction adapter 對已發布 schema 與未核定權威缺件的拒絕契約。
主要功能與流程：以合成 WhoAmI、new_caretask／new_carelog metadata 與 CR-B-015 牧養關聯、CR-B-012 原操作鍵建立兩種 schema，
再呼叫四個 ICareTaskTransactions 操作。故障注入包含非 Active 原操作鍵、WhoAmI 組織錯誤及只有暫定候選欄鍵；
建立交易另驗任務與投遞雙列、重送及遺失回覆。缺件案例的決定性斷言為缺件例外含具名原因、metadata-only gate 先於資料列操作，且 Retrieve、RetrieveMultiple、Create、
Update 與 ExecuteTransaction 一律為零。測試 owner 管理每個 Moq 服務與 lease，並驗證 lease 每次歸還。
使用邊界與維護：所有依賴都在程序內，不連線 D365、SQL 或 LINE。成功讀到候選 metadata 不等於欄鍵已發布；
核心讀／結果 readiness 與 outbox／週快照 readiness 分開驗證，確保本表可用時不被派送欄鍵缺件誤封鎖，建立與 F4 投遞仍保留嚴格閘門。
清單讀取另驗 F8 拒絕、權限撤回、已授權零筆及租約釋放。另以合成授權及 SDK 模擬成功、回覆遺失與對帳衝突，檢查原操作只送一次及故障租約先歸還。
*/
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessage.Access;
using SpeechMessage.Localization;
using SpeechMessage.Liff.AspNetCore;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using ToolUtilityNameSpace.Dataverse;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>以合成 SDK 保護 Care 交易不得在 schema 或權威契約未完整時讀寫資料列。</summary>
public sealed class D365CareTaskTransactionsTests
{
    private static readonly Guid Organization = D365CareSchemaCapability.GoodsShepherd20Organization;
    private static readonly Guid Church = Guid.Parse("b25ff30f-58bb-4d40-a92d-4537a84a8493");
    private static readonly Guid Contact = Guid.Parse("c1435d46-32d9-41e6-a8b2-135796442925");
    private static readonly Guid Group = Guid.Parse("021d56b6-030b-47e0-af80-0cc5f196cc9f");
    private static readonly Guid Leader = Guid.Parse("014ac4a1-e522-4784-89bb-41b01720daeb");
    private static readonly DateTime TriggerWeek = new(2026, 12, 6, 0, 0, 0, DateTimeKind.Unspecified);
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    /// <summary>舊 phase 10 metadata 缺 CR-B-012 原操作鍵時，先讀三表 published metadata 後拒絕且不做資料列 I/O。</summary>
    [Fact]
    public async Task Phase10Metadata_MissingOperationKey_RefusesBeforeAnyDataRowIo()
    {
        var fixture = new Fixture(includeOperationKey: false);

        var error = await Assert.ThrowsAsync<D365CareTaskTransactionsUnavailableException>(
            () => fixture.Adapter.CreateAsync(CreateCommand(), default));

        Assert.Contains("new_carelog.new_operationid", string.Join(" ", error.Blockers), StringComparison.Ordinal);
        fixture.AssertMetadataOnlyAndReleased(1);
    }

    /// <summary>核心 CareTask／CareLog 結構可獨立讀取，outbox Active key 缺件仍只阻止 F4 派送路徑。</summary>
    [Fact]
    public void CoreCareReadiness_DoesNotRequireDeliverySchema()
    {
        var fixture = new Fixture(includeOperationKey: true, outboxKeyActive: false);

        var coreBlockers = fixture.ReadCoreSchemaReadiness();

        Assert.Empty(coreBlockers);
        Assert.Equal(3, fixture.MetadataReads);
        Assert.Equal(0, fixture.Writes);

        var outboxBlockers = fixture.ReadOutboxSchemaBlockers();

        Assert.Contains(outboxBlockers, blocker => blocker.Contains("new_caredeliveryoutbox", StringComparison.Ordinal));
        Assert.Equal(4, fixture.MetadataReads);
        Assert.Equal(0, fixture.Writes);
        Assert.Equal(0, fixture.DataRowReads);
    }

    /// <summary>建立路徑在 outbox key 或週快照版本欄缺失時於業務列 I/O 前停止。</summary>
    [Theory]
    [InlineData("outbox", "new_caredeliveryoutbox")]
    [InlineData("weekly", "new_gs2weeklysnapshot.new_version")]
    public async Task CreateAsync_MissingDeliveryStructureRefusesBeforeBusinessRows(string missing, string expected)
    {
        var fixture = new Fixture(includeOperationKey: true, createMode: "success",
            outboxKeyActive: missing != "outbox", weeklySnapshotMismatch: missing == "weekly" ? "weekly-version" : null);

        var error = await Assert.ThrowsAsync<D365CareTaskTransactionsUnavailableException>(
            () => fixture.Adapter.CreateAsync(CreateCommand(), default));

        Assert.Contains(error.Blockers, blocker => blocker.Contains(expected, StringComparison.Ordinal));
        Assert.Equal(5, fixture.MetadataReads);
        Assert.Equal(0, fixture.DataRowReads);
        Assert.Equal(0, fixture.Writes);
        Assert.Equal(1, fixture.LeaseDisposals);
        Assert.Equal(1, fixture.LeaseFaults);
    }

    /// <summary>暫定原操作欄及 Active 鍵齊備仍須逐項拒絕四個寫入，因現任角色與 F4 原子接點尚未定義。</summary>
    [Theory]
    [InlineData("create")]
    [InlineData("result")]
    [InlineData("escalate")]
    [InlineData("autoclose")]
    public async Task TemporaryOperationKey_StillFailsClosedBeforeRows(string operation)
    {
        var fixture = new Fixture(includeOperationKey: true);

        var error = await Assert.ThrowsAsync<D365CareTaskTransactionsUnavailableException>(() => operation switch
        {
            "create" => fixture.Adapter.CreateAsync(CreateCommand(), default),
            "result" => fixture.Adapter.RecordResultAsync(ResultCommand(), default),
            "escalate" => fixture.Adapter.EscalateAsync(EscalationCommand(), default),
            "autoclose" => fixture.Adapter.AutoCloseAsync(AutoCloseCommand(), default),
            _ => throw new InvalidOperationException("Unknown test operation.")
        });

        Assert.Equal(operation switch
        {
            "create" => nameof(ICareTaskTransactions.CreateAsync),
            "result" => nameof(ICareTaskTransactions.RecordResultAsync),
            "escalate" => nameof(ICareTaskTransactions.EscalateAsync),
            _ => nameof(ICareTaskTransactions.AutoCloseAsync)
        }, error.Operation);
        Assert.DoesNotContain(error.Blockers, reason => reason.Contains("new_originalgroupid", StringComparison.Ordinal));
        Assert.Contains("現任角色", string.Join(" ", error.Blockers), StringComparison.Ordinal);
        if (operation is "create" or "escalate")
            Assert.Contains("同交易 outbox", string.Join(" ", error.Blockers), StringComparison.Ordinal);
        if (operation == "autoclose")
            Assert.Contains("OccurredAt", string.Join(" ", error.Blockers), StringComparison.Ordinal);
        fixture.AssertMetadataOnlyAndReleased(1);
    }

    /// <summary>原小組指向錯誤、級聯刪除、反序鍵或選填操作欄皆會破壞對帳。要求明列對應缺項，且不借用第二份租約。</summary>
    [Theory]
    [InlineData("target", "new_caretask.new_originalgroupid")]
    [InlineData("cascade", "new_caretask.new_originalgroupid relationship")]
    [InlineData("order", "new_ak_carelog_operation")]
    [InlineData("optional", "new_carelog.new_operationid")]
    public async Task OperationShapeDrift_StopsBeforeRows(string mismatch, string expected)
    {
        var fixture = new Fixture(includeOperationKey: true, mismatch: mismatch);
        var error = await Assert.ThrowsAsync<D365CareTaskTransactionsUnavailableException>(
            () => fixture.Adapter.RecordResultAsync(ResultCommand(), default));

        Assert.Contains(expected, string.Join(" ", error.Blockers), StringComparison.Ordinal);
        fixture.AssertMetadataOnlyAndReleased(1);
    }

    /// <summary>未完成索引仍是 schema blocker；讀取中繼資料不會執行 Retrieve／Create／Update 或原子交易。</summary>
    [Fact]
    public async Task TemporaryOperationKeyWithoutActiveIndex_RefusesBeforeAnyDataRowIo()
    {
        var fixture = new Fixture(includeOperationKey: true, operationKeyActive: false);

        var error = await Assert.ThrowsAsync<D365CareTaskTransactionsUnavailableException>(
            () => fixture.Adapter.RecordResultAsync(ResultCommand(), default));

        Assert.Contains("new_ak_carelog_operation", string.Join(" ", error.Blockers), StringComparison.Ordinal);
        fixture.AssertMetadataOnlyAndReleased(1);
    }

    /// <summary>WhoAmI 回傳異組織時，拒絕在任何 Care metadata 或資料列查詢前停止。</summary>
    [Fact]
    public async Task WrongWhoAmIOrganization_StopsBeforeMetadataOrDataRows()
    {
        var fixture = new Fixture(includeOperationKey: true, wrongOrganization: true);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Adapter.AutoCloseAsync(AutoCloseCommand(), default));

        Assert.Equal(0, fixture.MetadataReads);
        Assert.Equal(0, fixture.DataRowReads);
        Assert.Equal(0, fixture.Writes);
        Assert.Equal(1, fixture.LeaseDisposals);
        Assert.Equal(1, fixture.LeaseFaults);
    }

    /// <summary>adapter 建立時即拒絕非 goodshepherd20 部署，不能等到查詢時才切換組織。</summary>
    [Fact]
    public void WrongDeploymentOrganization_RejectsAdapterConstruction()
    {
        var manager = Mock.Of<IDataverseConnectionManager>();
        var deployment = new SchedulingOptions("GoodShepherd2", Guid.NewGuid(),
            "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true");

        Assert.Throws<InvalidOperationException>(() => new D365CareTaskTransactions(manager, deployment));
    }

    /// <summary>建立含正式已發布欄型及 CR-B-012 候選鍵的有效純值建立命令。</summary>
    private static CareTaskCreate CreateCommand()
    {
        var scope = new AttendanceScope(Organization, Church);
        var key = new CareTaskKey(scope, Contact, CareTaskReason.ConsecutiveAbsences, TriggerWeek);
        var recipient = new CareWorker(scope, Group, Leader, CareWorkerRole.GroupLeader);
        var delivery = new CareDeliveryIntent(DeterministicGuid.Create("Gs2.Care.Delivery.v1", key.GetTaskId(),
            (int)CareEscalationLevel.Group), key.GetTaskId(), CareEscalationLevel.Group, recipient);
        return new CareTaskCreate(key, Now, Now.AddDays(7), delivery);
    }

    /// <summary>注入回覆遺失、缺半筆、錯路由、跨教會與重複事件。只有完整原案可對帳，交易最多一次。</summary>
    [Theory]
    [InlineData("success")]
    [InlineData("lost")]
    [InlineData("missing")]
    [InlineData("task-only")]
    [InlineData("event-only")]
    [InlineData("foreign")]
    [InlineData("route")]
    [InlineData("duplicate")]
    public async Task CreateTransaction_ReconcilesBothRowsBeforeRetry(string mode)
    {
        var fixture = new Fixture(true, createMode: mode);
        var command = CreateCommand();
        if (mode == "missing")
            await Assert.ThrowsAsync<TimeoutException>(() => fixture.Adapter.CreateAsync(command, default));
        else if (mode is "success" or "lost")
        {
            var result = await fixture.Adapter.CreateAsync(command, default);
            Assert.Equal(mode == "lost" ? CareMutationResult.AlreadyApplied : CareMutationResult.Applied, result);
            Assert.Equal(CareMutationResult.AlreadyApplied, await fixture.Adapter.CreateAsync(command, default));
        }
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Adapter.CreateAsync(command, default));

        Assert.Equal(1, fixture.Writes);
        Assert.Equal(mode == "lost" ? 3 : 2, fixture.LeaseDisposals);
        Assert.Equal(mode != "success", fixture.LeaseFaults > 0);
    }

    /// <summary>固定教會及原路由，四個互異權威列以原版次條件更新，週快照另帶 D19 來源版次。</summary>
    private static CareCreationAuthority ReadCreation(IOrganizationService service, CareTaskCreate command)
    {
        const string version = "0000000000000000042";
        var kinds = new[] { D365CareFenceKind.ContactPastoralGroup, D365CareFenceKind.GroupLeaderAssignment,
            D365CareFenceKind.CareFeaturePermission, D365CareFenceKind.WeeklySnapshotVersion };
        var fences = kinds.Select(kind =>
        {
            var row = new Entity(D365CareTransactionCandidates.FenceTable, Guid.NewGuid())
            {
                RowVersion = "1",
                ["new_tenantid"] = new EntityReference("account", Church),
                ["new_fenceepoch"] = version,
                ["new_lastvalidatedon"] = Now.UtcDateTime
            };
            if (kind == D365CareFenceKind.WeeklySnapshotVersion)
                row["new_sourceversion"] = version;
            return new D365CareAuthorityFence(kind, new UpdateRequest
            {
                Target = row, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        }).ToArray();
        return new CareCreationAuthority(Group, "1234567890", "liff-test-123", version, fences);
    }

    /// <summary>建立一筆版次及執行者均自洽的結果命令，避免測試只覆蓋輸入格式錯誤。</summary>
    private static CareResultWrite ResultCommand()
    {
        var task = ExpectedTask();
        var operation = Guid.Parse("8dd3bb79-0250-4120-90c0-650d81362868");
        return new CareResultWrite(task, new CareWorker(task.Key.Scope, Group, Leader, CareWorkerRole.GroupLeader),
            D365CareTransactionCandidates.CreateCareLogId(task.Id, operation), CareResultCode.Contacted, false, Now)
        {
            OperationId = operation
        };
    }

    /// <summary>模擬遺失原操作鍵或沿用別筆日誌，要求在借用 SDK 前拒絕，避免錯誤重送污染稽核。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResultIdentityMismatch_RejectsBeforeLease(bool missing)
    {
        var fixture = new Fixture(includeOperationKey: true);
        var command = ResultCommand() with { OperationId = missing ? Guid.Empty : Guid.NewGuid() };

        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Adapter.RecordResultAsync(command, default));

        fixture.AssertMetadataOnlyAndReleased(0);
    }

    /// <summary>注入回覆遺失、缺收據、錯教會及重複列，驗證只送一次，離開故障租約後才可查回。</summary>
    [Theory]
    [InlineData("success")]
    [InlineData("lost")]
    [InlineData("missing")]
    [InlineData("foreign")]
    [InlineData("duplicate")]
    public async Task ResultTransaction_UsesOriginalKeyAndDrains(string mode)
    {
        var fixture = new Fixture(true, resultMode: mode);
        var command = ResultCommand();
        if (mode == "missing")
            await Assert.ThrowsAsync<TimeoutException>(() => fixture.Adapter.RecordResultAsync(command, default));
        else if (mode is "foreign" or "duplicate")
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Adapter.RecordResultAsync(command, default));
        else
        {
            var result = await fixture.Adapter.RecordResultAsync(command, default);
            Assert.Equal(mode == "success" ? CareMutationResult.Applied : CareMutationResult.AlreadyApplied, result);
            Assert.Equal(CareMutationResult.AlreadyApplied, await fixture.Adapter.RecordResultAsync(command, default));
        }

        Assert.Equal(1, fixture.Writes);
        Assert.Equal(mode == "lost" ? 3 : 2, fixture.LeaseDisposals);
        Assert.True(fixture.LeaseFaults >= (mode == "success" ? 0 : 1));
    }

    /// <summary>只為離線交易產生三個互異的合成權威版本，避免真實連線與跨案例共用候選。</summary>
    private static D365CareAuthorityFence[] ReadFences(IOrganizationService service, CareResultWrite command)
    {
        var kinds = new[] { D365CareFenceKind.ContactPastoralGroup, D365CareFenceKind.ActorChannelBinding,
            D365CareFenceKind.CareFeaturePermission };
        return kinds.Select(kind => new D365CareAuthorityFence(kind, new UpdateRequest
        {
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
            Target = new Entity(D365CareTransactionCandidates.FenceTable, Guid.NewGuid())
            {
                RowVersion = "1",
                ["new_tenantid"] = new EntityReference("account", Church),
                ["new_fenceepoch"] = "0000000000000000001",
                ["new_lastvalidatedon"] = command.NowUtc.UtcDateTime
            }
        })).ToArray();
    }

    /// <summary>建立同一任務向區長升級的純值指令。</summary>
    private static CareEscalationWrite EscalationCommand()
    {
        var task = ExpectedTask();
        var recipient = new CareWorker(task.Key.Scope, Group, Guid.Parse("a0d7f9b0-a5f5-4ef6-a966-c89506e45dc5"), CareWorkerRole.AreaLeader);
        var delivery = new CareDeliveryIntent(Guid.NewGuid(), task.Id, CareEscalationLevel.Area, recipient);
        return new CareEscalationWrite(task, Now, Now.AddDays(7), delivery);
    }

    /// <summary>建立一筆同 Contact 同教會的正式出席投影；實際 occurrence 仍須由交易端重讀。</summary>
    private static CareAutoCloseWrite AutoCloseCommand()
    {
        var task = ExpectedTask();
        var record = new AttendanceRecord(Guid.Parse("739939f0-c64d-46c6-8e2c-7967a930fb9f"), task.Key.Scope,
            Contact, null, AttendanceMeeting.Sunday, TriggerWeek, Now);
        return new CareAutoCloseWrite(task, new CareConfirmedAttendance(record, Now.AddMinutes(-5)));
    }

    /// <summary>提供 Core 驗證可接受的固定任務版次與期限。</summary>
    private static CareTaskSnapshot ExpectedTask()
    {
        var key = new CareTaskKey(new AttendanceScope(Organization, Church), Contact,
            CareTaskReason.ConsecutiveAbsences, TriggerWeek);
        return new CareTaskSnapshot(key.GetTaskId(), key, Group, Leader, CareTaskStatus.Pending,
            CareEscalationLevel.Group, Now.AddDays(-1), Now.AddDays(6), 7);
    }

    /// <summary>F8 呼叫時先前租約必須已歸還，拒絕不得查任務，讀取後撤權不得將候選當成合法零筆。</summary>
    [Theory]
    [InlineData("deny")]
    [InlineData("revoke")]
    [InlineData("empty")]
    [InlineData("cancel")]
    public async Task AssignedList_RevalidatesScopeAndDrainsLeases(string mode)
    {
        var fixture = new Fixture(true);
        using var cancellation = new CancellationTokenSource();
        var operations = fixture.CreateListReader(mode, cancellation);
        var actor = new LiffActor(Leader, Church, Array.Empty<string>());
        var read = operations.ReadAssignedAsync(actor, 20, cancellation.Token);
        if (mode == "cancel") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        else if (mode == "empty") Assert.Empty((await read)!);
        else Assert.Null(await read);
        Assert.Equal(mode == "deny" ? 1 : 2, fixture.LeaseDisposals);
        Assert.Equal(mode == "deny" ? 0 : 1, fixture.DataRowReads);
        Assert.Equal(0, fixture.Writes);
    }

    /// <summary>原任務重送必須唯讀對帳，撤權與版本不符不得送出交易，授權同版才交給 Core 一次。</summary>
    [Theory]
    [InlineData("submit")]
    [InlineData("replay")]
    [InlineData("stale")]
    [InlineData("deny")]
    public async Task AssignedResult_ReconcilesOriginalBeforeWriting(string mode)
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = new Fixture(true);
        var row = D365CareAssignedReaderTests.CreateRow(new AttendanceScope(Organization, Church), Leader, Group, Guid.NewGuid());
        var decision = new CareOperationDecision(row.Id, mode is "replay" or "stale" ? 41 : 42,
            CareResultCode.Contacted, true, Guid.NewGuid());
        var transactions = new Mock<ICareTaskTransactions>(MockBehavior.Strict);
        transactions.Setup(value => value.RecordResultAsync(It.IsAny<CareResultWrite>(), cancellation.Token))
            .Returns<CareResultWrite, CancellationToken>((command, _) =>
            {
                Assert.Equal(42, command.Expected.Version);
                Assert.Equal(decision.OperationId, command.OperationId);
                Assert.Equal(Leader, command.Actor.ContactId);
                Assert.Equal(row.Id, command.Expected.Id);
                return Task.FromResult(CareMutationResult.Applied);
            });
        var clock = Mock.Of<IChurchClock>(value => value.UtcNow == Now);
        var reader = fixture.CreateListReader(mode, cancellation, row, decision, new CareTaskService(clock, transactions.Object));
        var result = await reader.RecordResultAsync(new LiffActor(Leader, Church, []), decision, cancellation.Token);
        Assert.Equal(mode switch
        {
            "stale" => CareOperationResult.VersionConflict,
            "deny" => CareOperationResult.Forbidden,
            _ => CareOperationResult.RecordedOrExisting
        }, result);
        Assert.Equal(mode == "submit" ? 1 : 0, transactions.Invocations.Count);
        Assert.Equal(mode == "deny" ? 1 : mode == "submit" ? 2 : 3, fixture.LeaseDisposals);
    }

    /// <summary>測試 fixture 私有擁有合成 SDK 和單次 lease，未知讀寫一律計數並拒絕。</summary>
    private sealed class Fixture
    {
        private readonly Mock<IOrganizationService> service = new(MockBehavior.Strict);

        internal Fixture(bool includeOperationKey, bool operationKeyActive = true, bool wrongOrganization = false,
            string? mismatch = null, string? resultMode = null, string? createMode = null,
            bool outboxKeyActive = true, string? weeklySnapshotMismatch = null)
        {
            var task = CreateTaskMetadata();
            var node = new EntityMetadata { LogicalName = "new_pastoralnode" };
            Set(node, nameof(EntityMetadata.OneToManyRelationships), new[]
            {
                new OneToManyRelationshipMetadata
                {
                    ReferencingEntity = "new_caretask",
                    ReferencingAttribute = "new_originalgroupid",
                    CascadeConfiguration = new CascadeConfiguration
                    {
                        Delete = mismatch == "cascade" ? CascadeType.Cascade : CascadeType.Restrict,
                        Merge = CascadeType.NoCascade
                    }
                }
            });
            if (mismatch == "target")
                task.Attributes.OfType<LookupAttributeMetadata>().Single(field =>
                    field.LogicalName == "new_originalgroupid").Targets = ["contact"];
            var log = CreateCareLogMetadata(includeOperationKey, operationKeyActive);
            if (mismatch == "order")
                log.Keys.Single().KeyAttributes = ["new_tenantid", "new_operationid"];
            if (mismatch == "optional")
                log.Attributes.Single(field => field.LogicalName == "new_operationid").RequiredLevel =
                    new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None);
            Entity? receipt = null;
            Entity? createdTask = null;
            var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
            manager.Setup(value => value.Acquire(It.IsAny<CancellationToken>())).Returns(() =>
            {
                var lease = new Mock<IClientLease>(MockBehavior.Strict);
                lease.SetupGet(value => value.Service).Returns(service.Object);
                lease.Setup(value => value.MarkFaulted()).Callback(() => LeaseFaults++);
                lease.Setup(value => value.Dispose()).Callback(() => LeaseDisposals++);
                return lease.Object;
            });

            service.Setup(value => value.Execute(It.IsAny<OrganizationRequest>())).Returns<OrganizationRequest>(request =>
            {
                if (request is WhoAmIRequest)
                {
                    var identity = new WhoAmIResponse();
                    identity.Results["OrganizationId"] = wrongOrganization ? Guid.NewGuid() : Organization;
                    identity.Results["UserId"] = Guid.NewGuid();
                    identity.Results["BusinessUnitId"] = Guid.NewGuid();
                    return identity;
                }

                if (request is RetrieveEntityRequest read)
                {
                    MetadataReads++;
                    Assert.False(read.RetrieveAsIfPublished);
                    var response = new RetrieveEntityResponse();
                    response.Results["EntityMetadata"] = read.LogicalName switch
                    {
                        "new_pastoralnode" when read.EntityFilters.HasFlag(EntityFilters.Relationships) => node,
                        "new_caretask" => task,
                        "new_carelog" => log,
                        "new_caredeliveryoutbox" => CareSchemaCapabilityTests.Fixture.OutboxMetadata(true,
                            outboxKeyActive ? null : "outbox-key"),
                        "new_gs2weeklysnapshot" => CareSchemaCapabilityTests.Fixture.WeeklySnapshotMetadata(weeklySnapshotMismatch),
                        _ => throw new InvalidOperationException("Unexpected entity metadata request.")
                    };
                    return response;
                }

                Writes++;
                if (createMode != null && request is ExecuteTransactionRequest creation)
                {
                    Assert.Equal(6, creation.Requests.Count);
                    Assert.All(creation.Requests.Take(4), item => Assert.IsType<UpdateRequest>(item));
                    createdTask = Assert.IsType<CreateRequest>(creation.Requests[4]).Target;
                    receipt = Assert.IsType<CreateRequest>(creation.Requests[5]).Target;
                    Assert.Equal("new_caretask", createdTask.LogicalName);
                    Assert.Equal("new_caredeliveryoutbox", receipt.LogicalName);
                    Assert.Equal(createdTask.Id, receipt.GetAttributeValue<EntityReference>("new_caretaskid").Id);
                    if (createMode == "success") return new ExecuteTransactionResponse();
                    throw new TimeoutException();
                }
                if (resultMode != null && request is ExecuteTransactionRequest transaction)
                {
                    Assert.Equal(5, transaction.Requests.Count);
                    var update = Assert.IsType<UpdateRequest>(transaction.Requests[3]);
                    Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                    Assert.Equal("7", update.Target.RowVersion);
                    receipt = Assert.IsType<CreateRequest>(transaction.Requests[4]).Target;
                    Assert.Equal(ResultCommand().LogId, receipt.Id);
                    if (resultMode == "success")
                        return new ExecuteTransactionResponse();
                    throw new TimeoutException();
                }
                throw new InvalidOperationException("Schema gate tests forbid all D365 writes.");
            });
            service.Setup(value => value.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
                .Returns<string, Guid, ColumnSet>((_, _, _) => { DataRowReads++; throw new InvalidOperationException("Data-row Retrieve is forbidden."); });
            service.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>()))
                .Returns<QueryBase>(_ => { DataRowReads++; throw new InvalidOperationException("Data-row RetrieveMultiple is forbidden."); });

            if (resultMode != null)
                service.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(query =>
                {
                    var lookup = Assert.IsType<QueryExpression>(query);
                    Assert.Equal("new_carelog", lookup.EntityName);
                    Assert.Equal(2, lookup.TopCount);
                    Assert.Contains(lookup.Criteria.Conditions, c => c.AttributeName == "new_tenantid" && Equals(c.Values.Single(), Church));
                    Assert.Contains(lookup.Criteria.Conditions, c => c.AttributeName == "new_operationid" &&
                        Equals(c.Values.Single(), ResultCommand().OperationId.ToString("D")));
                    var rows = new EntityCollection();
                    if (receipt == null)
                        return rows;
                    Assert.True(LeaseDisposals > 0);
                    if (resultMode == "foreign")
                        receipt["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
                    if (resultMode != "missing")
                        rows.Entities.Add(receipt);
                    if (resultMode == "duplicate")
                        rows.Entities.Add(receipt);
                    return rows;
                });

            if (createMode != null)
                service.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
                {
                    var query = Assert.IsType<QueryExpression>(request);
                    Assert.Equal(2, query.TopCount);
                    Assert.Contains(query.Criteria.Conditions, c => c.AttributeName == "new_tenantid" && Equals(c.Values.Single(), Church));
                    var rows = new EntityCollection();
                    if (receipt == null || createMode == "missing") return rows;
                    Assert.True(LeaseDisposals > 0);
                    if (query.EntityName == "new_caretask")
                    {
                        if (createMode != "event-only") rows.Entities.Add(createdTask!);
                        return rows;
                    }
                    Assert.Equal("new_caredeliveryoutbox", query.EntityName);
                    if (createMode == "foreign") receipt["new_tenantid"] = new EntityReference("account", Guid.NewGuid());
                    if (createMode == "route") receipt["new_channelkey"] = "9876543210";
                    if (createMode != "task-only") rows.Entities.Add(receipt);
                    if (createMode == "duplicate") rows.Entities.Add(receipt);
                    return rows;
                });

            Manager = manager.Object;
            Adapter = new D365CareTaskTransactions(manager.Object,
                new SchedulingOptions("GoodShepherd2", Organization,
                    "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true"), resultMode == null ? null : ReadFences,
                createMode == null ? null : ReadCreation);
        }

        private IDataverseConnectionManager Manager { get; }

        /// <summary>沿用同一組正式形狀的合成 metadata，限定查詢本人與教會，注入讀回後撤權及取消。</summary>
        internal D365CareOperations CreateListReader(string mode, CancellationTokenSource cancellation,
            Entity? task = null, CareOperationDecision decision = default, CareTaskService? tasks = null)
        {
            service.Setup(value => value.Retrieve("account", Church, It.IsAny<ColumnSet>()))
                .Returns(new Entity("account", Church)
                {
                    ["new_product"] = "GoodShepherd2",
                    ["statecode"] = new OptionSetValue(0),
                    ["new_istenant"] = new OptionSetValue(100000001),
                    ["new_istesttenant"] = new OptionSetValue(100000001)
                });
            service.Setup(value => value.RetrieveMultiple(It.IsAny<QueryBase>())).Returns<QueryBase>(request =>
            {
                DataRowReads++;
                var query = Assert.IsType<QueryExpression>(request);
                if (query.EntityName == "new_carelog")
                {
                    Assert.Equal(decision.OperationId.ToString("D"),
                        query.Criteria.Conditions.Single(c => c.AttributeName == "new_operationid").Values.Single());
                    if (mode != "replay") return new EntityCollection();
                    var id = D365CareTransactionCandidates.CreateCareLogId(decision.TaskId, decision.OperationId);
                    var receipt = new Entity("new_carelog", id)
                    {
                        ["new_name"] = $"Gs2Care:v1:{id:D}:0000000000000000041:1",
                        ["new_operationid"] = decision.OperationId.ToString("D"),
                        ["new_tenantid"] = new EntityReference("account", Church),
                        ["new_actorcontactid"] = new EntityReference("contact", Leader),
                        ["new_caretaskid"] = new EntityReference("new_caretask", decision.TaskId),
                        ["new_resultcode"] = new OptionSetValue((int)decision.Code),
                        ["new_loggedon"] = Now.UtcDateTime
                    };
                    return new EntityCollection { Entities = { receipt } };
                }
                Assert.Equal("new_caretask", query.EntityName);
                Assert.Equal(task == null ? 21 : 2, query.TopCount);
                Assert.Equal(Church, query.Criteria.Conditions.Single(c => c.AttributeName == "new_tenantid").Values.Single());
                Assert.Equal(Leader, query.Criteria.Conditions.Single(c => c.AttributeName == "new_assigneecontactid").Values.Single());
                Assert.All(query.LinkEntities, link => Assert.Equal(JoinOperator.LeftOuter, link.JoinOperator));
                if (task != null) return new EntityCollection { Entities = { task } };
                if (mode == "cancel") cancellation.Cancel();
                return new EntityCollection();
            });
            var groups = new Mock<IAccessGroupSource>(MockBehavior.Strict);
            var actor = new Actor(Leader, Church, "GoodShepherd2");
            groups.Setup(value => value.Read(service.Object, actor, cancellation.Token))
                .Returns(() => mode == "revoke" && DataRowReads != 0 ? null :
                    new AccessGroupSnapshot(Leader, Church, actor.Product, Group, [new AccessGroupNode(Group, Church, null)]));
            var access = new Mock<IAccessPolicy>(MockBehavior.Strict);
            access.Setup(value => value.AuthorizeAsync(actor, "new_caretask", task == null ? AccessOperation.Read : AccessOperation.Update,
                new DataScope(Church, null, Group), cancellation.Token)).Returns(() =>
            {
                Assert.Equal(1, LeaseDisposals);
                return Task.FromResult(new AccessDecision(mode != "deny", ScopeLevel.Group, "test"));
            });
            return new D365CareOperations(Manager, new SchedulingOptions("GoodShepherd2", Organization,
                "Server=unused;Database=Synthetic;Integrated Security=true;Encrypt=true"), access.Object, groups.Object, tasks);
        }

        internal D365CareTaskTransactions Adapter { get; }
        internal int MetadataReads { get; private set; }
        internal int DataRowReads { get; private set; }
        internal int Writes { get; private set; }
        internal int LeaseDisposals { get; private set; }
        internal int LeaseFaults { get; private set; }

        /// <summary>只以合成 SDK 讀取任務與日誌結構，不建立租約或觸碰資料列。</summary>
        internal IReadOnlyList<string> ReadCoreSchemaReadiness() =>
            D365CareTaskTransactions.ReadCoreSchemaReadiness(service.Object);

        /// <summary>只以合成 SDK 讀取派送 outbox 結構，與任務清單／結果欄位分開。</summary>
        internal IReadOnlyList<string> ReadOutboxSchemaBlockers() =>
            D365CareSchemaCapability.ReadOutboxSchemaBlockers(service.Object);

        /// <summary>嚴格斷言三表 metadata 恰讀一次，所有資料列 I/O 為零，且借用 lease 已釋放。</summary>
        internal void AssertMetadataOnlyAndReleased(int leaseCount)
        {
            Assert.Equal(3 * leaseCount, MetadataReads);
            Assert.Equal(0, DataRowReads);
            Assert.Equal(0, Writes);
            Assert.Equal(leaseCount, LeaseDisposals);
            Assert.Equal(0, LeaseFaults);
        }

        /// <summary>合成 G5-0 任務欄位、正式主鍵、versionnumber、樂觀並行及目前 Active 去重鍵。</summary>
        private static EntityMetadata CreateTaskMetadata()
        {
            var metadata = new EntityMetadata { LogicalName = "new_caretask" };
            Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), "new_caretaskid");
            Set(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
            Set(metadata, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = "new_caretaskid" },
                new BigIntAttributeMetadata { LogicalName = "versionnumber" },
                new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 },
                new LookupAttributeMetadata { LogicalName = "new_tenantid" },
                new LookupAttributeMetadata { LogicalName = "new_contactid" },
                new PicklistAttributeMetadata { LogicalName = "new_reason" },
                new StringAttributeMetadata { LogicalName = "new_triggerweek", MaxLength = 8 },
                new LookupAttributeMetadata { LogicalName = "new_assigneecontactid" },
                new LookupAttributeMetadata
                {
                    LogicalName = "new_originalgroupid", Targets = ["new_pastoralnode"],
                    RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None)
                },
                new DateTimeAttributeMetadata { LogicalName = "new_dueon" },
                new PicklistAttributeMetadata { LogicalName = "new_taskstatus" },
                new PicklistAttributeMetadata { LogicalName = "new_resultcode" },
                new IntegerAttributeMetadata { LogicalName = "new_escalationlevel" }
            });
            Set(metadata, nameof(EntityMetadata.Keys), new[]
            {
                Key("new_ak_caretask", "new_contactid", "new_reason", "new_tenantid", "new_triggerweek")
            });
            return metadata;
        }

        /// <summary>合成現有 CareLog 欄位及 CR-B-012 暫定原操作欄／Active key。</summary>
        private static EntityMetadata CreateCareLogMetadata(bool includeOperationKey, bool operationKeyActive)
        {
            var metadata = new EntityMetadata { LogicalName = "new_carelog" };
            Set(metadata, nameof(EntityMetadata.PrimaryIdAttribute), "new_carelogid");
            Set(metadata, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
            var fields = new AttributeMetadata[]
            {
                new UniqueIdentifierAttributeMetadata { LogicalName = "new_carelogid" },
                new BigIntAttributeMetadata { LogicalName = "versionnumber" },
                new StringAttributeMetadata { LogicalName = "new_name", MaxLength = 100 },
                new LookupAttributeMetadata { LogicalName = "new_tenantid" },
                new LookupAttributeMetadata { LogicalName = "new_caretaskid" },
                new LookupAttributeMetadata { LogicalName = "new_actorcontactid" },
                new DateTimeAttributeMetadata { LogicalName = "new_loggedon" },
                new PicklistAttributeMetadata { LogicalName = "new_resultcode" }
            };
            if (includeOperationKey)
                fields = fields.Append(new StringAttributeMetadata
                {
                    LogicalName = "new_operationid", MaxLength = 36,
                    RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired)
                }).ToArray();
            Set(metadata, nameof(EntityMetadata.Attributes), fields);
            if (includeOperationKey)
            {
                var key = Key("new_ak_carelog_operation", "new_operationid", "new_tenantid");
                if (!operationKeyActive)
                    Set(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.InProgress);
                Set(metadata, nameof(EntityMetadata.Keys), new[] { key });
            }
            return metadata;
        }

        /// <summary>建立唯一鍵候選，並用私有 SDK setter 模擬平台回讀的索引生命週期。</summary>
        private static EntityKeyMetadata Key(string logicalName, params string[] attributes)
        {
            var key = new EntityKeyMetadata { LogicalName = logicalName, KeyAttributes = attributes };
            Set(key, nameof(EntityKeyMetadata.EntityKeyIndexStatus), EntityKeyIndexStatus.Active);
            return key;
        }

        /// <summary>以反射設定 SDK metadata 唯讀屬性，不依賴外部 Dataverse 連線或測試環境寫入。</summary>
        private static void Set(object target, string propertyName, object value) =>
            target.GetType().GetProperty(propertyName)!.SetValue(target, value);
    }
}
