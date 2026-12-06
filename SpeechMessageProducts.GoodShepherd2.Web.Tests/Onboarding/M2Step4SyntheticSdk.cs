/*
 * 檔案整體說明
 * 目的與定位：M2 第 4 步專用的合成 SDK、F12、付款和試用寫入邊界，供共用 Channel 的甲乙各自讀回原主鍵。
 * 主要流程：依真實申請 SDK 欄位保存版本及查詢條件，F12 替身只受理本輪已保留且核驗、核准的同一申請。
 * F3 替身接受產品原名額請求三欄，從兩個空名額中取用並保存反向所有者，試用流程同時等待兩教會到達後才保存。
 * 使用邊界與維護：單一案例擁有合成資料表、固定 Channel 和兩格同步點。短鎖只保護記憶體更新及快照，沒有銀行、
 * D365、SQL、LINE、憑證、HTTP 或背景工作。同步點傳遞案例取消。所有 SDK 租約逐次明確歸還，
 * mock 僅交付當次資料。測試不能用這個替身證明真實 F12 交易、權限或資料庫競爭及實機發布。
 * 失敗與驗證：錯查詢、錯帳戶／原單、重複建立與錯版 CAS 在本案直接失敗，用筆數、歸還數及原資料回讀判定。
 */
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.Onboarding;
using SpeechMessageProducts.GoodShepherd2.Web.Onboarding;
using System.Globalization;
using ToolUtilityNameSpace.Dataverse;
using Xunit;
using static SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding.M2Step4ActivationTests;

namespace SpeechMessageProducts.GoodShepherd2.Web.Tests.Onboarding;

/// <summary>只供同一離線雙教會案例使用的純記憶體權威形狀。</summary>
internal sealed class M2Step4SyntheticSdk
{
    private const string Application = "new_tenantapplication";
    private const string Account = "account";
    private const string Slot = "new_channelslot";
    private const string Request = "new_slotrequest";
    private const int Yes = 100000001;
    private static readonly string[] AllowedCodes = ["g001", "g002"];
    private static readonly string[] RequestFields = ["new_correlationid", "new_operation", "new_tenant"];
    private readonly object gate = new();
    private readonly Dictionary<(string LogicalName, Guid Id), Entity> rows = new();
    private readonly Dictionary<Guid, Reservation> reservations = new();
    private readonly Dictionary<string, ActivationIntent> intents = new(StringComparer.Ordinal);
    private readonly Guid[] availableSlots = [Guid.NewGuid(), Guid.NewGuid()];
    private readonly M2Step4TwoChurchGate trialGate = new();
    private int borrowed;
    private int released;

    /// <summary>真實讀回 adapter 校驗的固定測試組織識別，組織回應由本替身提供。</summary>
    internal Guid Organization { get; } = D365TenantApplicationAccountLookup.TestOrganizationId;
    /// <summary>兩個名額與所有宮格工作共用的合成 Channel 主鍵。</summary>
    internal Guid Channel { get; } = Guid.NewGuid();
    /// <summary>跨兩教會保留回執的同一合成輪次。</summary>
    internal Guid Round { get; } = Guid.NewGuid();
    /// <summary>只提供測試 SDK 的管理器，租約不借底層任何真實連線。</summary>
    internal IDataverseConnectionManager Manager { get; }
    /// <summary>供產品審核服務注入的 F12 測試帳戶邊界。</summary>
    internal ITenantProvisioning Provisioning { get; }
    /// <summary>只保存真實確認服務提交的合成原訂單結果。</summary>
    internal IActivationIntentStore Payments { get; }
    /// <summary>供產品試用生命週期服務提出同一原配發的 CAS。</summary>
    internal ITenantLifecycleStore Lifecycle { get; }
    /// <summary>結束後查核申請總數，重送不得新增。</summary>
    internal int ApplicationCount => rows.Values.Count(row => row.LogicalName == Application);
    /// <summary>結束後查核 F12 帳戶總數，重送不得新增。</summary>
    internal int AccountCount => rows.Values.Count(row => row.LogicalName == Account);
    /// <summary>結束後查核 F3 原名額請求總數，重送不得新增。</summary>
    internal int SlotRequestCount => rows.Values.Count(row => row.LogicalName == Request);
    /// <summary>已確定提交的申請 CAS 次數。</summary>
    internal int ApplicationWrites { get; private set; }
    /// <summary>已確定提交的付款確認次數。</summary>
    internal int PaymentWrites { get; private set; }
    /// <summary>已確定提交的試用狀態次數。</summary>
    internal int TrialWrites { get; private set; }
    /// <summary>兩教會首次試用轉換的進場數。</summary>
    internal int TrialArrivals => trialGate.Arrivals;
    /// <summary>實際發給產品 SDK 轉接的短期借用數。</summary>
    internal int Borrowed => Volatile.Read(ref borrowed);
    /// <summary>歸還次數應與借用一致，重複歸還在當下失敗。</summary>
    internal int Released => Volatile.Read(ref released);

