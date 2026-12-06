/*
檔案整體說明
目的與定位：建立暫定 CX-034 父 Action 第 2 版的唯讀傳輸清冊，重播封存的 9.1 選項證據。
主要流程：確認整份取證雜湊、組織、四個欄位、精確選項與六個名稱的零筆結果，再基於原
強型別清冊產生一份新投影。內部 GUID 的所有傳輸欄改成已核對的 String 並標記標準格式，
版本欄加入全部請求和回應。其他欄位、查閱目標與執行約束由原清冊保留。
使用邊界與維護：唯讀選項證據不能表明權限有效、組合入口或同步交易可用。未知選項、異組織、
既存列或任何原始本文異動均停止。無 SDK、組織服務、CLI 寫入接點、權限操作或背景資源。
呼叫端擁有原檔，記憶體只解析單份有界資料，JsonDocument 同步釋放，輸出無原始資料或可變 SDK 參照。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Kind = SpeechMessage.Dynamics.Deployment.Schema.F12ParentActionDeployment.ValueKind;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>未接部署的唯讀第 2 版清冊。範圍和型別碼由原契約與原始封存證據共同限定。</summary>
internal static class F12ParentWireV2Deployment
{
    /// <summary>固定的 2026-12-06 實機唯讀 v2 取證，與傳輸版本分開驗證。</summary>
    internal const string EvidenceSha256 = "EBEEB2E48A843402B7D6BAB201B517D7A3063434EDDAE8FE01754F72D7B1BBBE";

    /// <summary>明列傳輸選項代碼與原業務型別。有條件回執保持原契約，並標示版本所需固定值。</summary>
    internal sealed record Field(string Name, Kind LogicalKind, int WireType, bool CanonicalGuid, bool MayBeAbsent = false,
        string? ReferenceTarget = null, string? ConstantValue = null, bool AllowsEmptyGuid = false);

    /// <summary>逐動詞的要求與回執輸出欄位。</summary>
    internal sealed record Action(string Name, IReadOnlyList<Field> Request, IReadOnlyList<Field> Response);

    /// <summary>僅供核對的候選，程序啟用、權限及寫入能力不由選項讀回決定。</summary>
    internal sealed record Manifest(string WireVersion, string SourceSha256, string Organization, Guid OrganizationId,
        bool ReadOnly, bool IsFunction, int BindingType, int AllowedCustomProcessingStepType,
        F12ParentActionDeployment.Pipeline Pipeline, IReadOnlyList<string> ComponentTables, string? PluginType,
        string? ExecutePrivilege, IReadOnlyList<Action> Actions);

    /// <summary>只重播固定正式讀回。即使數字相同，未核實的選項在這批候選中不得使用。</summary>
    internal static Manifest Replay(ReadOnlyMemory<byte> evidence)
    {
        if (evidence.Length is < 1 or > 32 * 1024 || Convert.ToHexString(SHA256.HashData(evidence.Span)) != EvidenceSha256)
            throw Invalid();
        using var doc = JsonDocument.Parse(evidence, new JsonDocumentOptions { MaxDepth = 12 });
        var root = doc.RootElement;
        SchemaFiles.RejectDuplicateProperties(root);
        var original = F12ParentActionDeployment.Candidate();
        F12ParentActionDeployment.Validate(original);
        if (root.GetProperty("evidenceVersion").GetInt32() != 2 ||
            root.GetProperty("organization").GetString() != original.Organization ||
            root.GetProperty("organizationId").GetGuid() != original.OrganizationId ||
            root.GetProperty("historicalCapabilitySha256").GetString() != F12ParentActionDeployment.HistoricalSha256 ||
            root.GetProperty("executePrivilegeProven").GetBoolean() || root.GetProperty("synchronousTransactionProven").GetBoolean())
            throw Invalid();
        RequireUnoccupied(root);

        var choices = root.GetProperty("options").EnumerateArray()
            .ToDictionary(row => (row.GetProperty("entity").GetString(), row.GetProperty("attribute").GetString()));
        if (choices.Count != 4) throw Invalid();
        var binding = RequireValue(choices[("customapi", "bindingtype")], 0, "Global");
        var steps = RequireValue(choices[("customapi", "allowedcustomprocessingsteptype")], 0, "None");
        var requestRow = choices[("customapirequestparameter", "type")];
        var responseRow = choices[("customapiresponseproperty", "type")];
        var requestCodes = ReadTypeCodes(requestRow);
        var responseCodes = ReadTypeCodes(responseRow);
        const string version = "2";
        var actions = original.Actions.Select(action =>
        {
            var request = action.Request.Select(field => new Field(field.Name, field.Kind,
                Code(requestCodes, field.Kind), field.Kind == Kind.Guid,
                AllowsEmptyGuid: field.Name == "AccountId" && action.Name is "new_F12BeginReservedCleanup" or "new_F12FinishReservedCleanup"));
            var response = action.Response.Select(field => new Field(field.Name, field.Kind, Code(responseCodes, field.Kind),
                field.Kind == Kind.Guid, field.MayBeAbsent, field.ReferenceTarget));
            return new Action(action.Name,
                Array.AsReadOnly<Field>([new("WireVersion", Kind.String, requestCodes[Kind.String], false, ConstantValue: version), .. request]),
                Array.AsReadOnly<Field>([new("WireVersion", Kind.String, responseCodes[Kind.String], false, ConstantValue: version), .. response]));
        }).ToArray();
        return new(version, EvidenceSha256, original.Organization, original.OrganizationId, original.ReadOnly, original.IsFunction,
            binding, steps, original.Pipeline, original.ComponentTables, original.PluginType, original.ExecutePrivilege,
            Array.AsReadOnly(actions));
    }

    /// <summary>每種型別同時比對已發布的數值及精確語意，且 Guid=12 必須是未觀察到。</summary>
    private static Dictionary<Kind, int> ReadTypeCodes(JsonElement row)
    {
        var guid = FindOption(row, 12);
        if (guid.GetProperty("state").GetString() != "NotObserved" ||
            guid.GetProperty("verifiedMeaning").ValueKind != JsonValueKind.Null)
            throw Invalid();
        return new()
        {
            [Kind.Boolean] = RequireValue(row, 0, "Boolean"),
            [Kind.DateTime] = RequireValue(row, 1, "DateTime"),
            [Kind.EntityReference] = RequireValue(row, 5, "EntityReference"),
            [Kind.Integer] = RequireValue(row, 7, "Integer"),
            [Kind.String] = RequireValue(row, 10, "String")
        };
    }

    /// <summary>將 Guid 轉成已核對的字串選項碼，其他原合約型別只能從已核對集合取得。</summary>
    private static int Code(Dictionary<Kind, int> types, Kind kind) => types[kind == Kind.Guid ? Kind.String : kind];

    /// <summary>單欄已發佈純值與正式標籤均吻合才接受。原始證據不從顯示順位猜值。</summary>
    private static int RequireValue(JsonElement row, int value, string meaning)
    {
        var option = FindOption(row, value);
        if (option.GetProperty("state").GetString() != "VerifiedValueAndLabel" ||
            option.GetProperty("verifiedMeaning").GetString() != meaning)
            throw Invalid();
        return value;
    }

    /// <summary>核對欄位的正式識別與選項的穩定數字唯一性。</summary>
    private static JsonElement FindOption(JsonElement row, int value)
    {
        if (row.GetProperty("state").GetString() != "Observed" || row.GetProperty("attributeId").GetGuid() == Guid.Empty ||
            row.GetProperty("sdkFaultCode").ValueKind != JsonValueKind.Null)
            throw Invalid();
        return row.GetProperty("options").EnumerateArray().Single(option => option.GetProperty("value").GetInt32() == value);
    }

    /// <summary>SDK 訊息及 Custom API 兩份名稱各自零筆。其他元件盤點及可執行性仍未取證。</summary>
    private static void RequireUnoccupied(JsonElement root)
    {
        var messages = root.GetProperty("messages").EnumerateArray().ToArray();
        if (!messages.Select(row => row.GetProperty("name").GetString()).Order(StringComparer.Ordinal)
            .SequenceEqual(F12ParentActionDeployment.NamesToInspect().Order(StringComparer.Ordinal)))
            throw Invalid();
        foreach (var row in messages)
            foreach (var kind in new[] { "message", "customApi" })
            {
                var result = row.GetProperty(kind);
                if (result.GetProperty("observedCount").GetInt32() != 0 || result.GetProperty("state").GetString() != "NotFound" ||
                    result.GetProperty("id").ValueKind != JsonValueKind.Null)
                    throw Invalid();
            }
    }

    /// <summary>固定安全錯誤，不回顯 SDK、角色、資料內容或連線資訊。</summary>
    private static InvalidDataException Invalid() => new("F12 parent Action V2 capability evidence is invalid.");
}
