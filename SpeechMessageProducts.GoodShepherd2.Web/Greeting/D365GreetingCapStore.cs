/*
檔案整體說明
目的與定位：G2-4 同教會、同台北曆日的持久祝福額度帳本，實作 Core 的 IGreetingCapStore。
主要功能與流程：先以固定 goodshepherd20 Published metadata gate 核對年度祝福列與日額度列，再以原年度 Active key 查回；
新年意圖的 Create、日額度列 Create／RowVersion CAS Update 必須放在同一 ExecuteTransactionRequest。超額時只建立同年略過回執。
接受或明確未接受時，原年列與原日額度列的終態及計數以同一 CAS 交易完成；結果未知時先丟棄舊租約，另借新租約依原 key 對帳，絕不換鍵重送。
日期契約：Published 的 UserLocal DateOnly 欄位可能由 SDK 以 UTC 讀回。只接受 UTC 或 Unspecified 午夜；UTC 固定轉成台北 UTC+08 曆日，拒絕機器 Local Kind、非午夜與溢位，避免工作站時區改變年意圖或日額度鍵的身分。
使用邊界與維護：只允許固定產品與 goodshepherd20 組態，不建立 D365 結構、不呼叫 F4／F5 或 LINE。每次同步 SDK 操作均由共用 lease helper 驗 WhoAmI、fault 及確定歸還，無背景程序、快取或跨請求狀態。此 adapter 僅提供原子持久帳本，不代表政策、同意、偏好或送出授權已就緒；合成 SDK 測試不等於 Published readback 或 LiveGS2。
*/
using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Greeting;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Greeting;

/// <summary>以既有年意圖鍵及日槽鍵原子更新祝福送出與額度；沒有 D365 欄位或 owner 就緒時拒絕資料 I/O。</summary>
internal sealed class D365GreetingCapStore : IGreetingCapStore
{
    private const string AnnualTable = "new_greetinglog";
    private const string DailyTable = "new_greetingdailycap";
    private const int Pending = 100000000;
    private const int Accepted = 100000001;
    private const int Rejected = 100000002;
    private const int Revoked = 100000003;
    private const int Skipped = 100000004;
    private readonly IDataverseConnectionManager manager;
    private readonly SchedulingOptions deployment;