    /// <summary>立即接上所有離線邊界。遇未預期的 SDK 或金流方法請求，嚴格替身直接擋下。</summary>
    internal M2Step4SyntheticSdk()
    {
        var sdk = new Mock<IOrganizationService>(MockBehavior.Strict);
        sdk.Setup(item => item.Create(It.IsAny<Entity>())).Returns((Entity row) => Create(row));
        sdk.Setup(item => item.RetrieveMultiple(It.IsAny<QueryExpression>())).Returns((QueryExpression query) => Query(query));
        sdk.Setup(item => item.Execute(It.IsAny<OrganizationRequest>())).Returns((OrganizationRequest request) => Execute(request));
        sdk.Setup(item => item.Retrieve(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<ColumnSet>()))
            .Returns((string name, Guid id, ColumnSet _) =>
            {
                lock (gate) return Copy(rows[(name, id)]);
            });
        var manager = new Mock<IDataverseConnectionManager>(MockBehavior.Strict);
        manager.Setup(owner => owner.Acquire(It.IsAny<CancellationToken>())).Returns((CancellationToken ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref borrowed);
            var lease = new Mock<IClientLease>(MockBehavior.Strict);
            lease.SetupGet(item => item.Service).Returns(sdk.Object);
            lease.Setup(item => item.MarkFaulted());
            var returned = 0;
            lease.Setup(item => item.Dispose()).Callback(() =>
            {
                Assert.Equal(1, Interlocked.Increment(ref returned));
                Interlocked.Increment(ref released);
            });
            return lease.Object;
        });
        Manager = manager.Object;

