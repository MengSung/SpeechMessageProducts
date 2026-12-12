/*
檔案整體說明
目的與定位：CX-034 父動作首寫前的帳戶同步步驟唯讀查證。由 F12 部署器在同一已驗 goodshepherd20 SDK 租約內呼叫。
主要流程：逐一繫結已核定專屬組件的子 Create 和保留欄 Update 型別、正式訊息、account 篩選器與唯一啟用步驟。
信任與隔離：條件由本檔固定，結果仍重驗正式查閱、範圍、同步階段、部署位置、執行身份及欄位過濾。
型別存在不能證明步驟有效；不接受呼叫端指定替代步驟或以第一筆代替未讀完整的結果。
生命週期與驗證：兩個守門最多八次有界單頁查詢，借用呼叫端同步服務與取消權。無重試、快取或背景工作，
SDK fault 向外保留，租約由部署器外層回收；只輸出當次純值。合成案例注入錯篩選、身分、重複及分頁不完整，皆在首寫前拒絕。
*/
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>在父動作註冊前向組織讀回同一專屬組件的帳戶守門，保護原帳戶識別不受一般操作改寫。</summary>
internal static class F12AccountGuardReadback
{
    private const string Account = "account";
    private const string Baseline = "new_f12rehearsalbaselineid";
    private const string ShadowCode = "new_f12protectedcode";
    private const string CreateType = "SpeechMessage.Dynamics.F12.Plugins.F12AccountCreateGuardPlugin";
    private const string UpdateType = "SpeechMessage.Dynamics.F12.Plugins.F12AccountBaselineUpdateGuardPlugin";

    /// <summary>保存正式組件、訊息及同一帳戶步驟的純識別，篩選模式反映伺服器回傳的有效欄位形狀。</summary>
    internal sealed record Guard(string Message, string TypeName, Guid TypeId, Guid MessageId, Guid FilterId,
        Guid StepId, bool AllAttributes);

    /// <summary>只接受同租約兩個已驗的同步步驟，若型別或步驟重用同一正式識別即停止父動作首寫。</summary>
    internal static Guard[] Read(IOrganizationService service, F12ParentDeploymentPreflight.PluginIdentity parent,
        CancellationToken ct)
    {
        var create = ReadGuard(service, parent, "Create", CreateType, ct);
        var update = ReadGuard(service, parent, "Update", UpdateType, ct);
        if (create.TypeId == update.TypeId ||
            create.MessageId == update.MessageId || create.FilterId == update.FilterId || create.StepId == update.StepId)
            throw Invalid();

        return [create, update];
    }

    /// <summary>從已核定組件的型別出發，再獨立讀回正式訊息與 account 篩選器；任何錯掛有效步驟都拒絕。</summary>
    private static Guard ReadGuard(IOrganizationService service, F12ParentDeploymentPreflight.PluginIdentity parent,
        string message, string typeName, CancellationToken ct)
    {
        var type = ReadOne(service, "plugintype", new ColumnSet("typename", "pluginassemblyid"), ct,
            new ConditionExpression("pluginassemblyid", ConditionOperator.Equal, parent.AssemblyId),
            new ConditionExpression("typename", ConditionOperator.Equal, typeName));
        if (type.Id == parent.TypeId || !TextMatches(type, "typename", typeName) ||
            !ReferenceMatches(type, "pluginassemblyid", "pluginassembly", parent.AssemblyId))
            throw Invalid();

        var sdkMessage = ReadOne(service, "sdkmessage", new ColumnSet("name"), ct,
            new ConditionExpression("name", ConditionOperator.Equal, message));
        if (!TextMatches(sdkMessage, "name", message))
            throw Invalid();

        var filter = ReadOne(service, "sdkmessagefilter", new ColumnSet("sdkmessageid", "primaryobjecttypecode"), ct,
            new ConditionExpression("sdkmessageid", ConditionOperator.Equal, sdkMessage.Id),
            new ConditionExpression("primaryobjecttypecode", ConditionOperator.Equal, Account));
        if (!TextMatches(filter, "primaryobjecttypecode", Account) ||
            !ReferenceMatches(filter, "sdkmessageid", "sdkmessage", sdkMessage.Id))
            throw Invalid();

        // 僅按正式外掛型別查步驟。若先限訊息或階段，錯掛的第二步驟會從完整性核對消失。
        var step = ReadOne(service, "sdkmessageprocessingstep", new ColumnSet("eventhandler", "sdkmessageid",
            "sdkmessagefilterid", "stage", "mode", "statecode", "supporteddeployment", "impersonatinguserid",
            "filteringattributes"), ct, new ConditionExpression("eventhandler", ConditionOperator.Equal, type.Id));
        if (!ReferenceMatches(step, "eventhandler", "plugintype", type.Id) ||
            !ReferenceMatches(step, "sdkmessageid", "sdkmessage", sdkMessage.Id) ||
            !ReferenceMatches(step, "sdkmessagefilterid", "sdkmessagefilter", filter.Id) ||
            !ChoiceMatches(step, "stage", 20) || !ChoiceMatches(step, "mode", 0) ||
            !ChoiceMatches(step, "statecode", 0) || !ChoiceMatches(step, "supporteddeployment", 0) ||
            (step.Attributes.TryGetValue("impersonatinguserid", out var overrideUser) && overrideUser is not null))
            throw Invalid();

        var allAttributes = VerifyAttributeFilter(step, message == "Update");
        return new(message, typeName, type.Id, sdkMessage.Id, filter.Id, step.Id, allAttributes);
    }

