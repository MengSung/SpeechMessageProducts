/*
 * 檔案整體說明
 *
 * 目的與定位：提供 CX-034 五個 F12 父 Action 的離線部署清冊、契約驗證及 9.1 歷史能力讀回。
 * 主要流程：從固定 goodshepherd20 組織 GUID、動詞、參數及執行管線產生純值映射，分開標記
 * 伺服器輸出欄位與依帳戶狀態才出現的欄位。比對候選全部元件，拒絕別名、外來欄位或中途註冊。
 * 能力來源依原始證據 SHA-256 核對三張 Custom API 系統表、欄型及 SDK 訊息登錄筆數。
 * 使用邊界與維護：階段與執行身分沿用 F12ParentRequest／F12ParentDispatch。不由輸入提供執行身分，
 * 不以 private 或欄位可建旗標取代權限。歷史證據沒有選項數字、外掛類型或有效權限。
 * 本清冊為唯讀候選，不建立 SDK 寫入物件、註冊、呼叫、發布或挑選共用外掛身分。
 * 資源與驗證：單次記憶體解析上限 32 KiB，JsonDocument 同步釋放，輸出只包含固定值。
 * 異組織、重複成員、既有別名、未知類型及來源異動均停止。不保留原檔、服務、帳戶、背景工作或憑證。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>F12 專用的離線 Custom API 映射與驗證，不能交給通用 Plugin 步驟註冊。</summary>
internal static class F12ParentActionDeployment
{
    /// <summary>唯一核定的測試組織名稱，必須與正式 GUID 同時驗證。</summary>
    internal const string Organization = "goodshepherd20";
    /// <summary>2026-12-06 16:57 Asia/Taipei 已封存的 9.1 唯讀取證。</summary>
    internal const string HistoricalSha256 = "B5E6FE94EB645A8DFB4F4322BAC60E3BC115C5D3CBF03748094A9F2E93DD3301";
    private const string LegacyCreateAlias = "F12CreateReservedAccount";
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>未驗證 D365 9.1 選項代碼前只使用符號型別，數值不得當成 SDK Picklist 寫入。</summary>
    internal enum ValueKind { Guid, String, Integer, DateTime, EntityReference, Boolean }

    /// <summary>所有輸入為必須存在的具名欄，型別與父管線強型別解析一致。</summary>
    internal sealed record Input(string Name, ValueKind Kind);

    /// <summary>MayBeAbsent 表示執行期有條件回傳。這是輸出契約，不能寫成未取證的 SDK 欄位。</summary>
    internal sealed record Output(string Name, ValueKind Kind, bool MayBeAbsent = false, string? ReferenceTarget = null);

    /// <summary>每個全域同步 Action 的封閉請求及回執清單。</summary>
    internal sealed record Action(string Name, IReadOnlyList<Input> Request, IReadOnlyList<Output> Response);

    /// <summary>固定主要操作管線與伺服器身分對應；不包含來自 caller 的權限、版本或時間依據。</summary>
    internal sealed record Pipeline(int Stage, int Mode, int Depth, bool RequiresRoot, bool RequiresTransaction,
        bool RequiresCorrelation, bool RequiresAuthorizedRound,
        string ExecutorIdentity, string OperatorIdentity);

    /// <summary>離線部署清冊。實際組合根外掛類型與專用 privilege 留待已核准讀回，不能借用通用登錄。</summary>
    internal sealed record Manifest(string Organization, Guid OrganizationId, bool ReadOnly, string Binding,
        bool IsFunction, string AdditionalProcessing, Pipeline Pipeline, IReadOnlyList<string> ComponentTables,
        string? PluginType, string? ExecutePrivilege, IReadOnlyList<Action> Actions);

    /// <summary>只讀證據含被盤點的正式名稱和歷史雜湊。沒有有效的執行權限或同步交易證明。</summary>
    internal sealed record Capability(string SourceSha256, bool ExecutePrivilegeProven, bool TransactionProven);

    /// <summary>同一次現場盤點投影。SDK 訊息六個名稱各帶筆數，另保存 API、Workflow、步驟及子元件的範圍盤點。</summary>
    internal sealed record Inventory(string Organization, Guid OrganizationId, IReadOnlyDictionary<string, int> SdkMessageCounts,
        bool ComponentInventoryComplete, IReadOnlyList<string> ExistingComponentNames);

    /// <summary>必須盤點的正式父訊息與已知舊別名，舊別名永遠不進部署清冊。</summary>
    internal static IReadOnlyList<string> NamesToInspect() =>
        Array.AsReadOnly<string>([LegacyCreateAlias, .. Candidate().Actions.Select(action => action.Name)]);

    /// <summary>產生每次操作獨有的固定清單。動詞依是否已有保留、確認或清理選擇唯一參數形狀。</summary>
    internal static Manifest Candidate()
    {
        Input[] scope =
        [
            new("ApplicationId", ValueKind.Guid), new("ApplicationVersion", ValueKind.String),
            new("TenantCode", ValueKind.String), new("OperationId", ValueKind.Guid)
        ];
        Input[] reservation = [.. scope, new("ReservationId", ValueKind.Guid), new("Generation", ValueKind.Integer)];
        Input[] account = [.. reservation, new("AccountId", ValueKind.Guid)];
        Output[] receipt =
        [
            new("OrganizationId", ValueKind.Guid), new("RoundId", ValueKind.Guid), new("ApplicationId", ValueKind.Guid),
            new("ApplicationVersion", ValueKind.String), new("TenantCode", ValueKind.String), new("ReservationId", ValueKind.Guid),
            new("Generation", ValueKind.Integer), new("OperationId", ValueKind.Guid), new("ObservedUtc", ValueKind.DateTime)
        ];
        Output[] accountReceipt =
        [
            new("AccountId", ValueKind.Guid), new("AccountVersion", ValueKind.String),
            new("ApplicationLookup", ValueKind.EntityReference, ReferenceTarget: "new_tenantapplication"),
            new("TestTenant", ValueKind.Boolean)
        ];
        Output[] reservationReceipt =
        [
            .. receipt, new("ExpiresUtc", ValueKind.DateTime), new("State", ValueKind.Integer),
            .. accountReceipt.Select(parameter => parameter with { MayBeAbsent = true })
        ];
        return new(Organization, OrganizationId, true, "Global", false, "None",
            new(30, 0, 1, true, true, true, true, "Context.UserId", "Context.InitiatingUserId"),
            Array.AsReadOnly<string>(["customapi", "customapirequestparameter", "customapiresponseproperty"]), null, null,
            Array.AsReadOnly(new Action[]
            {
                new("new_F12ReserveAccount", Array.AsReadOnly(scope), Array.AsReadOnly(reservationReceipt)),
                new("new_F12CreateReservedAccount", Array.AsReadOnly(reservation), Array.AsReadOnly(reservationReceipt)),
                new("new_F12ConfirmReservedAccount", Array.AsReadOnly<Input>([.. account, new("AccountVersion", ValueKind.String)]),
                    Array.AsReadOnly<Output>([.. receipt, new("ConfirmationId", ValueKind.Guid), .. accountReceipt])),
                new("new_F12BeginReservedCleanup", Array.AsReadOnly(account), Array.AsReadOnly(reservationReceipt)),
                new("new_F12FinishReservedCleanup", Array.AsReadOnly(account), Array.AsReadOnly(reservationReceipt))
            }));
    }

    /// <summary>精確驗證離線清冊。集合對比依序號重新排序，拒絕同名重覆、類型或執行語意漂移。</summary>
    internal static void Validate(Manifest manifest)
    {
        var expected = Candidate();
        if (manifest.Organization != expected.Organization || manifest.OrganizationId != expected.OrganizationId ||
            !manifest.ReadOnly || manifest.Binding != expected.Binding || manifest.IsFunction ||
            manifest.AdditionalProcessing != expected.AdditionalProcessing || manifest.Pipeline != expected.Pipeline ||
            manifest.PluginType is not null || manifest.ExecutePrivilege is not null ||
            manifest.ComponentTables is not { Count: 3 } ||
            !manifest.ComponentTables.Order(StringComparer.Ordinal).SequenceEqual(expected.ComponentTables.Order(StringComparer.Ordinal)) ||
            manifest.Actions is not { Count: 5 } || manifest.Actions.Any(action => action is null || action.Name is null))
            throw Invalid();
        var pairs = manifest.Actions.OrderBy(action => action.Name, StringComparer.Ordinal)
            .Zip(expected.Actions.OrderBy(action => action.Name, StringComparer.Ordinal));
        foreach (var (actual, wanted) in pairs)
        {
            if (actual.Name != wanted.Name || actual.Request is null || actual.Response is null ||
                actual.Request.Count != wanted.Request.Count || actual.Response.Count != wanted.Response.Count ||
                actual.Request.Any(parameter => parameter is null) || actual.Response.Any(parameter => parameter is null) ||
                !actual.Request.OrderBy(parameter => parameter.Name, StringComparer.Ordinal)
                    .SequenceEqual(wanted.Request.OrderBy(parameter => parameter.Name, StringComparer.Ordinal)) ||
                !actual.Response.OrderBy(parameter => parameter.Name, StringComparer.Ordinal)
                    .SequenceEqual(wanted.Response.OrderBy(parameter => parameter.Name, StringComparer.Ordinal)))
                throw Invalid();
        }
    }

    /// <summary>
    /// 候選只適用尚未登錄的保留範圍。需由唯讀盤點人提供含舊別名的完整範圍。
    /// 歷史 SDK 訊息的零筆不能替代對 Custom API、Workflow、步驟或子元件的獨立盤點。
    /// </summary>
    internal static void ValidateUnoccupiedScope(Inventory inventory)
    {
        if (inventory.Organization != Organization || inventory.OrganizationId != OrganizationId ||
            !inventory.ComponentInventoryComplete || inventory.ExistingComponentNames is not { Count: 0 })
            throw Invalid();
        RequireAbsentMessages(inventory.SdkMessageCounts);
    }

    /// <summary>
    /// 只識別已保存且雜湊固定的 9.1 取證本文。來源沒有組織 GUID 或元件執行證據，
    /// 因此只能比對 metadata 欄位及歷史 SDK 訊息盤點，不提供環境放行。
    /// </summary>
    internal static Capability InspectHistoricalCapability(ReadOnlyMemory<byte> evidence)
    {
        if (evidence.Length is < 1 or > 32 * 1024 ||
            Convert.ToHexString(SHA256.HashData(evidence.Span)) != HistoricalSha256)
            throw Invalid();
        using var document = JsonDocument.Parse(evidence, new JsonDocumentOptions { MaxDepth = 12 });
        var root = document.RootElement;
        SchemaFiles.RejectDuplicateProperties(root);
        if (root.GetProperty("organization").GetString() != Organization ||
            root.GetProperty("executePrivilegeProven").GetBoolean() || root.GetProperty("synchronousTransactionProven").GetBoolean())
            throw Invalid();
        var tables = root.GetProperty("metadata").EnumerateArray()
            .ToDictionary(row => row.GetProperty("entity").GetString()!, StringComparer.Ordinal);
        RequireFields(tables["customapi"], "customapiid",
            [("uniquename", "String"), ("name", "String"), ("bindingtype", "Picklist"), ("isfunction", "Boolean"),
             ("allowedcustomprocessingsteptype", "Picklist"), ("executeprivilegename", "String"), ("plugintypeid", "Lookup"), ("isprivate", "Boolean")]);
        RequireFields(tables["customapirequestparameter"], "customapirequestparameterid",
            [("customapiid", "Lookup"), ("uniquename", "String"), ("type", "Picklist"), ("isoptional", "Boolean")]);
        RequireFields(tables["customapiresponseproperty"], "customapiresponsepropertyid",
            [("customapiid", "Lookup"), ("uniquename", "String"), ("type", "Picklist")]);
        var names = root.GetProperty("messages").EnumerateArray().ToDictionary(row => row.GetProperty("name").GetString()!,
            row => row.GetProperty("count").GetInt32(), StringComparer.Ordinal);
        RequireAbsentMessages(names);
        return new(HistoricalSha256, false, false);
    }

    /// <summary>逐筆核對正式名稱及舊別名。即使呼叫端字典使用忽略大小寫的比較器，鍵的原文仍必須精確相符。</summary>
    private static void RequireAbsentMessages(IReadOnlyDictionary<string, int> counts)
    {
        var expected = NamesToInspect();
        if (counts is null || counts.Count != expected.Count || counts.Any(pair => pair.Value != 0) ||
            !counts.Keys.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)))
            throw Invalid();
    }

    /// <summary>核對固定正式主鍵和每個已觀察的可讀／可建立欄型。這些旗標不是有效角色或已驗證的 wire 值。</summary>
    private static void RequireFields(JsonElement table, string primary, (string Name, string Kind)[] expected)
    {
        var fields = table.GetProperty("fields").EnumerateArray()
            .ToDictionary(field => field.GetProperty("name").GetString()!, StringComparer.Ordinal);
        if (table.GetProperty("primaryIdAttribute").GetString() != primary || fields.Count != expected.Length)
            throw Invalid();
        foreach (var (name, kind) in expected)
            if (!fields.TryGetValue(name, out var field) || !field.GetProperty("present").GetBoolean() ||
                !field.GetProperty("readable").GetBoolean() || !field.GetProperty("creatable").GetBoolean() ||
                field.GetProperty("kind").GetString() != kind)
                throw Invalid();
    }

    /// <summary>拒絕訊息固定，避免回顯現場名稱、角色與任何未知來源內容。</summary>
    private static InvalidDataException Invalid() => new("F12 parent Action deployment evidence or scope is invalid.");
}
