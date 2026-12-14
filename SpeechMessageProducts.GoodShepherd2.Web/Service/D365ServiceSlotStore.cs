/*
檔案整體說明
目的與定位：提供 G3-3 IServiceSlotStore 的固定 goodshepherd20 D365 adapter 入口。
主要功能與流程：每次名額讀取或提交前先以 RetrieveEntityRequest 讀取 Published new_serviceslot 與
new_slotcandidate，將主鍵、主名稱、擁有權、稽核、欄位型態／長度／必填層級／Lookup 目標／日期行為／Choice 值、RowVersion 與 Active alternate key
轉為純值後交由 D365ServiceTransactionCapability 精確比對。
目前原操作／Channel 關聯及名額、收據、outbox 同交易權威尚未核定，因此通過結構讀取後仍固定 fail closed，
對外邀請介面拒絕寫入。內部排班草稿讀寫與獨立版本比對見 D365ServiceRosterDraft.cs。這個 adapter 只保留 Host 擁有的 manager
與部署快照，不保存 Session、使用者、Channel、SDK 租約或背景工作。
信任邊界與資源生命週期：組織只接受固定 goodshepherd20；每次 metadata 讀取借用單一短期 lease，
由共用 lease helper 驗證組織、取消時中止並在返回前 Dispose。缺權威時以不含資料內容的固定例外拒絕，
避免把未驗證的資料端能力暴露給 Core 或呼叫端。
失敗與驗證：離線組合測試可注入 Published capability reader 驗證先做結構閘門、後 fail closed；
合成通過不代表 goodshepherd20 已完成正式交易、權限或 LiveGS2 驗收。
*/
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.Service;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Service;

/// <summary>固定 goodshepherd20 的 IServiceSlotStore；原事件權威未齊時拒絕對外邀請，草稿交易只在內部執行。</summary>
internal sealed partial class D365ServiceSlotStore : IServiceSlotStore
{
    internal static readonly Guid GoodsShepherd20Organization =
        Guid.Parse("ec4d281b-bbe7-f111-8cce-00155d007916");
    private readonly Func<CancellationToken, IReadOnlyDictionary<string, D365ServiceEntityShape>> readPublished;
    private readonly IDataverseConnectionManager? manager;

    /// <summary>建立正式 adapter；manager 只由本物件借用，租約仍由共用 helper 擁有。</summary>
    internal D365ServiceSlotStore(IDataverseConnectionManager manager, SchedulingOptions deployment)
    {
        this.manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _ = ValidateDeployment(deployment);
        readPublished = ct => GoodShepherd2SchedulingCrmLease.Execute(manager, GoodsShepherd20Organization,
            service => ReadPublished(service, ct, "new_serviceslot", "new_slotcandidate"), ct);
    }

    /// <summary>建立離線測試用 adapter，不建立 SDK 連線或保存可變資料。</summary>
    internal D365ServiceSlotStore(Func<CancellationToken, IReadOnlyDictionary<string, D365ServiceEntityShape>> readPublished,
        Guid organizationId)
    {
        this.readPublished = readPublished ?? throw new ArgumentNullException(nameof(readPublished));
        if (organizationId != GoodsShepherd20Organization)
            throw new InvalidOperationException("服事名額 adapter 只能使用固定 goodshepherd20 組織。");
    }

    /// <summary>原事件收據查詢先驗 Published 能力，權威缺件時固定拒絕。</summary>
    public Task<ServiceInvitationReceipt?> ReadReceiptAsync(ServiceInvitationCommand command, CancellationToken ct)
    {
        ValidateCommand(command);
        EnsureUnavailable(nameof(ReadReceiptAsync), ct);
        return Task.FromResult<ServiceInvitationReceipt?>(null);
    }

    /// <summary>名額查詢先驗 Published 能力，未核定原事件／Channel 時不查資料列。</summary>
    public Task<ServiceSlotSnapshot?> ReadSlotAsync(ServiceInvitationCommand command, CancellationToken ct)
    {
        ValidateCommand(command);
        EnsureUnavailable(nameof(ReadSlotAsync), ct);
        return Task.FromResult<ServiceSlotSnapshot?>(null);
    }

    /// <summary>名額提交先驗 Published 能力，沒有同交易 outbox 權威時不送任何 D365 寫入。</summary>
    public Task<ServiceSlotCommitOutcome> TryCommitAsync(ServiceSlotMutation mutation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        ValidateCommand(mutation.Command);
        EnsureUnavailable(nameof(TryCommitAsync), ct);
        return Task.FromResult(ServiceSlotCommitOutcome.Rejected);
    }