    /// <summary>建立固定測試組織帳本；manager 與其連線池由 Host 擁有。</summary>
    internal D365GreetingCapStore(IDataverseConnectionManager manager, SchedulingOptions deployment)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        this.deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365GreetingSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("祝福額度帳本只允許固定 goodshepherd20 測試部署。");
    }

    /// <summary>依唯一年度鍵讀回原 claim；成功零列才返回 null，重複或不完整資料均拒絕發布。</summary>
    public Task<GreetingReservation?> ReadAsync(GreetingIntent intent, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateIntent(intent);
        EnsurePublishedSchema(ct);
        var row = Run(service => ReadAnnual(service, intent), ct);
        GreetingReservation? result = row is null ? null : ToReservation(row, intent, acquired: false);
        return Task.FromResult(result);
    }

    /// <summary>將年意圖與教會當日額度保留放在同一交易；未知結果只依原年鍵讀回，結果不足時保留例外。</summary>
    public Task<GreetingReservation> ReserveAsync(GreetingReserveRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateRequest(request);
        EnsurePublishedSchema(ct);
        try
        {
            var result = Run(service => ReserveWithService(service, request), ct);
            return Task.FromResult(result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception writeFailure)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                EnsurePublishedSchema(ct);
                var recovered = Run(service =>
                {
                    var annual = ReadAnnual(service, request.Intent);
                    if (annual is null) return null;
                    var reservation = ToReservation(annual, request.Intent, acquired: false);
                    var cap = ReadDaily(service, request.Intent.Scope.ChurchId, reservation.Claim.LocalDate) ??
                        throw new InvalidOperationException("祝福原日額度列查無，無法確認交易結果。");
                    ValidateReconciledReservation(reservation, cap);
                    return (GreetingReservation?)reservation;
                }, ct);
                if (recovered is { } existing) return Task.FromResult(existing);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception readbackFailure)
            {
                throw new AggregateException("祝福額度交易結果未知，依原年意圖讀回亦失敗。", writeFailure, readbackFailure);
            }

            ExceptionDispatchInfo.Capture(writeFailure).Throw();
            throw;
        }
    }

    /// <summary>以原 claim 完成年度狀態及日槽計數；Unknown 不改列、不釋槽，避免把逾時當作拒絕。</summary>
    public Task CompleteAsync(GreetingClaim claim, GreetingDeliveryOutcome result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateClaim(claim);
        if (!Enum.IsDefined(result)) throw new ArgumentOutOfRangeException(nameof(result));
        if (result == GreetingDeliveryOutcome.Unknown) return Task.CompletedTask;
        EnsurePublishedSchema(ct);
        try
        {
            Run(service =>
            {
                CompleteWithService(service, claim, result);
                return true;
            }, ct);
            return Task.CompletedTask;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception writeFailure)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                EnsurePublishedSchema(ct);
                var recovered = Run(service =>
                {
                    var annual = ReadAnnual(service, claim.Intent);
                    if (annual is null || annual.Id != claim.ReservationId) return false;
                    var expected = ToState(result);
                    var current = ReadState(annual);
                    if (current != expected) return false;
                    var cap = ReadDaily(service, claim.Intent.Scope.ChurchId, claim.LocalDate);
                    if (cap is null) throw new InvalidOperationException("祝福原日額度列查無，交易結果無法確認。");
                    var counts = ReadCounts(cap);
                    if (expected == Accepted && counts.Accepted < 1)
                        throw new InvalidOperationException("祝福已接受但原日額度沒有已接受計數。");
                    return true;
                }, ct);
                if (recovered) return Task.CompletedTask;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception readbackFailure)
            {
                throw new AggregateException("祝福完成交易結果未知，依原 claim 讀回亦失敗。", writeFailure, readbackFailure);
            }

            ExceptionDispatchInfo.Capture(writeFailure).Throw();
            throw;
        }
    }

    /// <summary>僅於兩表 Published 結構完全符合時允許後續資料列查詢。</summary>
    private void EnsurePublishedSchema(CancellationToken ct)
    {
        var readiness = D365GreetingSchemaCapability.Read(manager, deployment.OrganizationId, ct);
        if (!readiness.AnnualLogSchemaReady || !readiness.DailyCapSchemaReady)
            throw new InvalidOperationException("CR-B-016 祝福年意圖或日額度欄鍵尚未通過 Published metadata gate。");
    }

    /// <summary>在一個已核對 WhoAmI 的 lease 內執行同步 SDK 呼叫，結果回傳前已 fault／Dispose。</summary>
    private T Run<T>(Func<IOrganizationService, T> action, CancellationToken ct) =>
        GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId, action, ct);

    /// <summary>只查一次原年意圖鍵；多列、身份矛盾或缺主鍵版本均 fail closed。</summary>
    private static Entity? ReadAnnual(IOrganizationService service, GreetingIntent intent)
    {
        var query = new QueryExpression(AnnualTable)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_contactid", "new_eventtype", "new_year", "new_cardcode",
                "new_deliveryoperationid", "new_localdate", "new_deliverystate", "new_result", "new_policyversion", "statecode", "versionnumber"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, intent.Scope.ChurchId);
        query.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, intent.ContactId);
        query.Criteria.AddCondition("new_eventtype", ConditionOperator.Equal, (int)intent.Kind);
        query.Criteria.AddCondition("new_year", ConditionOperator.Equal, intent.Year);
        var rows = service.RetrieveMultiple(query).Entities;
        if (rows.Count > 1) throw new InvalidOperationException("祝福年意圖 Active key 出現重複資料列。");
        if (rows.Count == 0) return null;
        var row = rows[0];
        if (row.LogicalName != AnnualTable || row.Id == Guid.Empty || string.IsNullOrWhiteSpace(row.RowVersion) ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant ||
            tenant.Id != intent.Scope.ChurchId || row.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact" } contact ||
            contact.Id != intent.ContactId || row.GetAttributeValue<OptionSetValue>("new_eventtype")?.Value != (int)intent.Kind ||
            row.GetAttributeValue<int?>("new_year") != intent.Year ||
            row.GetAttributeValue<string>("new_deliveryoperationid") != intent.GetRetryKey().ToString("D") ||
            !TryReadDate(row, "new_localdate", out var localDate) || localDate.Year != intent.Year ||
            !TryReadVersion(row, "new_policyversion", out _) ||
            !Enum.IsDefined(typeof(GreetingEventKind), (int)intent.Kind))
            throw new InvalidOperationException("祝福原年意圖的鍵、RowVersion 或範圍不符。");
        var expectedResult = ReadState(row) switch
        {
            Pending => Pending,
            Accepted => Accepted,
            Rejected or Revoked or Skipped => Rejected,
            _ => throw new InvalidOperationException("祝福年意圖狀態不在核定集合。")
        };
        if (row.GetAttributeValue<OptionSetValue>("new_result")?.Value != expectedResult)
            throw new InvalidOperationException("祝福年意圖舊結果欄與送出狀態不一致。");
        return row;
    }

    /// <summary>讀取同一教會、同一 UserLocal 曆日的唯一額度列。</summary>
    private static Entity? ReadDaily(IOrganizationService service, Guid tenantId, DateTime localDate)
    {
        var query = new QueryExpression(DailyTable)
        {
            ColumnSet = new ColumnSet("new_tenantid", "new_localdate", "new_reservedcount", "new_acceptedcount",
                "new_maximumcount", "new_policyversion", "statecode", "versionnumber"),
            TopCount = 2
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, tenantId);
        query.Criteria.AddCondition("new_localdate", ConditionOperator.Equal, localDate);
        var rows = service.RetrieveMultiple(query).Entities;
        if (rows.Count > 1) throw new InvalidOperationException("祝福日額度 Active key 出現重複資料列。");
        if (rows.Count == 0) return null;
        var row = rows[0];
        if (row.LogicalName != DailyTable || row.Id == Guid.Empty || string.IsNullOrWhiteSpace(row.RowVersion) ||
            row.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            row.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account" } tenant || tenant.Id != tenantId ||
            !TryReadDate(row, "new_localdate", out var storedDate) || storedDate != localDate ||
            !TryReadVersion(row, "new_policyversion", out _))
            throw new InvalidOperationException("祝福日額度列的教會、曆日或版本不符。");
        _ = ReadCounts(row);
        return row;
    }

    /// <summary>在年列與日槽的單一交易保留一格；已有年列只回原狀，不建立新 claim。</summary>
    internal static GreetingReservation ReserveWithService(IOrganizationService service, GreetingReserveRequest request)
    {
        var prior = ReadAnnual(service, request.Intent);
        if (prior is not null) return ToReservation(prior, request.Intent, acquired: false);
        var daily = ReadDaily(service, request.Intent.Scope.ChurchId, request.LocalDate);
        var policy = request.PolicyVersion.ToString("D19", CultureInfo.InvariantCulture);
        var used = 0;
        var requests = new OrganizationRequestCollection();
        Entity annual;
        if (daily is null)
        {
            var cap = CreateDaily(request, 1);
            requests.Add(new CreateRequest { Target = cap });
            annual = CreateAnnual(request, Pending);
            requests.Add(new CreateRequest { Target = annual });
        }
        else
        {
            var counts = ReadCounts(daily);
            used = checked(counts.Reserved + counts.Accepted);
            var storedPolicy = ReadVersion(daily, "new_policyversion");
            if (storedPolicy > request.PolicyVersion)
                throw new InvalidOperationException("祝福日額度已套用較新政策，拒絕舊版工作覆蓋。");
            var maximum = daily.GetAttributeValue<int?>("new_maximumcount");
            if (storedPolicy == request.PolicyVersion && maximum != request.MaximumPerDay)
                throw new InvalidOperationException("同一祝福政策版次的日上限不一致。");
            var isFull = request.MaximumPerDay is { } limit && used >= limit;
            var requiresCapUpdate = !isFull || storedPolicy < request.PolicyVersion;
            if (requiresCapUpdate)
            {
                var nextReserved = isFull ? counts.Reserved : checked(counts.Reserved + 1);
                requests.Add(CreateDailyUpdate(daily, request, nextReserved, counts.Accepted));
            }
            var state = isFull ? Skipped : Pending;
            annual = CreateAnnual(request, state);
            requests.Add(new CreateRequest { Target = annual });
        }

        ExecuteTransaction(service, requests);
        var saved = ReadAnnual(service, request.Intent) ??
            throw new InvalidOperationException("祝福年意圖交易已返回但原 Active key 查無資料列。");
        var reservation = ToReservation(saved, request.Intent, acquired: ReadState(saved) == Pending);
        if (ReadState(saved) == Pending)
        {
            var cap = ReadDaily(service, request.Intent.Scope.ChurchId, request.LocalDate) ??
                throw new InvalidOperationException("祝福日額度交易後原槽查無資料列。");
            ValidateReconciledReservation(reservation, cap);
        }
        return reservation;
    }

    /// <summary>以原 RowVersion 將明確結論與日槽計數一併提交，重複完成只能讀到既有終態。</summary>
    internal static void CompleteWithService(IOrganizationService service, GreetingClaim claim,
        GreetingDeliveryOutcome result)
    {
        var annual = ReadAnnual(service, claim.Intent) ??
            throw new InvalidOperationException("祝福原年意圖查無，不能建立替代 claim。");
        if (annual.Id != claim.ReservationId || annual.GetAttributeValue<string>("new_cardcode") != claim.CardCode ||
            !TryReadDate(annual, "new_localdate", out var localDate) || localDate != claim.LocalDate)
            throw new InvalidOperationException("祝福完成命令不屬於原 claim。");
        var targetState = ToState(result);
        var currentState = ReadState(annual);
        if (currentState == targetState)
        {
            var priorDaily = ReadDaily(service, claim.Intent.Scope.ChurchId, claim.LocalDate) ??
                throw new InvalidOperationException("祝福已完成但原日額度列查無。");
            var priorCounts = ReadCounts(priorDaily);
            if (targetState == Accepted && priorCounts.Accepted < 1)
                throw new InvalidOperationException("祝福已接受但日額度 accepted 計數缺漏。");
            return;
        }
        if (currentState != Pending) throw new InvalidOperationException("祝福終態不可覆寫或回退。");

        var daily = ReadDaily(service, claim.Intent.Scope.ChurchId, claim.LocalDate) ??
            throw new InvalidOperationException("祝福原日額度列查無，不能結算保留槽。");
        var counts = ReadCounts(daily);
        if (counts.Reserved < 1) throw new InvalidOperationException("祝福原日額度沒有可結算的保留槽。");
        var updatedAnnual = new Entity(AnnualTable, annual.Id)
        {
            RowVersion = annual.RowVersion,
            ["new_deliverystate"] = new OptionSetValue(targetState),
            ["new_result"] = new OptionSetValue(ToResult(result))
        };
        if (result == GreetingDeliveryOutcome.Accepted)
            updatedAnnual["new_senton"] = DateTime.UtcNow;
        var commands = new OrganizationRequestCollection
        {
            CreateDailyUpdate(daily, null, counts.Reserved - 1,
                result == GreetingDeliveryOutcome.Accepted ? checked(counts.Accepted + 1) : counts.Accepted),
            new UpdateRequest { Target = updatedAnnual, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches }
        };
        ExecuteTransaction(service, commands);
        var saved = ReadAnnual(service, claim.Intent);
        if (saved?.Id != claim.ReservationId || ReadState(saved) != targetState)
            throw new InvalidOperationException("祝福年意圖終態讀回不符。");
        _ = ReadDaily(service, claim.Intent.Scope.ChurchId, claim.LocalDate) ??
            throw new InvalidOperationException("祝福終態提交後日額度原鍵讀回失敗。");
    }

    /// <summary>建立有界日額度初列。年意圖與此 Create 會在同一跨程序交易提交。</summary>
    private static Entity CreateDaily(GreetingReserveRequest request, int reserved)
    {
        var row = new Entity(DailyTable)
        {
            ["new_name"] = DailyName(request.Intent.Scope.ChurchId, request.LocalDate),
            ["new_tenantid"] = new EntityReference("account", request.Intent.Scope.ChurchId),
            ["new_localdate"] = request.LocalDate,
            ["new_reservedcount"] = reserved,
            ["new_acceptedcount"] = 0,
            ["new_policyversion"] = request.PolicyVersion.ToString("D19", CultureInfo.InvariantCulture),
            ["statecode"] = new OptionSetValue(0)
        };
        if (request.MaximumPerDay is { } maximum) row["new_maximumcount"] = maximum;
        return row;
    }

    /// <summary>以日額度原 RowVersion 建立 CAS 更新，不允許以本機鎖取代跨程序並行保證。</summary>
    private static UpdateRequest CreateDailyUpdate(Entity current, GreetingReserveRequest? request,
        int reserved, int accepted)
    {
        if (current.RowVersion is not { Length: > 0 } version)
            throw new InvalidOperationException("祝福日額度缺少 RowVersion。");
        var target = new Entity(DailyTable, current.Id)
        {
            RowVersion = version,
            ["new_reservedcount"] = reserved,
            ["new_acceptedcount"] = accepted
        };
        if (request is { } value)
        {
            target["new_maximumcount"] = value.MaximumPerDay;
            target["new_policyversion"] = value.PolicyVersion.ToString("D19", CultureInfo.InvariantCulture);
        }
        return new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>建立年意圖列並將重試識別綁定原 deterministic operation GUID。</summary>
    private static Entity CreateAnnual(GreetingReserveRequest request, int deliverystate)
    {
        var operationId = request.Intent.GetRetryKey();
        return new Entity(AnnualTable)
        {
            ["new_name"] = "Gs2Greeting:" + operationId.ToString("N"),
            ["new_tenantid"] = new EntityReference("account", request.Intent.Scope.ChurchId),
            ["new_contactid"] = new EntityReference("contact", request.Intent.ContactId),
            ["new_eventtype"] = new OptionSetValue((int)request.Intent.Kind),
            ["new_year"] = request.Intent.Year,
            ["new_cardcode"] = request.CardCode,
            ["new_deliveryoperationid"] = operationId.ToString("D"),
            ["new_deliverystate"] = new OptionSetValue(deliverystate),
            ["new_result"] = new OptionSetValue(deliverystate == Pending ? Pending : Rejected),
            ["new_localdate"] = request.LocalDate,
            ["new_policyversion"] = request.PolicyVersion.ToString("D19", CultureInfo.InvariantCulture),
            ["statecode"] = new OptionSetValue(0)
        };
    }

    /// <summary>只允許單次 non-empty ExecuteTransaction 回應；沒有部分成功回退或盲目重送。</summary>
    private static void ExecuteTransaction(IOrganizationService service, OrganizationRequestCollection requests)
    {
        if (requests.Count is < 1 or > 2) throw new InvalidOperationException("祝福原子交易命令數超出界限。");
        if (service.Execute(new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false }) is not ExecuteTransactionResponse)
            throw new InvalidOperationException("D365 未確認祝福原子交易。");
    }

    /// <summary>以正式列欄位建立脫離 SDK 物件的純 claim，狀態不含身份或收件資料。</summary>
    private static GreetingReservation ToReservation(Entity row, GreetingIntent intent, bool acquired)
    {
        if (!TryReadDate(row, "new_localdate", out var date) || string.IsNullOrWhiteSpace(row.GetAttributeValue<string>("new_cardcode")))
            throw new InvalidOperationException("祝福原年意圖的原日期或卡片缺漏。");
        var claim = new GreetingClaim(intent, row.Id, date, row.GetAttributeValue<string>("new_cardcode")!);
        var state = ReadState(row) switch
        {
            Pending when acquired => GreetingReservationState.Acquired,
            Pending => GreetingReservationState.Pending,
            Accepted => GreetingReservationState.Accepted,
            Rejected => GreetingReservationState.Failed,
            Revoked or Skipped => GreetingReservationState.Skipped,
            _ => throw new InvalidOperationException("祝福年意圖狀態不在核定集合。")
        };
        return new GreetingReservation(claim, state);
    }

    /// <summary>核對 unknown recovery 的原槽仍存在且保留計數足以涵蓋原 Pending claim。</summary>
    private static void ValidateReconciledReservation(GreetingReservation reservation, Entity daily)
    {
        if (reservation.State is not (GreetingReservationState.Pending or GreetingReservationState.Acquired))
            return;
        if (ReadCounts(daily).Reserved < 1)
            throw new InvalidOperationException("祝福原日額度未保留原在途槽。");
    }

    /// <summary>將 Core 終態映射到明確列出的 Published Choice 數值。</summary>
    private static int ToState(GreetingDeliveryOutcome result) => result switch
    {
        GreetingDeliveryOutcome.Accepted => Accepted,
        GreetingDeliveryOutcome.RejectedBeforeAcceptance => Rejected,
        GreetingDeliveryOutcome.AuthorizationRevoked => Revoked,
        _ => throw new ArgumentOutOfRangeException(nameof(result))
    };

    /// <summary>維持既有三態結果欄，只把精確接受視為已送，其餘明確不送採既有拒絕值。</summary>
    private static int ToResult(GreetingDeliveryOutcome result) => result == GreetingDeliveryOutcome.Accepted ? Accepted : Rejected;

    /// <summary>拒絕未知或未核定狀態數值。</summary>
    private static int ReadState(Entity row) => row.GetAttributeValue<OptionSetValue>("new_deliverystate")?.Value ??
        throw new InvalidOperationException("祝福年意圖缺少 deliverystate。");

    /// <summary>讀正 D19 版次，舊資料或錯型不會被轉成預設值。</summary>
    private static long ReadVersion(Entity row, string field) =>
        TryReadVersion(row, field, out var version)
            ? version : throw new InvalidOperationException($"祝福 {field} 不是有效正 D19。");

    /// <summary>僅接受十九位 ASCII 數字且可表示正 Int64 的版次。</summary>
    private static bool TryReadVersion(Entity row, string field, out long version)
    {
        var value = row.GetAttributeValue<string>(field);
        if (value is { Length: 19 } && value.All(character => character is >= '0' and <= '9') &&
            long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out version) && version > 0)
            return true;
        version = 0;
        return false;
    }

    /// <summary>檢查原地額度的計數有界且非負。</summary>
    private static (int Reserved, int Accepted) ReadCounts(Entity row)
    {
        if (!row.Attributes.Contains("new_reservedcount") || !row.Attributes.Contains("new_acceptedcount"))
            throw new InvalidOperationException("祝福日額度計數欄缺漏。");
        var reserved = row.GetAttributeValue<int>("new_reservedcount");
        var accepted = row.GetAttributeValue<int>("new_acceptedcount");
        if (reserved < 0 || accepted < 0) throw new InvalidOperationException("祝福日額度計數為負值。");
        return (reserved, accepted);
    }

    /// <summary>將 Published UserLocal DateOnly 的 SDK UTC 值還原為台北曆日，不依賴工作站時區。</summary>
    private static bool TryReadDate(Entity row, string field, out DateTime date)
    {
        if (row.GetAttributeValue<DateTime?>(field) is { } value)
        {
            try
            {
                DateTime? taipei = value.Kind switch
                {
                    DateTimeKind.Utc => new DateTimeOffset(value).ToOffset(TimeSpan.FromHours(8)).DateTime,
                    DateTimeKind.Unspecified => value,
                    _ => null
                };
                if (taipei is { } local && local.TimeOfDay == TimeSpan.Zero)
                {
                    date = DateTime.SpecifyKind(local.Date, DateTimeKind.Unspecified);
                    return true;
                }
            }
            catch (ArgumentOutOfRangeException)
            {
                // 超出可表示的台北日期範圍視為無效 Published 值，不讓轉換溢位變成預設日期。
            }
        }
        date = default;
        return false;
    }

    /// <summary>產生 deterministic 的日額度顯示名稱，正式唯一性仍由 D365 Active alternate key 保證。</summary>
    private static string DailyName(Guid tenantId, DateTime date) =>
        FormattableString.Invariant($"Gs2GreetingDailyCap:{tenantId:N}:{date:yyyyMMdd}");

    /// <summary>檢查 intent 對固定組織與曆年有效；組織及教會必須由伺服器權威提供。</summary>
    private static void ValidateIntent(GreetingIntent intent)
    {
        if (intent.Scope.OrganizationId != D365GreetingSchemaCapability.GoodsShepherd20Organization ||
            intent.Scope.ChurchId == Guid.Empty || intent.ContactId == Guid.Empty || intent.Year is < 1 or > 9999 ||
            !Enum.IsDefined(typeof(GreetingEventKind), (int)intent.Kind))
            throw new ArgumentException("祝福原年意圖範圍無效。", nameof(intent));
        _ = intent.GetRetryKey();
    }

    /// <summary>Validate reserve 的日期、卡片、上限與政策版次，阻止無界資料或非原日交易。</summary>
    private static void ValidateRequest(GreetingReserveRequest request)
    {
        ValidateIntent(request.Intent);
        if (request.LocalDate.Kind != DateTimeKind.Unspecified || request.LocalDate.TimeOfDay != TimeSpan.Zero ||
            request.LocalDate.Year != request.Intent.Year || request.CardCode is not { Length: > 0 and <= 50 } ||
            request.MaximumPerDay is <= 0 || request.PolicyVersion <= 0)
            throw new ArgumentException("祝福額度保留輸入無效。", nameof(request));
    }

    /// <summary>確保完成請求保留原教會、Contact、年度、日槽與卡片形狀。</summary>
    private static void ValidateClaim(GreetingClaim claim)
    {
        ValidateIntent(claim.Intent);
        if (claim.ReservationId == Guid.Empty || claim.LocalDate.Kind != DateTimeKind.Unspecified ||
            claim.LocalDate.TimeOfDay != TimeSpan.Zero || claim.LocalDate.Year != claim.Intent.Year ||
            claim.CardCode is not { Length: > 0 and <= 50 })
            throw new ArgumentException("祝福原 claim 無效。", nameof(claim));
    }
}
