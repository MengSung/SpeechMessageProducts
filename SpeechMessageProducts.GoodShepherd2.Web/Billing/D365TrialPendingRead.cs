/*
 * 檔案整體說明
 * 目的與定位：G4-2 試用維護排程的原占用讀取。只有固定測試部署中同一帳戶、名額及原試用意圖可以對帳。
 * 保存結果時另以原占用主鍵、操作與欄標識別已提交終態，避免晚到的未知結果改寫原案。
 * 主要流程：依同租戶及世代查唯一占用，查無或已終結才回空值。尚待對帳時要求 CR-A-020 兩欄已發布且
 * 開啟稽核，重驗雙向名額及原單識別，最後重讀各列版本以拒絕組裝期間的競爭，不以目前商戶補歷史欄。
 * 使用邊界與維護：對外只回傳脫離 SDK 的不可變快照，交易用的四列只留在本次租約內，不發送、寫入或取得付款許可。借用外層當次組織租約，
 * 每次查詢至多兩筆，取消或錯誤即交由外層結束租約。無靜態業務資料、快取或背景工作。
 * 離線驗證跨教會、舊世代、空商戶及讀取過程版本漂移。付款意圖的報價幣別不代表銀行回覆的幣別證明。
 */
using System.Globalization;
using LineMessagingProcessor.Core.ChannelPool;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessageProducts.GoodShepherd.Core.Activation;
using SpeechMessageProducts.GoodShepherd.Core.Lifecycle;

namespace SpeechMessageProducts.GoodShepherd2.Web.Billing;

/// <summary>讀回持久占用。排程重入沿用原操作、版本及商戶，與首次送出及取代工作者的權限分離。</summary>
internal sealed partial class D365TrialLifecycleStore
{
    private const string OriginalProfile = "new_originalpaymentprofileid";
    private const string PaymentIntent = "new_paymentintent";

    /// <summary>只供本次 SDK 委派以原版本提交，不能傳給排程或銀行。</summary>
    private sealed record TrialRows(TrialMaintenanceClaim Value, Entity Account, Entity Slot, Entity Intent, Entity Claim);

    /// <summary>帳戶識別拒絕跨教會。只按當前世代定位，未完成原始綁定的歷史單拒絕交付銀行查詢。</summary>
    private static TrialRows? ReadOriginalClaim(IOrganizationService sdk, LifecycleScope scope,
        Guid trialId, CancellationToken ct) =>
        ReadOriginalClaim(sdk, scope, trialId, null, out _, ct);

    /// <summary>只有處理同一原占用的回覆能取得已保存的終態。對帳與一般讀取一律不再交出已完成的占用。</summary>
    private static TrialRows? ReadOriginalClaim(IOrganizationService sdk, LifecycleScope scope,
        Guid trialId, TrialMaintenanceClaim? expected, out TrialLifecycleOutcome? terminal, CancellationToken ct, Action<Entity, long>? onVacant = null)
    {
        terminal = null;
        if (trialId != scope.TenantId) throw new D365TrialLifecycleContractException();
        var account = sdk.Retrieve("account", trialId, new ColumnSet("new_product", "new_istenant", "new_istesttenant",
            "statecode", TrialGeneration, "new_lifecyclestatus", "new_channelslot", "new_trialenddate", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (account.LogicalName != "account" || account.Id != trialId || account.GetAttributeValue<string>("new_product") != Product ||
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 || string.IsNullOrWhiteSpace(account.RowVersion))
            throw new D365TrialLifecycleContractException();
        var version = account.GetAttributeValue<string>(TrialGeneration);
        long generation = ReadPositiveVersion(version);
        var query = new QueryExpression(TrialClaim)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_trialid", "new_generation", "new_operationid", "new_fence",
                "new_claimstatus", "new_action", "new_claimedon", "new_leaseexpireson", "statecode", "versionnumber")
        };
        query.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, trialId);
        query.Criteria.AddCondition("new_trialid", ConditionOperator.Equal, trialId);
        query.Criteria.AddCondition("new_generation", ConditionOperator.Equal, version);
        var rows = sdk.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (rows is { MoreRecords: false, Entities.Count: 0 })
        {
            onVacant?.Invoke(account, generation);
            return null;
        }
        if (rows is not { MoreRecords: false, Entities.Count: 1 } ||
            rows.Entities[0] is not { LogicalName: TrialClaim } claim ||
            !Guid.TryParseExact(claim.GetAttributeValue<string>("new_operationid"), "D", out var operation) ||
            operation == Guid.Empty || !MatchesOperation(claim, trialId, version, operation))
            throw new D365TrialLifecycleContractException();
        var status = claim.GetAttributeValue<OptionSetValue>("new_claimstatus")?.Value;
        if (status is 100000002 or 100000003 or 100000004)
        {
            if (expected != null && status != 100000004 && expected.Trial.Scope == scope &&
                expected.Generation == generation && expected.Trial.Generation == generation &&
                expected.ClaimId == claim.Id && expected.OperationId == operation &&
                expected.Fence == ReadPositiveVersion(claim.GetAttributeValue<string>("new_fence")) &&
                expected.LeaseExpiresAtUtc == ReadUtcInstant(claim, "new_leaseexpireson") &&
                expected.Action is TrialMaintenanceAction.Capture or TrialMaintenanceAction.Cancel &&
                claim.GetAttributeValue<OptionSetValue>("new_action")?.Value ==
                    (expected.Action == TrialMaintenanceAction.Capture ? 100000000 : 100000001))
                terminal = status == 100000002 ? TrialLifecycleOutcome.Applied : TrialLifecycleOutcome.Rejected;
            return null;
        }
        if (status is not (Claimed or 100000001) || claim.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value != 100000002 ||
            account.GetAttributeValue<EntityReference>("new_channelslot") is not { LogicalName: "new_channelslot" } link ||
            link.Id == Guid.Empty) throw new D365TrialLifecycleContractException();
        var action = claim.GetAttributeValue<OptionSetValue>("new_action")?.Value switch
        {
            100000000 => TrialMaintenanceAction.Capture,
            100000001 => TrialMaintenanceAction.Cancel,
            _ => throw new D365TrialLifecycleContractException()
        };
        long fence = ReadPositiveVersion(claim.GetAttributeValue<string>("new_fence"));
        var expiry = ReadUtcInstant(claim, "new_leaseexpireson");
        var claimed = ReadUtcInstant(claim, "new_claimedon");
        var end = ReadUtcInstant(account, "new_trialenddate");
        if (expiry <= claimed || (action == TrialMaintenanceAction.Capture && claimed < end))
            throw new D365TrialLifecycleContractException();

