/*
檔案整體說明

目的與定位：C-013 核定的 G1 教會資料租戶參照伺服器端守門 Plugin，部署於 獨立 net462 三產品守門組件。
主要功能與流程：由部署工具在各 G1 教會業務實體註冊同步 Create／Update 步驟，單次執行檢查 account lookup 與租戶不可變性；C-035 付款意圖另檢查核定的付款方式與原值。全程不查詢或寫入業務資料。
信任與隔離：註冊設定只固定單一 G1 實體名稱，caller、Target 與 postback 的租戶值不構成授權。Host/F8 仍須驗證操作者對目前教會的權限。Plugin 對資料只借用呼叫上下文，不持有 SDK service、使用者或組織狀態。
失敗處理與資源：失敗拋固定 InvalidPluginExecutionException 使 Dataverse 同步拒絕交易，不附 lookup ID、個資或底層錯誤。沒有快取、static 可變欄位、背景工作或自有 disposable 資源。
維護驗證：離線真 Plugin 測試注入缺值、錯型別、錯目標、PreImage 漂移及錯誤管線；LiveGS2 再驗 direct SDK Create/Update 的伺服器拒絕與自身資料清理。
*/
using System;
using System.Linq;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Platform.Guards;

/// <summary>註冊設定固定單一 G1 新教會資料實體，不保留請求或租戶狀態。</summary>
public sealed class TenantReferenceGuardPlugin : IPlugin
{
    private const string TenantAttribute = "new_tenantid";
    private const string TenantImage = "TenantBefore";
    private const string PaymentIntent = "new_paymentintent";
    private const string ActivationModeAttribute = "new_activationmode";
    private const int PreValidationStage = 10;
    private const int SynchronousMode = 0;
    private readonly string entityName;

    /// <summary>建立本步驟專屬設定；loader 僅可由 phase 9 schema 展開實體名。</summary>
    /// <param name="unsecureConfig">部署工具產生的單欄 JSON，固定本步驟實體。</param>
    public TenantReferenceGuardPlugin(string unsecureConfig)
    {
        // loader 只產生此固定格式。限制內容為 ASCII logical name，避免第二個欄位或 JSON 跳脫改寫目標。
        const string prefix = "{\"entity\":\"";
        const string suffix = "\"}";
        if (unsecureConfig == null || unsecureConfig.Length < prefix.Length + 6 + suffix.Length ||
            unsecureConfig.Length > prefix.Length + 100 + suffix.Length ||
            !unsecureConfig.StartsWith(prefix, StringComparison.Ordinal) ||
            !unsecureConfig.EndsWith(suffix, StringComparison.Ordinal)) throw Rejected();
        var name = unsecureConfig.Substring(prefix.Length, unsecureConfig.Length - prefix.Length - suffix.Length);
        if (!IsValidEntityName(name)) throw Rejected();
        entityName = name;
    }

    /// <summary>同步入口；由 D365 擁有 context 與交易，本外掛不接管或保留服務。</summary>
    /// <param name="serviceProvider">本次 Plugin 事件的服務提供者。</param>
    public void Execute(IServiceProvider serviceProvider)
    {
        if (serviceProvider == null) throw new ArgumentNullException(nameof(serviceProvider));
        var context = serviceProvider.GetService(typeof(IPluginExecutionContext)) as IPluginExecutionContext;
        if (context == null || context.Stage != PreValidationStage || context.Mode != SynchronousMode ||
            !string.Equals(context.PrimaryEntityName, entityName, StringComparison.Ordinal)) throw Rejected();

        if (!context.InputParameters.TryGetValue("Target", out var rawTarget) || rawTarget is not Entity target ||
            !string.Equals(target.LogicalName, entityName, StringComparison.Ordinal)) throw Rejected();

        if (string.Equals(context.MessageName, "Create", StringComparison.Ordinal))
        {
            if (!TryGetTenant(target, out _)) throw Rejected();
            if (entityName == PaymentIntent && !TryGetActivationMode(target, out _))
                throw ActivationModeRejected();
            return;
        }

        if (!string.Equals(context.MessageName, "Update", StringComparison.Ordinal)) throw Rejected();
        if (target.Id == Guid.Empty || context.PrimaryEntityId != target.Id) throw Rejected();
        var changesTenant = target.Attributes.Contains(TenantAttribute);
        var changesActivationMode = entityName == PaymentIntent && target.Attributes.Contains(ActivationModeAttribute);
        if (!changesTenant && !changesActivationMode) return;
        if (context.PreEntityImages == null || !context.PreEntityImages.TryGetValue(TenantImage, out var before) ||
            before == null || before.Id != target.Id || !string.Equals(before.LogicalName, entityName, StringComparison.Ordinal))
            throw changesTenant ? Rejected() : ActivationModeRejected();

        if (changesTenant && (!TryGetTenant(target, out var next) || !TryGetTenant(before, out var previous) ||
            previous.Id != next.Id)) throw Rejected();
        if (changesActivationMode && (!TryGetActivationMode(target, out var nextMode) ||
            !TryGetActivationMode(before, out var originalMode) || nextMode != originalMode))
            throw ActivationModeRejected();
    }

    /// <summary>只接受 new_ 後綴 ASCII schema 身分，不允許設定注入多實體或任意欄位名稱。</summary>
    private static bool IsValidEntityName(string value) => value != null && value.Length is >= 6 and <= 100 &&
        value.StartsWith("new_", StringComparison.Ordinal) &&
        value.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');

    /// <summary>只接受非空 account lookup；不查詢記錄、不推導操作者權限或跨租戶範圍。</summary>
    private static bool TryGetTenant(Entity target, out EntityReference tenant)
    {
        tenant = null!;
        if (!target.Attributes.TryGetValue(TenantAttribute, out var raw) || raw is not EntityReference reference ||
            !string.Equals(reference.LogicalName, "account", StringComparison.Ordinal) || reference.Id == Guid.Empty)
            return false;
        tenant = reference;
        return true;
    }

    /// <summary>只讀 C-035 的兩個正式選項，不將缺值或未核定值視為預設方式。</summary>
    private static bool TryGetActivationMode(Entity entity, out int mode)
    {
        mode = 0;
        if (!entity.Attributes.TryGetValue(ActivationModeAttribute, out var raw) ||
            raw is not OptionSetValue { Value: 100000000 or 100000001 } option)
            return false;
        mode = option.Value;
        return true;
    }

    /// <summary>固定拒絕付款方式缺少或變更，避免回報訂單、資料列或付款資訊。</summary>
    private static InvalidPluginExecutionException ActivationModeRejected() =>
        new("A valid activation mode is required and cannot be changed.");

    /// <summary>固定拒絕訊息不包含組織、租戶、使用者、欄位值或執行期輸入。</summary>
    private static InvalidPluginExecutionException Rejected() =>
        new("A valid tenant reference is required and cannot be changed.");
}