        var provision = new Mock<ITenantProvisioning>(MockBehavior.Strict);
        provision.Setup(item => item.EnsureTenantAsync(It.IsAny<TenantApplication>(), It.IsAny<CancellationToken>()))
            .Returns((TenantApplication approved, CancellationToken ct) => Task.FromResult(Provision(approved, ct)));
        Provisioning = provision.Object;
        var payments = new Mock<IActivationIntentStore>(MockBehavior.Strict);
        payments.Setup(item => item.FindByOrderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string order, CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested();
                lock (gate) return Task.FromResult<ActivationIntent?>(intents[order]);
            });
        payments.Setup(item => item.TryRecordAsync(It.IsAny<ActivationIntent>(), It.IsAny<ActivationPaymentStatus>(),
                It.IsAny<ActivationPaymentEvidence>(), It.IsAny<CancellationToken>()))
            .Returns((ActivationIntent expected, ActivationPaymentStatus status, ActivationPaymentEvidence? evidence,
                CancellationToken ct) => Task.FromResult<ActivationIntent?>(RecordPayment(expected, status, evidence, ct)));
        Payments = payments.Object;
        var lifecycle = new Mock<ITenantLifecycleStore>(MockBehavior.Strict);
        lifecycle.Setup(item => item.CompareAndRecordAsync(It.IsAny<TenantLifecycleChange>(), It.IsAny<CancellationToken>()))
            .Returns((TenantLifecycleChange change, CancellationToken ct) => StartTrialAsync(change, ct));
        Lifecycle = lifecycle.Object;
    }

    /// <summary>只對已提交、本輪兩個未佔用代碼保存合成 F12 保留，供審核後的精確配發。</summary>
    internal void Reserve(Guid applicationId, string code, DateTimeOffset trialEnd)
    {
        lock (gate)
        {
            Assert.Contains(code, AllowedCodes);
            Assert.True(rows.ContainsKey((Application, applicationId)));
            Assert.DoesNotContain(reservations.Values, item => item.Code == code);
            Assert.True(reservations.TryAdd(applicationId, new Reservation(Round, Guid.NewGuid(), code, trialEnd, null)));
        }
    }

    /// <summary>依已保存原案件查回本輪保留及唯一帳戶。</summary>
    internal Reservation ReadReservation(Guid applicationId)
    {
        lock (gate) return reservations[applicationId];
    }

    /// <summary>只為已由本輪 F12 配給的 Account 提供待確認沙箱形狀原單，沒有銀行呼叫。</summary>
    internal ActivationPaymentEvidence SeedOriginalPayment(Guid accountId)
    {
        lock (gate)
        {
            Assert.Contains(reservations.Values, item => item.AccountId == accountId);
            Assert.DoesNotContain(intents.Values, item => item.TenantId == accountId);
            var intent = new ActivationIntent(Guid.NewGuid(), accountId, "m2-" + accountId.ToString("N"), 1m, "TWD",
                ActivationPaymentStatus.Unknown, "1", ActivationPaymentMethod.TrialCardBinding);
            intents.Add(intent.OrderNumber, intent);
            return new ActivationPaymentEvidence(true, intent.OrderNumber, intent.Amount, intent.Currency,
                ActivationPaymentStatus.Succeeded, false);
        }
    }

    /// <summary>替代工作執行前的權威查詢，只傳同一試用配發及已確認原付款的教會代碼。</summary>
    internal string RequireTrialCode(Guid church, Guid channel, Guid operation)
    {
        lock (gate)
        {
            Assert.Equal(Channel, channel);
            var row = rows[(Account, church)];
            Assert.Equal(100000002, row.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value);
            var slot = rows[(Slot, row.GetAttributeValue<EntityReference>("new_channelslot").Id)];
            Assert.Equal(church, slot.GetAttributeValue<EntityReference>("new_tenant").Id);
            Assert.Equal(channel, slot.GetAttributeValue<EntityReference>("new_channel").Id);
            var payment = Assert.Single(intents.Values, item => item.TenantId == church);
            Assert.Equal(operation, payment.Id);
            Assert.Equal(ActivationPaymentStatus.Succeeded, payment.Status);
            return row.GetAttributeValue<string>("new_tenantcode");
        }
    }

    /// <summary>依申請和保留持久綁定同一帳戶，重送只讀。F12 測試旗標由替身提供。</summary>
    private Guid Provision(TenantApplication approved, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            Assert.Equal(ApplicationStatus.Approved, approved.Status);
            Assert.True(approved.VerificationChecklist.IsComplete);
            Assert.Equal(rows[(Application, approved.Id)].RowVersion, approved.Version);
            var saved = reservations[approved.Id];
            if (saved.AccountId is { } existing) return existing;
            var account = new Entity(Account, Guid.NewGuid())
            {
                ["new_applicationid"] = new EntityReference(Application, approved.Id), ["statecode"] = new OptionSetValue(0),
                ["new_product"] = Product, ["new_istenant"] = new OptionSetValue(Yes),
                ["new_istesttenant"] = new OptionSetValue(Yes), ["new_tenantcode"] = saved.Code,
                ["new_lifecyclestatus"] = new OptionSetValue(100000001)
            };
            rows.Add((Account, account.Id), account);
            reservations[approved.Id] = saved with { AccountId = account.Id };
            return account.Id;
        }
    }

    /// <summary>接收正式服務確認的原單版本，重播成功後不得再進這個寫入。</summary>
    private ActivationIntent RecordPayment(ActivationIntent expected, ActivationPaymentStatus status,
        ActivationPaymentEvidence? evidence, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            Assert.Equal(expected, intents[expected.OrderNumber]);
            Assert.Equal(ActivationPaymentStatus.Unknown, expected.Status);
            Assert.Equal(ActivationPaymentStatus.Succeeded, status);
            Assert.Equal(expected.OrderNumber, evidence?.OrderNumber);
            Assert.True(evidence?.Authenticated);
            var paid = expected with { Status = status, Version = "2" };
            intents[expected.OrderNumber] = paid;
            PaymentWrites++;
            return paid;
        }
    }

    /// <summary>等待兩案都到相同試用轉換點，再依原付款、名額與帳戶保存唯一試用變更。</summary>
    private async Task<TenantLifecycleResult> StartTrialAsync(TenantLifecycleChange change, CancellationToken ct)
    {
        Assert.Equal(TenantLifecycleStatus.PendingActivation, change.Expected);
        Assert.Equal(TenantLifecycleStatus.Trial, change.Target);
        var slotId = Assert.IsType<Guid>(change.ExpectedSlotId);
        lock (gate)
        {
            var current = rows[(Account, change.TenantId)];
            var original = Assert.Single(intents.Values, item => item.TenantId == change.TenantId);
            Assert.Equal(original.Id, change.EventId);
            Assert.Equal(ActivationPaymentStatus.Succeeded, original.Status);
            var allocated = rows[(Slot, slotId)];
            Assert.Equal(change.TenantId, allocated.GetAttributeValue<EntityReference>("new_tenant").Id);
            Assert.Equal(Channel, allocated.GetAttributeValue<EntityReference>("new_channel").Id);
            if (current.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value == 100000002)
            {
                Assert.Equal(slotId, current.GetAttributeValue<EntityReference>("new_channelslot").Id);
                return TenantLifecycleResult.AlreadyApplied;
            }
        }

        await trialGate.ArriveAsync(ct);
        lock (gate)
        {
            var current = rows[(Account, change.TenantId)];
            Assert.Equal(100000001, current.GetAttributeValue<OptionSetValue>("new_lifecyclestatus").Value);
            current["new_lifecyclestatus"] = new OptionSetValue(100000002);
            current["new_channelslot"] = new EntityReference(Slot, slotId);
            var original = current.GetAttributeValue<EntityReference>("new_applicationid").Id;
            current["new_trialenddate"] = reservations[original].TrialEnd.UtcDateTime;
            TrialWrites++;
            return TenantLifecycleResult.Applied;
        }
    }

    /// <summary>保存產品申請候選或 F3 原事件，嘗試新增已存在的鍵直接使測試失敗。</summary>
    private Guid Create(Entity candidate)
    {
        lock (gate)
        {
            var row = Copy(candidate);
            if (row.LogicalName == Application)
            {
                row.RowVersion = "1";
                Assert.DoesNotContain(rows.Values, item => item.LogicalName == Application &&
                    (Equals(item["new_correlationid"], row["new_correlationid"]) || Equals(item["new_openguard"], row["new_openguard"])));
            }
            else
            {
                Assert.Equal(Request, row.LogicalName);
                Assert.Equal(RequestFields, row.Attributes.Keys.Order(StringComparer.Ordinal));
                var account = row.GetAttributeValue<EntityReference>("new_tenant").Id;
                var payment = Assert.Single(intents.Values, item => item.TenantId == account);
                Assert.Equal(payment.Id.ToString("D"), row.GetAttributeValue<string>("new_correlationid"));
                Assert.Equal(ActivationSlotRequest.Allocate, row.GetAttributeValue<OptionSetValue>("new_operation").Value);
                Assert.DoesNotContain(rows.Values, item => item.LogicalName == Request &&
                    item.GetAttributeValue<EntityReference>("new_tenant").Id == account);
                var available = availableSlots.First(id => !rows.ContainsKey((Slot, id)));
                rows.Add((Slot, available), new Entity(Slot, available)
                {
                    ["new_tenant"] = new EntityReference(Account, account), ["new_channel"] = new EntityReference("new_linechannel", Channel),
                    ["new_slotstatus"] = new OptionSetValue(Yes)
                });
                row["new_result"] = new OptionSetValue(100000000);
                row["new_slot"] = new EntityReference(Slot, available);
                row["new_channel"] = new EntityReference("new_linechannel", Channel);
            }
            rows.Add((row.LogicalName, row.Id), row);
            return row.Id;
        }
    }

    /// <summary>按產品發出的固定條件讀回脫離快照，F3 必須提供全三欄鍵。</summary>
    private EntityCollection Query(QueryExpression query)
    {
        Assert.Equal(2, query.TopCount);
        Assert.Empty(query.Criteria.Filters);
        if (query.EntityName == Request)
            Assert.Equal(RequestFields,
                query.Criteria.Conditions.Select(item => item.AttributeName).Order(StringComparer.Ordinal));
        else
        {
            Assert.Equal(Application, query.EntityName);
            Assert.Equal(Product, Assert.Single(Assert.Single(query.Criteria.Conditions,
                item => item.AttributeName == "new_product").Values));
        }
        lock (gate)
            return new EntityCollection(rows.Values.Where(row => row.LogicalName == query.EntityName &&
                query.Criteria.Conditions.All(condition => Match(row, condition))).Select(Copy).ToList());
    }

    /// <summary>依 SDK 欄位語意比較純值、主鍵與選項值。</summary>
    private static bool Match(Entity row, ConditionExpression condition)
    {
        Assert.Equal(ConditionOperator.Equal, condition.Operator);
        object? value = condition.AttributeName == "new_tenantapplicationid" ? row.Id :
            row.GetAttributeValue<object>(condition.AttributeName);
        return Equals(Assert.Single(condition.Values), value switch
        {
            EntityReference reference => reference.Id,
            OptionSetValue option => option.Value,
            _ => value
        });
    }

    /// <summary>執行僅本測試需要的組織識別、申請版本更新和原案件帳戶的替代鍵讀回。</summary>
    private OrganizationResponse Execute(OrganizationRequest request)
    {
        lock (gate)
        {
            switch (request)
            {
                case RetrieveCurrentOrganizationRequest:
                    return new RetrieveCurrentOrganizationResponse
                    {
                        Results = { ["Detail"] = new OrganizationDetail { UniqueName = "goodshepherd20", OrganizationId = Organization } }
                    };
                case RetrieveRequest lookup:
                    Assert.Equal(Account, lookup.Target.LogicalName);
                    var key = Assert.Single(lookup.Target.KeyAttributes);
                    Assert.Equal("new_applicationid", key.Key);
                    var application = Assert.IsType<EntityReference>(key.Value);
                    Assert.Equal(Application, application.LogicalName);
                    var account = Assert.IsType<Guid>(reservations[application.Id].AccountId);
                    return new RetrieveResponse { Results = { ["Entity"] = Copy(rows[(Account, account)]) } };
                case UpdateRequest update:
                    Assert.Equal(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
                    Assert.Equal(Application, update.Target.LogicalName);
                    var row = rows[(Application, update.Target.Id)];
                    Assert.Equal(row.RowVersion, update.Target.RowVersion);
                    foreach (var field in update.Target.Attributes) row[field.Key] = field.Value;
                    row.RowVersion = (int.Parse(row.RowVersion, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
                    ApplicationWrites++;
                    return new UpdateResponse();
                default:
                    throw new InvalidOperationException("Unexpected synthetic SDK request: " + request.RequestName);
            }
        }
    }

    /// <summary>複製欄位容器，測試只替換各欄值，避免產品讀回與持久資料共用同一可寫容器。</summary>
    private static Entity Copy(Entity original)
    {
        var copy = new Entity(original.LogicalName, original.Id) { RowVersion = original.RowVersion };
        foreach (var field in original.Attributes) copy[field.Key] = field.Value;
        return copy;
    }

    /// <summary>單案的 F12 合成保留關聯，從原申請索引讀取後只能在同一案例使用。</summary>
    internal sealed record Reservation(Guid Round, Guid Id, string Code, DateTimeOffset TrialEnd, Guid? AccountId);
}

/// <summary>有界測試同步點，每個前段流程都須到達後才放行，兩等待者共用呼叫端取消。</summary>
internal sealed class M2Step4TwoChurchGate
{
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int arrivals;
    /// <summary>只計實際到達同步點的流程。</summary>
    internal int Arrivals => Volatile.Read(ref arrivals);

    /// <summary>在外部短鎖已歸還後等待，第三筆進場會使案例立即失敗。</summary>
    internal Task ArriveAsync(CancellationToken ct)
    {
        var entered = Interlocked.Increment(ref arrivals);
        Assert.InRange(entered, 1, 2);
        if (entered == 2) ready.SetResult();
        return ready.Task.WaitAsync(ct);
    }
}
