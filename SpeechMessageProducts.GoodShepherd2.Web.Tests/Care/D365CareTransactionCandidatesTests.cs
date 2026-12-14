/*
檔案整體說明
派送意圖以 CR-B-015 的局部選項碼組裝，與原任務整數層級分別驗證。
目的與定位：保護 G2-3 暫定交易候選的 CareTask／CareLog CAS、OperationId 冪等、權限 fencing 與 F4 durable outbox。
主要功能與流程：使用純值 Care 命令及合成 SDK requests 驗證一筆 Create＋outbox 交易、一筆 task CAS＋CareLog 交易，
並以記憶體交易模擬器注入 fence 版本衝突與 outbox 建立故障。斷言確認穩定列鍵、原操作內容比對及整筆 rollback。
使用邊界與維護：測試不連 D365、SQL、LINE 或 F4，也不代表 Published schema 或 Dataverse transaction 已驗收。
每案建立獨立 fixture；模擬器複製候選狀態，全部 request 成功才發布，例外則丟棄區域副本。無共享 actor、租約或背景工作。
*/
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessageProducts.GoodShepherd.Core.CareTasks;
using SpeechMessageProducts.GoodShepherd.Core.CheckIn;
using SpeechMessageProducts.GoodShepherd.Core.Rules;
using SpeechMessageProducts.GoodShepherd2.Web.Care;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Care;

/// <summary>以合成 SDK request 與故障注入檢查 Care transaction 候選。</summary>
public sealed class D365CareTransactionCandidatesTests
{
    private static readonly Guid Organization = D365CareSchemaCapability.GoodsShepherd20Organization;
    private static readonly Guid Church = Guid.Parse("b25ff30f-58bb-4d40-a92d-4537a84a8493");
    private static readonly Guid Contact = Guid.Parse("c1435d46-32d9-41e6-a8b2-135796442925");
    private static readonly Guid Group = Guid.Parse("021d56b6-030b-47e0-af80-0cc5f196cc9f");
    private static readonly Guid Leader = Guid.Parse("014ac4a1-e522-4784-89bb-41b01720daeb");
    private static readonly Guid Node = Guid.Parse("16e43d47-8171-4a15-a764-d05020bc3149");
    private static readonly DateTime Week = new(2026, 12, 6, 0, 0, 0, DateTimeKind.Unspecified);
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly D365CareFenceKind[] CreateKinds = [D365CareFenceKind.ContactPastoralGroup, D365CareFenceKind.GroupLeaderAssignment, D365CareFenceKind.CareFeaturePermission, D365CareFenceKind.WeeklySnapshotVersion];
    private static readonly D365CareFenceKind[] ResultKinds = [D365CareFenceKind.ContactPastoralGroup, D365CareFenceKind.ActorChannelBinding, D365CareFenceKind.CareFeaturePermission];

    /// <summary>任務 Create 與 F4 原事件 outbox 必須跟所有不同的權限 fences 同在一筆交易。</summary>
    [Fact]
    public void CreateCandidate_PlacesTaskAndOutboxAfterEveryFence()
    {
        var candidate = CreateValue();
        var tx = D365CareTransactionCandidates.BuildCreate(candidate, Fences(CreateKinds), TaskCreate(candidate), OutboxCreate(candidate));
        Assert.Equal(6, tx.Requests.Count);
        Assert.All(tx.Requests.Take(4), request => Assert.IsType<UpdateRequest>(request));
        Assert.Equal(D365CareTransactionCandidates.TaskTable, Assert.IsType<CreateRequest>(tx.Requests[4]).Target.LogicalName);
        var outbox = Assert.IsType<CreateRequest>(tx.Requests[5]).Target;
        Assert.Equal(candidate.Command.Delivery.Id.ToString("D"), outbox.GetAttributeValue<string>("new_eventid"));
        Assert.Equal(D365CareTransactionCandidates.CreateOutboxId(candidate.Command.Key.Scope, candidate.Command.Delivery.Id), outbox.Id);
    }

    /// <summary>任一授權類別缺少或重複使用同一列時不產生交易候選。</summary>
    [Fact]
    public void CreateCandidate_RejectsMissingOrAliasedFence()
    {
        var candidate = CreateValue();
        var fences = Fences(CreateKinds);
        Assert.Throws<InvalidOperationException>(() => D365CareTransactionCandidates.BuildCreate(candidate,
            fences.Take(2).ToArray(), TaskCreate(candidate), OutboxCreate(candidate)));
        var aliased = fences.Select(fence => new D365CareAuthorityFence(fence.Kind, FenceUpdate(fences[0].Request.Target.Id, fence.Kind))).ToArray();
        Assert.Throws<InvalidOperationException>(() => D365CareTransactionCandidates.BuildCreate(candidate,
            aliased, TaskCreate(candidate), OutboxCreate(candidate)));
    }

