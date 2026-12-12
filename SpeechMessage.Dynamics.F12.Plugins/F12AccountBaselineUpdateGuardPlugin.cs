/*
檔案整體說明
目的與定位：CX-034 F12 帳戶保留識別與唯一影子代碼的同步 Update 守門。兩欄由核定的父交易經子 Create 建立，禁止經帳戶更新新增、改寫或清除。
主要流程：先核對固定 goodshepherd20 正式身分及同步階段 20 的 account Update，確定 context 和 Target 為同一主鍵。Target 若明示帶入任一受保護欄，即使為 null 或原值也拒絕。一般更新及只寫測試旗標的確認步驟原樣交還平台。
使用邊界與維護：只借用當次 Xrm 上下文，無 SDK 服務、連線、背景工作、快取、I/O 或重試。平台負責事務回滾與資源釋放。正式同步步驟若設欄位篩選，必須包含兩個受保護欄。實機另需查核 Create、Merge、Delete 等其他訊息的完整註冊矩陣。
*/
using System;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Dynamics.Platform.Plugins.F12;

namespace SpeechMessage.Dynamics.F12.Plugins;

/// <summary>以獨立組件在核定測試組織的同步 account Update 拒絕直接指定彩排基準保留欄及唯一影子代碼。</summary>
public sealed class F12AccountBaselineUpdateGuardPlugin : IPlugin
{
    private const string Account = "account";

    /// <summary>只借用這次平台 context。未知、錯範圍或明示受保護欄更新時拋固定錯誤，交平台終止事務。</summary>
    /// <param name="serviceProvider">平台持有的服務提供者，僅取當次執行上下文。</param>
    public void Execute(IServiceProvider serviceProvider)
    {
        if (serviceProvider?.GetService(typeof(IPluginExecutionContext)) is not IPluginExecutionContext context ||
            context.OrganizationId != F12Organization.Id || context.OrganizationName != F12Organization.Name ||
            context.Stage != 20 || context.Mode != 0 || !context.IsInTransaction ||
            context.MessageName != "Update" || context.PrimaryEntityName != Account ||
            !context.InputParameters.TryGetValue("Target", out var input) || input is not Entity target ||
            target.LogicalName != Account || target.Id == Guid.Empty || context.PrimaryEntityId != target.Id)
            throw Rejected();

        // Attributes 的存在本身就是更新意圖。明示 null 與同值也不能取得一般寫入權限。
        foreach (var key in target.Attributes.Keys)
            if (string.Equals(key, F12AccountCreation.RehearsalBaseline, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, F12AccountCreation.ProtectedCode, StringComparison.OrdinalIgnoreCase))
                throw Rejected();
    }

    /// <summary>傳回可判定但不帶帳戶主鍵、欄位內容或執行人資料的拒絕碼。</summary>
    private static InvalidPluginExecutionException Rejected() => new("GS2_F12_BASELINE_UPDATE_REJECTED");
}