    /// <summary>讀取指定的 Published metadata，將 SDK 欄位轉成比較器使用的穩定型別。</summary>
    private static Dictionary<string, D365ServiceEntityShape> ReadPublished(IOrganizationService service,
        CancellationToken ct, params string[] tables)
    {
        var result = new Dictionary<string, D365ServiceEntityShape>(StringComparer.Ordinal);
        foreach (var logicalName in tables)
        {
            ct.ThrowIfCancellationRequested();
            var response = service.Execute(new RetrieveEntityRequest
            {
                LogicalName = logicalName,
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                RetrieveAsIfPublished = false
            }) as RetrieveEntityResponse;
            if (response?.EntityMetadata is not { } metadata || metadata.LogicalName != logicalName)
                continue;
            var attributes = metadata.Attributes?.Where(attribute => attribute?.LogicalName is not null)
                .ToDictionary(attribute => attribute!.LogicalName!, DescribeAttribute, StringComparer.Ordinal)
                ?? new Dictionary<string, D365ServiceAttributeShape>(StringComparer.Ordinal);
            var keys = metadata.Keys?.Where(key => key?.LogicalName is not null)
                .Select(key => new D365ServiceKeyShape(key!.LogicalName!,
                    key.KeyAttributes?.ToArray() ?? Array.Empty<string>(),
                    key.EntityKeyIndexStatus == EntityKeyIndexStatus.Active)).ToArray()
                ?? Array.Empty<D365ServiceKeyShape>();
            result[logicalName] = new D365ServiceEntityShape(logicalName, metadata.PrimaryIdAttribute,
                metadata.PrimaryNameAttribute, metadata.OwnershipType, metadata.IsAuditEnabled?.Value,
                attributes, keys, metadata.IsOptimisticConcurrencyEnabled == true);
        }
        return result;
    }

    /// <summary>將 SDK metadata CLR 類型轉成不含版本細節的比較器名稱。</summary>
    private static D365ServiceAttributeShape DescribeAttribute(AttributeMetadata attribute)
    {
        var typeName = attribute switch
        {
            LookupAttributeMetadata => "Lookup",
            IntegerAttributeMetadata => "Integer",
            PicklistAttributeMetadata => "Picklist",
            DateTimeAttributeMetadata => "DateTime",
            StringAttributeMetadata => "String",
            MemoAttributeMetadata => "Memo",
            _ => attribute.GetType().Name.Replace("AttributeMetadata", string.Empty, StringComparison.Ordinal)
        };
        var maxLength = attribute is StringAttributeMetadata text ? text.MaxLength : null;
        IReadOnlyList<string> targets = attribute is LookupAttributeMetadata lookup
            ? Array.AsReadOnly((lookup.Targets ?? Array.Empty<string>()).OrderBy(target => target, StringComparer.Ordinal).ToArray())
            : Array.Empty<string>();
        var dateTime = attribute as DateTimeAttributeMetadata;
        IReadOnlyList<int> options = attribute is PicklistAttributeMetadata { OptionSet.Options: { } optionSet }
            ? Array.AsReadOnly(optionSet.Where(option => option?.Value is not null).Select(option => option!.Value!.Value)
                .OrderBy(value => value).ToArray())
            : Array.Empty<int>();
        var range = attribute as IntegerAttributeMetadata;

        return new D365ServiceAttributeShape(typeName, maxLength, attribute.RequiredLevel?.Value, targets,
            dateTime?.DateTimeBehavior?.Value, dateTime?.Format?.ToString(), options, range?.MinValue, range?.MaxValue,
            attribute.IsAuditEnabled?.Value);
    }

    /// <summary>固定部署只接受 GoodShepherd2 與 goodshepherd20。</summary>
    private static SchedulingOptions ValidateDeployment(SchedulingOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Product != GoodShepherd2Product.Name || value.OrganizationId != GoodsShepherd20Organization)
            throw new InvalidOperationException("服事名額 adapter 只能使用固定 goodshepherd20 部署。");
        return value;
    }

    /// <summary>命令必須帶完整組織、教會、Channel、名額與原事件識別。</summary>
    private static void ValidateCommand(ServiceInvitationCommand command)
    {
        if (command.Key.OrganizationId == Guid.Empty || command.Key.ChurchId == Guid.Empty ||
            command.Key.ChannelId == Guid.Empty || command.Key.SlotId == Guid.Empty || command.EventId == Guid.Empty ||
            command.ExpectedRowVersion <= 0 || command.Key.OrganizationId != GoodsShepherd20Organization)
            throw new ArgumentException("服事名額命令缺少固定 goodshepherd20 範圍。", nameof(command));
    }

    /// <summary>結構讀取成功也不足以啟用未核定的原操作／Channel 與同交易 outbox。</summary>
    private void EnsureUnavailable(string operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var missing = D365ServiceTransactionCapability.FindMissing(readPublished(ct), false, false);
        if (missing.Count == 0)
            missing = ["original-operation-channel-correlation:unverified",
                "slot-receipt-outbox-atomic-transaction:unverified"];
        throw new D365ServiceSlotStoreUnavailableException(operation, missing);
    }
}

/// <summary>服務名額資料端尚未具備完整交易權威時的固定拒絕結果。</summary>
internal sealed class D365ServiceSlotStoreUnavailableException(string operation, IEnumerable<string> blockers)
    : InvalidOperationException($"G3-3 {operation} 已 fail closed：{string.Join("；", blockers)}")
{
    /// <summary>固定操作名稱，供離線測試與診斷分類使用。</summary>
    internal string Operation { get; } = operation;

    /// <summary>不含資料列、Contact、Channel 或 SDK 例外本文的阻斷摘要。</summary>
    internal IReadOnlyList<string> Blockers { get; } = Array.AsReadOnly(blockers.ToArray());
}