    /// <summary>未核定 fence 候選只接受固定 String(19) 正 Int64；舊 BigInt、短值、零與溢位都拒絕交易。</summary>
    [Theory]
    [InlineData("legacy-bigint")]
    [InlineData("short")]
    [InlineData("zero")]
    [InlineData("overflow")]
    public void CreateCandidate_RejectsInvalidFenceEpochShape(string mismatch)
    {
        var candidate = CreateValue();
        var fences = Fences(CreateKinds);
        var target = fences[0].Request.Target;
        target["new_fenceepoch"] = mismatch switch
        {
            "legacy-bigint" => 1L,
            "short" => "1",
            "zero" => "0000000000000000000",
            "overflow" => "9223372036854775808",
            _ => throw new ArgumentOutOfRangeException(nameof(mismatch))
        };

        Assert.Throws<InvalidOperationException>(() => D365CareTransactionCandidates.BuildCreate(candidate,
            fences, TaskCreate(candidate), OutboxCreate(candidate)));
    }

    /// <summary>結果寫入要求原 task RowVersion CAS 並在同一交易建立原 OperationId CareLog。</summary>
    [Fact]
    public void ResultCandidate_UsesTaskCasAndStableOperationKey()
    {
        var candidate = ResultValue();
        var tx = D365CareTransactionCandidates.BuildRecordResult(candidate, Fences(ResultKinds), TaskUpdate(candidate), CareLog(candidate));
        var update = Assert.IsType<UpdateRequest>(tx.Requests[3]);
        Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        Assert.Equal("7", update.Target.RowVersion);
        var log = Assert.IsType<CreateRequest>(tx.Requests[4]).Target;
        Assert.Equal(D365CareTransactionCandidates.CreateCareLogId(candidate.Command.Expected.Id, candidate.OperationId), log.Id);
        Assert.Equal(candidate.OperationId.ToString("D"), log.GetAttributeValue<string>("new_operationid"));
    }

    /// <summary>替換單筆授權列的教會，即使版本及其他列正確，建立與回報都須在組裝交易時拒絕。</summary>
    [Fact]
    public void ForeignChurchFence_RejectsCreateAndResult()
    {
        var create = CreateValue();
        var result = ResultValue();
        var createFences = Fences(CreateKinds);
        var resultFences = Fences(ResultKinds);
        var other = new EntityReference("account", Guid.NewGuid());
        createFences[0].Request.Target["new_tenantid"] = other;
        resultFences[0].Request.Target["new_tenantid"] = other;
        Assert.Throws<InvalidOperationException>(() => D365CareTransactionCandidates.BuildCreate(
            create, createFences, TaskCreate(create), OutboxCreate(create)));
        Assert.Throws<InvalidOperationException>(() => D365CareTransactionCandidates.BuildRecordResult(
            result, resultFences, TaskUpdate(result), CareLog(result)));
    }

    /// <summary>小組層級是必填整數零，缺值或同值的選項物件皆不可冒充已驗證的整數。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CreateCandidate_RequiresExplicitIntegerLevel(bool missing)
    {
        var candidate = CreateValue();
        var row = TaskCreate(candidate);
        if (missing)
            row.Target.Attributes.Remove("new_escalationlevel");
        else
            row.Target["new_escalationlevel"] = new OptionSetValue(0);
        Assert.Throws<InvalidOperationException>(() => D365CareTransactionCandidates.BuildCreate(
            candidate, Fences(CreateKinds), row, OutboxCreate(candidate)));
    }

    /// <summary>不同版次不能授權原任務更新，原操作鍵或日誌鍵被置換時亦不能以既有日誌認定成功。</summary>
    [Fact]
    public void ResultCandidate_RejectsDifferentVersionOrLogIdentity()
    {
        var candidate = ResultValue();
        var update = TaskUpdate(candidate);
        update.Target.RowVersion = "8";
        var log = CareLog(candidate);
        Assert.Throws<InvalidOperationException>(() => D365CareTransactionCandidates.BuildRecordResult(
            candidate, Fences(ResultKinds), update, log));
        var wrongLog = candidate with { Command = candidate.Command with { LogId = Guid.NewGuid() } };
        var wrongOperation = candidate with { Command = candidate.Command with { OperationId = Guid.NewGuid() } };
        Assert.Throws<InvalidOperationException>(() => D365CareTransactionCandidates.ClassifyReplay(wrongLog, log.Target));
        Assert.Throws<InvalidOperationException>(() => D365CareTransactionCandidates.ClassifyReplay(wrongOperation, log.Target));
    }

