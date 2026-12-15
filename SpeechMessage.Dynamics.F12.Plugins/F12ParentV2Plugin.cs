/*
檔案整體說明
目的與定位：提供 goodshepherd20 五個受限 F12 父動作共用的 V2 外掛入口，組件與兩個帳戶子守門共同簽署。
主要流程：先由既有解析器核定組織、同步根交易、動詞及輸入，再以管線的執行者借用 SDK，交付持久回合分派器。
分派器在實際分派點重新解析原參數、核對 WhoAmI 和原案清冊，權限及時鐘查證只限本次呼叫。
使用邊界與維護：不得以操作者、空身分或輸入值代替執行者。平台持有服務、逾時及回滾責任，外掛不另開連線、
快取身分、排背景工作或重試。預期業務拒絕只回固定碼，SDK 失敗交還交易管線處理。離線測試核對拒絕及借用次數，
真實身分分離、權限、簽章、父子交易與零殘留須在核准的註冊窗口獨立驗證。
*/
using System;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>無實例狀態的 V2 同步入口。每次由伺服器提供權威身分，拒絕共用上次要求的授權或輸出。</summary>
public sealed class F12ParentV2Plugin : IPlugin
{
    /// <summary>驗證原始管線後才向平台借用確切執行者服務，缺少清冊或證據時拋出失敗以放棄整筆父交易。</summary>
    /// <param name="serviceProvider">D365 為本次交易提供的內容和服務工廠，生命週期由平台管理。</param>
    public void Execute(IServiceProvider serviceProvider)
    {
        if (serviceProvider?.GetService(typeof(IPluginExecutionContext)) is not IPluginExecutionContext context ||
            context.UserId == context.InitiatingUserId)
            throw Rejected();

        try
        {
            _ = F12ParentRequest.ReadV2(context);
            if (context.OutputParameters is not { Count: 0 } ||
                serviceProvider.GetService(typeof(IOrganizationServiceFactory)) is not IOrganizationServiceFactory factory ||
                factory.CreateOrganizationService(context.UserId) is not { } service)
                throw Rejected();

            var authority = new F12DataverseRuntimeAuthority(service, context);
            F12ParentDispatch.RunV2WithPersistedGrant(context, service,
                new F12RuntimeEvidence(service, context, authority));
        }
        catch (InvalidOperationException error) when (error.Message.StartsWith("GS2_F12_", StringComparison.Ordinal))
        {
            throw Rejected();
        }
    }

    /// <summary>避免將原案、主體或回合存在性帶入外部拒絕回覆。</summary>
    private static InvalidPluginExecutionException Rejected() => new("GS2_F12_PARENT_V2_REJECTED");
}