        var (snapshot, slot, intent) = ReadTrialBinding(sdk, scope, account, link, generation, end, ct);
        VerifyReadVersions(sdk, ct, account, slot, claim, intent);
        return new TrialRows(new TrialMaintenanceClaim(snapshot, claim.Id, action)
            { Generation = generation, OperationId = operation, Fence = fence, LeaseExpiresAtUtc = expiry }, account, slot, intent, claim);
    }


    /// <summary>首次領件與重播共用同一個原始商戶、名額及已綁卡意圖的檢查，不採用目前組態代填。</summary>
    private static (TrialLifecycleSnapshot Trial, Entity Slot, Entity Intent) ReadTrialBinding(IOrganizationService sdk,
        LifecycleScope scope, Entity account, EntityReference link, long generation, DateTimeOffset end, CancellationToken ct,
        SlotStatus expectedSlot = SlotStatus.Allocated)
    {
        var trialId = scope.TenantId;
        string version = generation.ToString("D19", CultureInfo.InvariantCulture);
        var slot = sdk.Retrieve("new_channelslot", link.Id, new ColumnSet("new_tenant", "new_channel", "new_slotstatus", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (slot.LogicalName != "new_channelslot" || slot.Id != link.Id || !Links(slot, "new_tenant", "account", trialId) ||
            slot.GetAttributeValue<EntityReference>("new_channel") is not { LogicalName: "new_linechannel" } channel ||
            channel.Id == Guid.Empty || slot.GetAttributeValue<OptionSetValue>("new_slotstatus")?.Value != (int)expectedSlot)
            throw new D365TrialLifecycleContractException();

        RequireOriginalBindingSchema(sdk, ct);
        var orders = new QueryExpression(PaymentIntent)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_product", "new_purpose", "new_activationmode", "new_intentstatus",
                "new_trialsubmissionstage", "new_merchantorderno", "new_amount", OriginalProfile, TrialGeneration, "statecode", "versionnumber")
        };
        orders.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, trialId);
        orders.Criteria.AddCondition("new_purpose", ConditionOperator.Equal, 100000000);
        var intents = sdk.RetrieveMultiple(orders);
        ct.ThrowIfCancellationRequested();
        if (intents is not { MoreRecords: false, Entities.Count: 1 } ||
            intents.Entities[0] is not { LogicalName: PaymentIntent } intent || intent.Id == Guid.Empty ||
            !Links(intent, "new_tenantid", "account", trialId) || intent.GetAttributeValue<string>("new_product") != Product ||
            intent.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            intent.GetAttributeValue<OptionSetValue>("new_purpose")?.Value != 100000000 ||
            intent.GetAttributeValue<OptionSetValue>("new_activationmode")?.Value != 100000000 ||
            intent.GetAttributeValue<OptionSetValue>("new_intentstatus")?.Value != 100000002 ||
            intent.GetAttributeValue<OptionSetValue>("new_trialsubmissionstage")?.Value != (int)TrialSubmissionStage.OrderReserved ||
            intent.GetAttributeValue<string>(TrialGeneration) != version || intent.GetAttributeValue<int>("new_amount") != 1 ||
            intent.GetAttributeValue<string>("new_merchantorderno") != intent.Id.ToString("N") ||
            !Guid.TryParseExact(intent.GetAttributeValue<string>(OriginalProfile), "D", out var profile) || profile == Guid.Empty)
            throw new D365TrialLifecycleContractException();

        var snapshot = new TrialLifecycleSnapshot(scope, trialId, slot.Id, channel.Id, intent.Id.ToString("N"), 1m,
            ActivationService.Currency, end, null, account.RowVersion, TrialLifecycleState.MaintenancePending)
            { Generation = generation, PaymentProfileId = profile };
        return (snapshot, slot, intent);
    }

    /// <summary>兩輪讀取的版本須有共同有效區間。寫入仍以交易內的逐列版本檢查為準。</summary>
    private static void VerifyReadVersions(IOrganizationService sdk, CancellationToken ct, params Entity[] rows)
    {
        // 兩輪讀取必須存在版本一致的交集。此確認只供查詢原單，寫入時仍需在交易中重新做 CAS。
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var latest = sdk.Retrieve(row.LogicalName, row.Id, new ColumnSet("versionnumber"));
            if (string.IsNullOrWhiteSpace(row.RowVersion) || latest.Id != row.Id ||
                latest.LogicalName != row.LogicalName || latest.RowVersion != row.RowVersion)
                throw new D365TrialLifecycleContractException();
        }
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// 讀取保留期內的原試用快照。呼叫者必須是同一教會的有效同工，且帳戶狀態、原名額、原單、世代與保留期限均由本次 SDK 查詢共同確認。
    /// 這個唯讀路徑不建立 claim、不修改名額，也不授予付款或清理權；後續更新仍須由 TryRestoreAsync 以新鮮 RowVersion 交易重驗。
    /// </summary>
    private static TrialLifecycleSnapshot? ReadRetainedSnapshot(IOrganizationService sdk, LifecycleScope scope,
        Guid actorId, CancellationToken ct)
    {
        if (actorId == Guid.Empty) return null;
        var staff = new QueryExpression("new_staffprofile")
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_staffprofileid", "new_tenantid", "new_contactid", "new_isemployee", "statecode", "versionnumber")
        };
        staff.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.TenantId);
        staff.Criteria.AddCondition("new_contactid", ConditionOperator.Equal, actorId);
        var staffRows = sdk.RetrieveMultiple(staff);
        ct.ThrowIfCancellationRequested();
        if (staffRows is not { MoreRecords: false, Entities.Count: 1 } ||
            staffRows.Entities[0] is not { LogicalName: "new_staffprofile" } profile ||
            profile.GetAttributeValue<EntityReference>("new_tenantid") is not { LogicalName: "account", Id: var owner } ||
            owner != scope.TenantId || profile.GetAttributeValue<EntityReference>("new_contactid") is not { LogicalName: "contact", Id: var contact } ||
            contact != actorId || profile.GetAttributeValue<OptionSetValue>("new_isemployee")?.Value != 100000001 ||
            profile.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0)
            return null;

        var account = sdk.Retrieve("account", scope.TenantId, new ColumnSet("new_product", "new_istenant", "new_istesttenant",
            "statecode", TrialGeneration, "new_lifecyclestatus", "new_channelslot", "new_trialenddate", "new_reserveuntil", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (account is not { LogicalName: "account" } || account.Id != scope.TenantId ||
            account.GetAttributeValue<string>("new_product") != Product ||
            account.GetAttributeValue<OptionSetValue>("new_istenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("new_istesttenant")?.Value != 100000001 ||
            account.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            account.GetAttributeValue<OptionSetValue>("new_lifecyclestatus")?.Value != 100000005 ||
            account.GetAttributeValue<EntityReference>("new_channelslot") is not { LogicalName: "new_channelslot", Id: var slotId } ||
            slotId == Guid.Empty || string.IsNullOrWhiteSpace(account.RowVersion)) return null;
        var generation = ReadPositiveVersion(account.GetAttributeValue<string>(TrialGeneration));
        var retainedUntil = ReadUtcInstant(account, "new_reserveuntil");
        var ended = ReadUtcInstant(account, "new_trialenddate");
        var slot = sdk.Retrieve("new_channelslot", slotId, new ColumnSet("new_tenant", "new_channel", "new_slotstatus", "versionnumber"));
        ct.ThrowIfCancellationRequested();
        if (slot is not { LogicalName: "new_channelslot", Id: var actualSlot } || actualSlot != slotId ||
            !Links(slot, "new_tenant", "account", scope.TenantId) ||
            slot.GetAttributeValue<EntityReference>("new_channel") is not { LogicalName: "new_linechannel", Id: var channelId } ||
            channelId == Guid.Empty || slot.GetAttributeValue<OptionSetValue>("new_slotstatus")?.Value != (int)SlotStatus.Allocated)
            return null;
        RequireOriginalBindingSchema(sdk, ct);
        var intents = new QueryExpression(PaymentIntent)
        {
            TopCount = 2,
            ColumnSet = new ColumnSet("new_tenantid", "new_product", "new_purpose", "new_activationmode", "new_intentstatus",
                "new_trialsubmissionstage", "new_merchantorderno", "new_amount", OriginalProfile, TrialGeneration, "statecode", "versionnumber")
        };
        intents.Criteria.AddCondition("new_tenantid", ConditionOperator.Equal, scope.TenantId);
        intents.Criteria.AddCondition("new_purpose", ConditionOperator.Equal, 100000000);
        var rows = sdk.RetrieveMultiple(intents);
        ct.ThrowIfCancellationRequested();
        if (rows is not { MoreRecords: false, Entities.Count: 1 } || rows.Entities[0] is not { LogicalName: PaymentIntent } intent ||
            intent.Id == Guid.Empty || !Links(intent, "new_tenantid", "account", scope.TenantId) ||
            intent.GetAttributeValue<string>("new_product") != Product || intent.GetAttributeValue<OptionSetValue>("statecode")?.Value != 0 ||
            intent.GetAttributeValue<OptionSetValue>("new_purpose")?.Value != 100000000 ||
            intent.GetAttributeValue<OptionSetValue>("new_activationmode")?.Value != 100000000 ||
            intent.GetAttributeValue<OptionSetValue>("new_intentstatus")?.Value != 100000002 ||
            intent.GetAttributeValue<OptionSetValue>("new_trialsubmissionstage")?.Value != (int)TrialSubmissionStage.OrderReserved ||
            intent.GetAttributeValue<string>(TrialGeneration) != generation.ToString("D19", CultureInfo.InvariantCulture) ||
            intent.GetAttributeValue<int>("new_amount") != 1 || intent.GetAttributeValue<string>("new_merchantorderno") != intent.Id.ToString("N") ||
            !Guid.TryParseExact(intent.GetAttributeValue<string>(OriginalProfile), "D", out var profileId) || profileId == Guid.Empty)
            return null;
        return new TrialLifecycleSnapshot(scope, scope.TenantId, slotId, channelId, intent.Id.ToString("N"), 1m,
            ActivationService.Currency, ended, retainedUntil, account.RowVersion!, TrialLifecycleState.Retained)
        { Generation = generation, PaymentProfileId = profileId };
    }

    /// <summary>建立新意圖與查原單共用同一份已發布欄型及稽核契約，資料庫未合批時不猜測欄位。</summary>
    internal static void RequireOriginalBindingSchema(IOrganizationService sdk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var metadata = ReadMetadata(sdk, PaymentIntent);
        ct.ThrowIfCancellationRequested();
        RequireOriginalField(metadata, OriginalProfile, 36);
        RequireOriginalField(metadata, TrialGeneration, 19);
    }

    /// <summary>兩個只新增欄位可以容納歷史空值，但新占用讀回只能使用已發布、啟用稽核的指定字串欄。</summary>
    private static void RequireOriginalField(EntityMetadata metadata, string name, int length)
    {
        if (metadata.Attributes?.Where(a => a.LogicalName == name).Take(2).ToArray() is not
            [StringAttributeMetadata { IsAuditEnabled.Value: true, RequiredLevel.Value: AttributeRequiredLevel.None } field] ||
            field.MaxLength != length) throw new D365TrialLifecycleContractException();
    }

    /// <summary>拒絕溢位、非正數及未補足十九位的歷史表示，避免不同字串映射到同一世代。</summary>
    private static long ReadPositiveVersion(string? value) =>
        value is { Length: 19 } && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) &&
        parsed > 0 && parsed.ToString("D19", CultureInfo.InvariantCulture) == value
            ? parsed : throw new D365TrialLifecycleContractException();

    /// <summary>SDK 未指定 Kind 的 UserLocal 值以 UTC 解讀，拒絕本機時區及缺值，避免機器時區影響到期判定。</summary>
    private static DateTimeOffset ReadUtcInstant(Entity row, string field) =>
        row.GetAttributeValue<DateTime?>(field) is { Kind: not DateTimeKind.Local, Year: >= 1753 } instant
            ? new DateTimeOffset(DateTime.SpecifyKind(instant, DateTimeKind.Utc)) : throw new D365TrialLifecycleContractException();
}