    /// <summary>模擬首次回覆遺失，重送時鐘已前進仍可確認原操作，但不同結案意圖、版次或缺原時間一律拒絕。</summary>
    [Fact]
    public void Replay_UsesPersistedIntentAcrossClockChanges()
    {
        var original = ResultValue();
        var row = CareLog(original).Target;
        var retry = original with { Command = original.Command with { NowUtc = Now.AddMinutes(5) } };
        var open = retry with { Command = retry.Command with { Close = false } };
        var newer = retry with { Command = retry.Command with { Expected = retry.Command.Expected with { Version = 8 } } };
        Assert.Equal(D365CareReplayClassification.AlreadyApplied, D365CareTransactionCandidates.ClassifyReplay(retry, row));
        Assert.Equal(D365CareReplayClassification.Conflict, D365CareTransactionCandidates.ClassifyReplay(open, row));
        Assert.Equal(D365CareReplayClassification.Conflict, D365CareTransactionCandidates.ClassifyReplay(newer, row));
        row.Attributes.Remove("new_loggedon");
        Assert.Equal(D365CareReplayClassification.Conflict, D365CareTransactionCandidates.ClassifyReplay(retry, row));
    }

    /// <summary>RowVersion 遺失時拒絕 CAS；同 OperationId 不同結果內容明確分類為衝突。</summary>
    [Fact]
    public void ResultCandidate_RejectsUnversionedUpdateAndChangedReplay()
    {
        var candidate = ResultValue();
        var update = TaskUpdate(candidate);
        update.Target.RowVersion = string.Empty;
        Assert.Throws<InvalidOperationException>(() => D365CareTransactionCandidates.BuildRecordResult(candidate,
            Fences(ResultKinds), update, CareLog(candidate)));
        var changed = Copy(CareLog(candidate).Target);
        changed["new_resultcode"] = new OptionSetValue((int)CareResultCode.NeedsFollowUp);
        Assert.Equal(D365CareReplayClassification.AlreadyApplied,
            D365CareTransactionCandidates.ClassifyReplay(candidate, CareLog(candidate).Target));
        Assert.Equal(D365CareReplayClassification.Conflict,
            D365CareTransactionCandidates.ClassifyReplay(candidate, changed));
    }

    /// <summary>注入 outbox 建立失敗後不發布前序 task 或 fence 更新，模擬整筆 transaction rollback。</summary>
    [Fact]
    public void TransactionHarness_OutboxFaultRollsBackTaskAndFences()
    {
        var candidate = CreateValue();
        var tx = D365CareTransactionCandidates.BuildCreate(candidate, Fences(CreateKinds), TaskCreate(candidate), OutboxCreate(candidate));
        var harness = Harness.For(tx);
        var before = harness.Snapshot();
        Assert.Throws<InvalidOperationException>(() => harness.Execute(tx, 5));
        Assert.Equal(before, harness.Snapshot());
        Assert.False(harness.Contains(D365CareTransactionCandidates.TaskTable, candidate.Command.Key.GetTaskId()));
    }

    /// <summary>注入已撤權 fence 的舊版本後，task／log 寫入均不發布。</summary>
    [Fact]
    public void TransactionHarness_StaleFencePreventsTaskAndLogWrites()
    {
        var candidate = ResultValue();
        var tx = D365CareTransactionCandidates.BuildRecordResult(candidate, Fences(ResultKinds), TaskUpdate(candidate), CareLog(candidate));
        var harness = Harness.For(tx);
        var fence = Assert.IsType<UpdateRequest>(tx.Requests[0]).Target;
        harness.Seed(new Entity(D365CareTransactionCandidates.FenceTable, fence.Id) { RowVersion = "revoked" });
        var before = harness.Snapshot();
        Assert.Throws<InvalidOperationException>(() => harness.Execute(tx));
        Assert.Equal(before, harness.Snapshot());
        Assert.False(harness.Contains(D365CareTransactionCandidates.CareLogTable,
            D365CareTransactionCandidates.CreateCareLogId(candidate.Command.Expected.Id, candidate.OperationId)));
    }

