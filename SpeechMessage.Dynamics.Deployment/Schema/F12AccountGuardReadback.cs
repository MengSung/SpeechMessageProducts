/*
檔案整體說明
目的與定位：CX-034 父動作首寫前的專屬組件與帳戶同步步驟唯讀查證。由 F12 部署器在同一已驗 goodshepherd20 SDK 租約內呼叫。
主要流程：先按固定組件名和正式 ID 驗同一資料版本的內容雜湊與父型別，再逐一繫結子 Create 和保留欄 Update 型別、正式訊息、account 篩選器與唯一啟用步驟。
信任與隔離：條件由本檔固定，結果仍重驗正式查閱、範圍、同步階段、部署位置、執行身份及欄位過濾。
型別存在不能證明步驟有效；不接受呼叫端指定替代步驟或以第一筆代替未讀完整的結果。
生命週期與驗證：全部最多十一個有界單頁查詢，借用呼叫端同步服務與取消權。只在單次雜湊持有不超過 4 MiB 的組件內容緩衝，結束立即清除。無重試、快取或背景工作，
SDK fault 向外保留，租約由部署器外層回收；只輸出當次純值。合成案例注入錯篩選、身分、重複及分頁不完整，皆在首寫前拒絕。
*/
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>父動作註冊前重驗專屬組件內容、父入口及兩個帳戶守門，拒絕同名換包或識別漂移。</summary>
internal static class F12AccountGuardReadback
{
    /// <summary>固定的獨立組件名稱，唯讀證據與部署核對共用。</summary>
    internal const string AssemblyName = "SpeechMessage.Dynamics.F12.Plugins";
    /// <summary>固定 stage 30 父入口名稱，需與正式組件內容及唯一類型識別一起對照。</summary>
    internal const string ParentTypeName = "SpeechMessage.Dynamics.Platform.Plugins.F12.F12ParentV2Plugin";
    private const int MaxAssemblyBytes = 4 * 1024 * 1024;
    private const string Account = "account";
    private const string Baseline = "new_f12rehearsalbaselineid";
    private const string ShadowCode = "new_f12protectedcode";
    private const string CreateType = "SpeechMessage.Dynamics.F12.Plugins.F12AccountCreateGuardPlugin";
    private const string UpdateType = "SpeechMessage.Dynamics.F12.Plugins.F12AccountBaselineUpdateGuardPlugin";

    /// <summary>保存正式組件、訊息及同一帳戶步驟的純識別，篩選模式反映伺服器回傳的有效欄位形狀。</summary>
    internal sealed record Guard(string Message, string TypeName, Guid TypeId, Guid MessageId, Guid FilterId,
        Guid StepId, bool AllAttributes);

    /// <summary>重驗組件本輪讀回的資料版本及正式識別。讀取執行檔內容只用於比較雜湊，不保存在回執。</summary>
    internal sealed record AssemblyWitness(Guid AssemblyId, long RowVersion, Guid ParentTypeId, string Sha256);

    /// <summary>同租約讀出的組件及兩個同步守門證據，只能用於正在執行的受控註冊。</summary>
    internal sealed record Witness(AssemblyWitness Assembly, Guard[] Guards);

    /// <summary>只接受與核定內容相符的組件及兩個同步步驟，任何正式識別重用或條件漂移均停止首寫。</summary>
    internal static Witness Read(IOrganizationService service, F12ParentDeploymentPreflight.PluginIdentity parent,
        CancellationToken ct)
    {
        var assembly = ReadAssembly(service, parent, ct);
        var create = ReadGuard(service, parent, "Create", CreateType, ct);
        var update = ReadGuard(service, parent, "Update", UpdateType, ct);
        if (create.TypeId == update.TypeId ||
            create.MessageId == update.MessageId || create.FilterId == update.FilterId || create.StepId == update.StepId)
            throw Invalid();

        return new(assembly, [create, update]);
    }

    /// <summary>先證同名唯一，再依正式主鍵及同世代讀內容；明確重驗父入口的型別主鍵仍屬於該組件。</summary>
    private static AssemblyWitness ReadAssembly(IOrganizationService service,
        F12ParentDeploymentPreflight.PluginIdentity parent, CancellationToken ct)
    {
        var assembly = ReadOne(service, "pluginassembly", new ColumnSet("name", "versionnumber"), ct,
            new ConditionExpression("name", ConditionOperator.Equal, AssemblyName));
        if (assembly.Id != parent.AssemblyId || !TextMatches(assembly, "name", AssemblyName) ||
            !assembly.Attributes.TryGetValue("versionnumber", out var rawVersion) || rawVersion is not long rowVersion ||
            rowVersion <= 0)
            throw Invalid();

        var content = ReadOne(service, "pluginassembly", new ColumnSet("name", "versionnumber", "content"), ct,
            new ConditionExpression("pluginassemblyid", ConditionOperator.Equal, assembly.Id));
        if (content.Id != assembly.Id || !TextMatches(content, "name", AssemblyName) ||
            !content.Attributes.TryGetValue("versionnumber", out var contentVersion) || !Equals(contentVersion, rowVersion) ||
            !content.Attributes.TryGetValue("content", out var rawContent) ||
            HashAssemblyContent(rawContent as string) is not { } sha || sha != parent.AssemblySha256)
            throw Invalid();

        var parentType = ReadPluginType(service, assembly.Id, ParentTypeName, ct);
        if (parentType.Id != parent.TypeId)
            throw Invalid();
        return new(assembly.Id, rowVersion, parentType.Id, sha);
    }

    /// <summary>只接受已核定組件下精確名稱的唯一型別。讀回的正式查閱和型別字串也要吻合。</summary>
    private static Entity ReadPluginType(IOrganizationService service, Guid assemblyId, string typeName, CancellationToken ct)
    {
        var type = ReadOne(service, "plugintype", new ColumnSet("typename", "pluginassemblyid"), ct,
            new ConditionExpression("pluginassemblyid", ConditionOperator.Equal, assemblyId),
            new ConditionExpression("typename", ConditionOperator.Equal, typeName));
        if (!TextMatches(type, "typename", typeName) ||
            !ReferenceMatches(type, "pluginassemblyid", "pluginassembly", assemblyId))
            throw Invalid();
        return type;
    }

    /// <summary>以有界獨占緩衝計算執行檔雜湊。範圍或格式不符回空；不釋出組件本文，finally 清除暫存。</summary>
    internal static string? HashAssemblyContent(string? content)
    {
        if (content is not { Length: > 0 and <= ((MaxAssemblyBytes + 2) / 3) * 4 })
            return null;

        var buffer = new byte[Math.Min(MaxAssemblyBytes, ((content.Length + 3) / 4) * 3)];
        try
        {
            return Convert.TryFromBase64String(content, buffer, out var length) && length > 0
                ? Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, length)))
                : null;
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    /// <summary>從已核定組件的型別出發，再獨立讀回正式訊息與 account 篩選器；任何錯掛有效步驟都拒絕。</summary>
    private static Guard ReadGuard(IOrganizationService service, F12ParentDeploymentPreflight.PluginIdentity parent,
        string message, string typeName, CancellationToken ct)
    {
        var type = ReadPluginType(service, parent.AssemblyId, typeName, ct);
        if (type.Id == parent.TypeId)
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
    private static InvalidDataException Invalid() => new("F12 assembly or account guard registration is absent, ambiguous or does not match.");
}
