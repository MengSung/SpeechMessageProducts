/*
檔案整體說明
目的與定位：CX-034 受限 F12 父動作的同步 account Create 子守門。只允許同交易預先登記的帳戶主鍵、原案、回合及保留識別。
主要流程：先核對固定 goodshepherd20 與 stage 20。既有一般 Create 在未帶 F12 專用欄時維持原流程。F12 Create 則要求真實相鄰父管線、同關聯、同 SDK 執行者，按父操作提示重讀持久回合、原保留及核准原案。
信任與隔離：Target、輸入與 SharedVariables 都不是核准來源。只借用平台按 context.UserId 建立的當次 SDK 服務，從同一同步事務讀原保留；任何畸形、未核准或不明 SDK 結果均拒絕，沒有另開連線或重送。
使用邊界與維護：無全域可變狀態、快取、背景工作與自有可釋放資源，平台負責交易回滾與服務生命週期。此入口需獨立簽署與註冊，再以同輪實機證明父子交易，不能以離線測試取代。
*/
using System;
using Microsoft.Xrm.Sdk;
using SpeechMessage.Dynamics.Platform.Plugins.F12;

namespace SpeechMessage.Dynamics.F12.Plugins;

/// <summary>受控測試組件的同步子 Create 入口。跨組織、錯父動作與未核定專用欄皆失敗。</summary>
public sealed class F12AccountCreateGuardPlugin : IPlugin
{
    /// <summary>由平台擁有同步事務和服務，入口只讀同一原案、回合及保留資料，禁止據 caller 參數派發權限。</summary>
    /// <param name="serviceProvider">本次 SDK 管線提供的服務來源。</param>
    public void Execute(IServiceProvider serviceProvider)
    {
        if (serviceProvider?.GetService(typeof(IPluginExecutionContext)) is not IPluginExecutionContext context ||
            context.OrganizationId != F12Organization.Id || context.OrganizationName != F12Organization.Name ||
            context.Stage != 20 || context.Mode != 0 || !context.IsInTransaction ||
            context.MessageName != "Create" || context.PrimaryEntityName != "account" ||
            !context.InputParameters.TryGetValue("Target", out var input) || input is not Entity { LogicalName: "account" } target)
            throw Rejected();

        var parent = context.ParentContext;
        if (parent?.MessageName != F12ParentRequest.CreateMessage)
        {
            foreach (var key in target.Attributes.Keys)
                if (string.Equals(key, F12AccountCreation.RehearsalBaseline, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(key, F12AccountCreation.ProtectedCode, StringComparison.OrdinalIgnoreCase))
                    throw Rejected();
            return;
        }

        if (context.Depth != 2 || context.CorrelationId == Guid.Empty ||
            parent.CorrelationId != context.CorrelationId || parent.UserId != context.UserId ||
            parent.InitiatingUserId != context.InitiatingUserId || target.Id == Guid.Empty ||
            serviceProvider.GetService(typeof(IOrganizationServiceFactory)) is not IOrganizationServiceFactory factory)
            throw Rejected();

        var request = F12ParentRequest.ReadV2(parent);
        var service = factory.CreateOrganizationService(context.UserId);
        if (service is null)
            throw Rejected();
        var approval = F12RoundGrantReader.Read(service, parent, request.Scope);
        if (approval is null)
            throw Rejected();
        var reservation = new F12ReservationStore(service, context).Find(request.ReservationId);
        if (reservation is null || reservation.Scope != request.Scope || reservation.Authorization != approval.Authorization ||
            reservation.CreateOperation != request.Operation || reservation.CreateRequestGeneration != request.Generation ||
            reservation.Generation != request.Generation + 1)
            throw Rejected();

        var application = F12OriginalApplicationReader.Read(service, approval.Authorization, request.Scope, approval);
        if (application is null || !F12ReservedCreateContext.Allows(context, context.UserId, reservation, application))
            throw Rejected();
    }

    /// <summary>固定代碼不回顯正式帳戶、案件、權限或 SDK 資料。</summary>
    private static InvalidPluginExecutionException Rejected() => new("GS2_F12_RESERVED_ACCOUNT_CREATE_REJECTED");
}