    /// <summary>建立測試教會中同週同原因之新任務及固定原路由候選。</summary>
    private static D365CareCreateCandidate CreateValue()
    {
        var scope = new AttendanceScope(Organization, Church);
        var key = new CareTaskKey(scope, Contact, CareTaskReason.ConsecutiveAbsences, Week);
        var delivery = new CareDeliveryIntent(Guid.Parse("d74bde2c-a842-4f78-893d-1322c810db6a"), key.GetTaskId(),
            CareEscalationLevel.Group, new CareWorker(scope, Group, Leader, CareWorkerRole.GroupLeader));
        return new D365CareCreateCandidate(new CareTaskCreate(key, Now, Now.AddDays(7), delivery), Node, "1234567890", "liff-test-123", "0000000000000000042");
    }

    /// <summary>建立含正式 task 版本及受指派人的結果純值與原 OperationId。</summary>
    private static D365CareResultCandidate ResultValue()
    {
        var scope = new AttendanceScope(Organization, Church);
        var key = new CareTaskKey(scope, Contact, CareTaskReason.ConsecutiveAbsences, Week);
        var task = new CareTaskSnapshot(key.GetTaskId(), key, Group, Leader, CareTaskStatus.Pending,
            CareEscalationLevel.Group, Now.AddDays(-1), Now.AddDays(6), 7);
        var operation = Guid.Parse("8dd3bb79-0250-4120-90c0-650d81362868");
        var logId = D365CareTransactionCandidates.CreateCareLogId(task.Id, operation);
        return new D365CareResultCandidate(new CareResultWrite(task,
            new CareWorker(scope, Group, Leader, CareWorkerRole.GroupLeader), logId, CareResultCode.Contacted, true, Now) { OperationId = operation }, operation);
    }

    /// <summary>每個測例提供互異 ID 及 RowVersion 的純值 fencing requests。</summary>
    private static D365CareAuthorityFence[] Fences(D365CareFenceKind[] kinds) => kinds.Select((kind, index) =>
        new D365CareAuthorityFence(kind, FenceUpdate(Guid.Parse($"00000000-0000-0000-0000-{index + 1:000000000000}"), kind))).ToArray();

