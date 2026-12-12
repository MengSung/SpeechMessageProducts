/*
檔案整體說明
目的與定位：CX-034 F12 彩排基準帳戶保留識別的同步 Update 守門。保留識別由核定的父交易經子 Create 首次寫入，不能經帳戶更新新增、改寫或清除。
主要流程：先核對固定 goodshepherd20 正式身分及同步階段 20 的 account Update，確定 context 和 Target 為同一主鍵。Target 若明示帶入保留欄，即使為 null 或原值也拒絕。沒有此欄的一般更新原樣交還平台。
使用邊界與維護：只借用當次 Xrm 上下文，無 SDK 服務、連線、背景工作、快取、I/O 或重試。平台負責事務回滾與資源釋放。C-041 子 Create、Merge、Delete 等其他訊息的保護由其各自守門，實機需核對完整註冊矩陣。
*/
using System;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.F12.Plugins;

/// <summary>以獨立組件在核定測試組織的同步 account Update 拒絕直接指定彩排基準保留欄。</summary>
public sealed class F12AccountBaselineUpdateGuardPlugin : IPlugin
{
    private const string Organization = "goodshepherd20";
    private const string Account = "account";
    private const string BaselineColumn = "new_f12rehearsalbaselineid";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>只借用這次平台 context。未知、錯範圍或明示保留欄更新時拋固定錯誤，交平台終止事務。</summary>
    /// <param name="serviceProvider">平台持有的服務提供者，僅取當次執行上下文。</param>
    public void Execute(IServiceProvider serviceProvider)
    {
        if (serviceProvider?.GetService(typeof(IPluginExecutionContext)) is not IPluginExecutionContext context ||
            context.OrganizationId != OrganizationId || context.OrganizationName != Organization ||
            context.Stage != 20 || context.Mode != 0 || !context.IsInTransaction ||
            context.MessageName != "Update" || context.PrimaryEntityName != Account ||
            !context.InputParameters.TryGetValue("Target", out var input) || input is not Entity target ||
            target.LogicalName != Account || target.Id == Guid.Empty || context.PrimaryEntityId != target.Id)
            throw Rejected();

        // Attributes 的存在本身就是更新意圖。明示 null 與同值也不能取得一般寫入權限。
        foreach (var key in target.Attributes.Keys)
            if (string.Equals(key, BaselineColumn, StringComparison.OrdinalIgnoreCase))
                throw Rejected();
    }

    /// <summary>傳回可判定但不帶帳戶主鍵、欄位內容或執行人資料的拒絕碼。</summary>
    private static InvalidPluginExecutionException Rejected() => new("GS2_F12_BASELINE_UPDATE_REJECTED");
}