    /// <summary>只讀一個有界頁面；若無法證實唯一正式列，呼叫端不能輸出成功證據或送出首次新增。</summary>
    private static Entity ReadOne(IOrganizationService service, string table, ColumnSet columns, CancellationToken ct,
        params ConditionExpression[] conditions)
    {
        ct.ThrowIfCancellationRequested();
        var query = new QueryExpression(table)
        {
            ColumnSet = columns,
            PageInfo = new PagingInfo { PageNumber = 1, Count = 2 }
        };
        foreach (var condition in conditions)
            query.Criteria.AddCondition(condition);

        var result = service.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        if (result is not { MoreRecords: false, Entities.Count: 1 } || result.Entities[0] is not { } row ||
            row.Id == Guid.Empty || row.LogicalName != table)
            throw Invalid();
        return row;
    }

    /// <summary>欄位值必須以 SDK 精確字串讀回；漏欄、別名與不符型別皆視為未證實。</summary>
    private static bool TextMatches(Entity row, string field, string expected) =>
        row.Attributes.TryGetValue(field, out var raw) && raw is string text && text == expected;

    /// <summary>正式查閱須同時符合查閱表名與主鍵，禁止僅用顯示名稱或 Guid 推斷關聯。</summary>
    private static bool ReferenceMatches(Entity row, string field, string table, Guid id) =>
        row.Attributes.TryGetValue(field, out var raw) && raw is EntityReference link &&
        link.LogicalName == table && link.Id == id;

    /// <summary>要求明確的 SDK 選項型別與值，不把缺欄位當成平台預設。</summary>
    private static bool ChoiceMatches(Entity row, string field, int value) =>
        row.Attributes.TryGetValue(field, out var raw) && raw is OptionSetValue choice && choice.Value == value;

    /// <summary>Create 必須覆蓋所有輸入；Update 可覆蓋全部欄位或精確覆蓋兩個不可變的識別欄。</summary>
    private static bool VerifyAttributeFilter(Entity step, bool isUpdate)
    {
        if (!step.Attributes.TryGetValue("filteringattributes", out var raw) || raw is null or "")
            return true;
        if (!isUpdate || raw is not string { Length: <= 128 } filter)
            throw Invalid();

        var attributes = filter.Split(',', StringSplitOptions.TrimEntries);
        if (attributes.Length != 2 || !attributes.Contains(Baseline, StringComparer.OrdinalIgnoreCase) ||
            !attributes.Contains(ShadowCode, StringComparer.OrdinalIgnoreCase))
            throw Invalid();
        return false;
    }

    /// <summary>錯誤訊息不攜帶角色、執行者或外掛設定。正式 SDK fault 由部署器外層原樣處理。</summary>
    private static InvalidDataException Invalid() => new("F12 account guard registration is absent, ambiguous or does not match.");
}
