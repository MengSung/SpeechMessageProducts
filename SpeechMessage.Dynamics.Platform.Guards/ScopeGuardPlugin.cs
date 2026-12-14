/*
檔案整體說明
目的與定位：好牧人 phase 12 額度快照與 phase 13 匿名問卷答案均由父記錄界定範圍。為補足 SDK 建立時
可能略過 ApplicationRequired 的情形，本獨立外掛在 goodshepherd20 同步 PreValidation 拒絕缺少父參照的列。
主要流程：依固定註冊設定選定資料表與必要查閱，核對組織複本、Create 步驟和 Target，再檢查父表與非空主鍵。
信任與隔離：平台負責查閱存在性，呼叫端另驗業務授權。外掛實例只保留清冊常數，可供並行事件共用。
資源與失敗處理：SDK 擁有事件上下文，方法返回或拋錯即結束借用，不持有連線、交易或使用者資料。
錯誤只回傳固定訊息，由合成測試驗證拒絕原因，部署後另以實機案例確認步驟及候選列回收。
*/
using System;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Scope.Guards;

/// <summary>限定兩個只在新增時驗證的步驟，各步驟使用固定父表及欄位，禁止設定任意查閱規則。</summary>
public sealed class ScopeGuardPlugin : IPlugin
{
    private readonly string entity;
    private readonly string field;
    private readonly string parent;

    /// <summary>精確比對部署清冊的完整設定，避免誤用相同父表的其他步驟或從外部引入額外欄名。</summary>
    public ScopeGuardPlugin(string unsecureConfig)
    {
        switch (unsecureConfig)
        {
            case "{\"entity\":\"new_platformquotasnapshot\"}":
                entity = "new_platformquotasnapshot";
                field = "new_channelid";
                parent = "new_linechannel";
                break;
            case "{\"entity\":\"new_surveyanswer\"}":
                entity = "new_surveyanswer";
                field = "new_surveyid";
                parent = "new_survey";
                break;
            default:
                throw new InvalidPluginExecutionException("Invalid scope configuration.");
        }
    }

    /// <summary>先驗證組織與同步管線，再拒絕錯誤或欠缺的父參照。固定欄名訊息供實機驗證區分管線錯誤與缺值。</summary>
    public void Execute(IServiceProvider serviceProvider)
    {
        if (serviceProvider?.GetService(typeof(IPluginExecutionContext)) is not IPluginExecutionContext context ||
            context.OrganizationName != "goodshepherd20" ||
            context.OrganizationId != new Guid("ec4d281b-bbe7-f111-8cce-00155d007916") ||
            context.Stage != 10 || context.Mode != 0 || context.MessageName != "Create" ||
            context.PrimaryEntityName != entity ||
            context.InputParameters is not { } parameters || !parameters.TryGetValue("Target", out var raw) ||
            raw is not Entity target || target.LogicalName != entity)
            throw new InvalidPluginExecutionException("Invalid scope pipeline.");

        if (!target.Attributes.TryGetValue(field, out var value) ||
            value is not EntityReference reference || reference.LogicalName != parent || reference.Id == Guid.Empty)
            throw new InvalidPluginExecutionException(field + " is required.");
    }
}