    /// <summary>建立 CAS fencing request；這些合成欄值不構成實際授權讀回。</summary>
    private static UpdateRequest FenceUpdate(Guid id, D365CareFenceKind kind)
    {
        var row = new Entity(D365CareTransactionCandidates.FenceTable, id) { RowVersion = "1" };
        row["new_tenantid"] = new EntityReference("account", Church);
        row["new_fenceepoch"] = "0000000000000000001";
        row["new_lastvalidatedon"] = Now.UtcDateTime;
        if (kind == D365CareFenceKind.WeeklySnapshotVersion) row["new_sourceversion"] = "0000000000000000042";
        return new UpdateRequest { Target = row, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>建立正式 task Create 與原牧養節點 proposed Lookup。</summary>
    private static CreateRequest TaskCreate(D365CareCreateCandidate candidate)
    {
        var command = candidate.Command;
        var row = new Entity(D365CareTransactionCandidates.TaskTable, command.Key.GetTaskId());
        row["new_name"] = command.Key.GetTaskId().ToString("D");
        row["new_tenantid"] = new EntityReference("account", Church);
        row["new_contactid"] = new EntityReference("contact", Contact);
        row["new_assigneecontactid"] = new EntityReference("contact", Leader);
        row["new_originalgroupid"] = new EntityReference("new_pastoralnode", candidate.OriginalPastoralNodeId);
        row["new_reason"] = new OptionSetValue((int)command.Key.Reason);
        row["new_triggerweek"] = command.Key.GetStorageWeek();
        row["new_dueon"] = command.DueAtUtc.UtcDateTime;
        row["new_taskstatus"] = new OptionSetValue((int)CareTaskStatus.Pending);
        row["new_escalationlevel"] = (int)CareEscalationLevel.Group;
        return new CreateRequest { Target = row };
    }

    /// <summary>建立含原 EventId、收件 Contact 及固定 route 的 durable outbox 候選。</summary>
    private static CreateRequest OutboxCreate(D365CareCreateCandidate candidate)
    {
        var command = candidate.Command;
        var row = new Entity(D365CareTransactionCandidates.OutboxTable,
            D365CareTransactionCandidates.CreateOutboxId(command.Key.Scope, command.Delivery.Id));
        row["new_name"] = $"Gs2CareDelivery:{command.Delivery.Id:N}";
        row["new_eventid"] = command.Delivery.Id.ToString("D");
        row["new_tenantid"] = new EntityReference("account", Church);
        row["new_caretaskid"] = new EntityReference(D365CareTransactionCandidates.TaskTable, command.Delivery.TaskId);
        row["new_recipientcontactid"] = new EntityReference("contact", Leader);
        row["new_channelkey"] = candidate.ChannelKey;
        row["new_liffid"] = candidate.LiffId;
        row["new_level"] = new OptionSetValue(CareDeliveryLevel.Encode(command.Delivery.Level));
        return new CreateRequest { Target = row };
    }

    /// <summary>建立帶原版次的封閉結果 CAS。</summary>
    private static UpdateRequest TaskUpdate(D365CareResultCandidate candidate)
    {
        var row = new Entity(D365CareTransactionCandidates.TaskTable, candidate.Command.Expected.Id) { RowVersion = "7" };
        row["new_resultcode"] = new OptionSetValue((int)candidate.Command.Code);
        row["new_taskstatus"] = new OptionSetValue((int)CareTaskStatus.Closed);
        return new UpdateRequest { Target = row, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>建立原 OperationId 穩定 CareLog primary ID 及唯一操作內容。</summary>
    private static CreateRequest CareLog(D365CareResultCandidate candidate)
    {
        var command = candidate.Command;
        var id = D365CareTransactionCandidates.CreateCareLogId(command.Expected.Id, candidate.OperationId);
        var row = new Entity(D365CareTransactionCandidates.CareLogTable, id);
        row["new_name"] = D365CareTransactionCandidates.CareLogName(command);
        row["new_tenantid"] = new EntityReference("account", Church);
        row["new_caretaskid"] = new EntityReference(D365CareTransactionCandidates.TaskTable, command.Expected.Id);
        row["new_actorcontactid"] = new EntityReference("contact", Leader);
        row["new_operationid"] = candidate.OperationId.ToString("D");
        row["new_resultcode"] = new OptionSetValue((int)command.Code);
        row["new_loggedon"] = command.NowUtc.UtcDateTime;
        return new CreateRequest { Target = row };
    }

    /// <summary>複製 Entity 作為 caller mutation isolation 的合成工具。</summary>
    private static Entity Copy(Entity source)
    {
        var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
        foreach (var pair in source.Attributes) copy[pair.Key] = pair.Value;
        return copy;
    }

    /// <summary>測試擁有的交易模擬器，candidate state 僅在整批完成後才發布。</summary>
    private sealed class Harness
    {
        private Dictionary<(string Table, Guid Id), Entity> rows = [];
        internal static Harness For(ExecuteTransactionRequest transaction)
        {
            var harness = new Harness();
            foreach (var request in transaction.Requests.OfType<UpdateRequest>())
                harness.Seed(new Entity(request.Target.LogicalName, request.Target.Id) { RowVersion = request.Target.RowVersion });
            return harness;
        }
        internal void Seed(Entity row) => rows[(row.LogicalName, row.Id)] = Copy(row);
        internal bool Contains(string table, Guid id) => rows.ContainsKey((table, id));
        internal string Snapshot() => string.Join("|", rows.OrderBy(item => item.Key.Table, StringComparer.Ordinal)
            .ThenBy(item => item.Key.Id).Select(item => $"{item.Key.Table}:{item.Key.Id:N}:{item.Value.RowVersion}"));
        internal void Execute(ExecuteTransactionRequest transaction, int? faultAt = null)
        {
            var candidate = rows.ToDictionary(item => item.Key, item => Copy(item.Value));
            for (var index = 0; index < transaction.Requests.Count; index++)
            {
                if (faultAt == index) throw new InvalidOperationException("Injected synthetic request fault.");
                switch (transaction.Requests[index])
                {
                    case UpdateRequest update: Update(candidate, update); break;
                    case CreateRequest create: Create(candidate, create); break;
                    default: throw new InvalidOperationException("Unexpected request type.");
                }
            }
            rows = candidate;
        }
        private static void Update(Dictionary<(string Table, Guid Id), Entity> state, UpdateRequest request)
        {
            var key = (request.Target.LogicalName, request.Target.Id);
            if (!state.TryGetValue(key, out var existing) || existing.RowVersion != request.Target.RowVersion)
                throw new InvalidOperationException("Injected synthetic RowVersion conflict.");
            var updated = Copy(existing);
            foreach (var attribute in request.Target.Attributes) updated[attribute.Key] = attribute.Value;
            updated.RowVersion = "2";
            state[key] = updated;
        }
        private static void Create(Dictionary<(string Table, Guid Id), Entity> state, CreateRequest request)
        {
            var row = request.Target;
            if (row.Id == Guid.Empty || state.ContainsKey((row.LogicalName, row.Id)))
                throw new InvalidOperationException("Injected synthetic duplicate primary key.");
            state.Add((row.LogicalName, row.Id), Copy(row));
        }
    }
}
