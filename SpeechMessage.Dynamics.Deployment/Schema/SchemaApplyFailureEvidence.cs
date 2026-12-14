/*
檔案整體說明

目的與定位：保存 schema apply 失敗時的 SDK request 類型與有限 fault detail，供依變更單調查部署失敗。
主要流程：從單次 Execute 呼叫接收 request 與原例外，僅為本機 InvalidDataException 加入遮罩摘要。平台錯誤擷取最多四層 OrganizationServiceFault 的 ErrorCode、Message、TraceText 及少量 ErrorDetails，遮罩常見秘密後以不可覆寫 JSON 回執落檔。
信任邊界：fault 本文可能由伺服器插件或傳輸層回傳，視為不可信且可能含秘密；不保存密碼、token、Authorization 值或未知非純量 ErrorDetails。無法安全解讀的值略過。
資源與隔離：每次 apply 的 SchemaDeploymentEngine 僅持有一個 callback，命令結束即釋放；寫證據失敗不覆蓋原始 SDK 例外。回執使用操作目錄的 CreateNew 原子發布，不覆寫舊證據，本文與集合均有界。
驗證方式：以含合成秘密的 FaultException 測試保留 request 類型、數值碼及一般診斷內容，同時確認秘密字串不出現在 JSON；測試不連 D365。
*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.ServiceModel;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>單次失敗交易的純值診斷，不持有SDK、租約、請求或原始可變 Fault 實體。</summary>
internal sealed record SchemaApplyFailureReceipt(
    DateTimeOffset CapturedUtc,
    string RequestType,
    string ExceptionType,
    IReadOnlyList<SchemaApplyFaultNode> Faults,
    string Diagnostic);

/// <summary>OrganizationServiceFault 的有界安全投影。</summary>
internal sealed record SchemaApplyFaultNode(
    int ErrorCode,
    string ErrorCodeHex,
    string? Message,
    string? TraceText,
    IReadOnlyList<SchemaApplyFaultDetail> ErrorDetails);

/// <summary>只保存經遮罩的純量 fault detail，不序列化未知物件或原始例外資料。</summary>
internal sealed record SchemaApplyFaultDetail(string Key, string Value);

/// <summary>將失敗 SDK request 及安全 fault detail 寫入本次部署操作目錄。</summary>
internal static class SchemaApplyFailureEvidence
{
    private const int MaximumTextLength = 8_192;
    private const int MaximumDetails = 32;
    private static readonly Regex SecretAssignment = new(
        "(?i)(password|passwd|token|secret|authorization|api[_-]?key|api\\s+key|connection[_-]?string|connection\\s+string)\\s*[:=]\\s*[^\\s,;]+",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex SensitiveDetailName = new(
        "(?i)(password|passwd|token|secret|authorization|api[_-]?key|api\\s+key|connection[_-]?string|connection\\s+string)",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex AuthorizationCredential = new("(?i)\\b(?:Bearer|Basic)\\s+[^\\s,;]+",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex JwtCredential = new("\\beyJ[A-Za-z0-9_-]{8,}\\.[A-Za-z0-9_-]{8,}\\.[A-Za-z0-9_-]*\\b",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex UrlUserInfo = new("(?i)(://[^:/\\s]+:)[^@/\\s]+(@)",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>擷取原 request 類型及可辨識的 fault 欄位，遮罩後以不可覆寫檔案保存。</summary>
    internal static void Write(string directory, OrganizationRequest request, Exception exception, DateTimeOffset capturedUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(exception);
        if (capturedUtc.Offset != TimeSpan.Zero) throw new ArgumentException("Failure evidence time must be UTC.", nameof(capturedUtc));

        var faults = new List<SchemaApplyFaultNode>(4);
        var current = FindFault(exception);
        for (var depth = 0; current is not null && depth < 4; depth++, current = current.InnerFault)
        {
            var details = new List<SchemaApplyFaultDetail>(MaximumDetails);
            var sourceDetails = current.ErrorDetails is null
                ? Enumerable.Empty<KeyValuePair<string, object>>()
                : current.ErrorDetails.Take(MaximumDetails);
            foreach (var item in sourceDetails)
            {
                var sensitive = SensitiveDetailName.IsMatch(item.Key);
                var key = sensitive ? "[敏感欄位]" : SafeDetailKey(item.Key);
                if (sensitive)
                    details.Add(new(key, "[憑證欄位已遮罩]"));
                else if (item.Value is string value)
                    details.Add(new(key, Sanitize(value)));
                else if (item.Value is int or long or bool or Guid)
                    details.Add(new(key, item.Value.ToString() ?? ""));
            }
            faults.Add(new(current.ErrorCode, unchecked((uint)current.ErrorCode).ToString("X8", CultureInfo.InvariantCulture),
                SanitizeNullable(current.Message), SanitizeNullable(current.TraceText),
                Array.AsReadOnly(details.ToArray())));
        }

        var receipt = new SchemaApplyFailureReceipt(capturedUtc, SafeRequestType(request.RequestName),
            exception.GetType().FullName ?? exception.GetType().Name, Array.AsReadOnly(faults.ToArray()),
            request.RequestName == "LocalValidation" && exception is System.IO.InvalidDataException
                ? Sanitize(exception.Message) : string.Empty);
        _ = SchemaFiles.WriteNew(directory, "schema-apply-failure.json", receipt);
    }

    /// <summary>只追蹤最外層型別 fault 及有限 inner chain，不序列化任意 Exception.Data 或 stack。</summary>
    private static OrganizationServiceFault? FindFault(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is FaultException<OrganizationServiceFault> { Detail: not null } fault)
                return fault.Detail;
        return null;
    }

    /// <summary>限制 SDK request 類型為固定 ASCII 型別名稱，避免錯誤本文或呼叫端資料混入。</summary>
    private static string SafeRequestType(string? value) =>
        value is { Length: > 0 and <= 128 } && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
            ? value : "UnknownOrganizationRequest";

    /// <summary>fault detail key 限為短識別字；其餘原文不保留，避免平台用key欄承載任意值。</summary>
    private static string SafeDetailKey(string value) =>
        value.Length is > 0 and <= 80 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.')
            ? value : "[未識別欄位]";

    /// <summary>遮罩已知認證格式並限制單一欄位長度；一般伺服器診斷保留原文以利排查。</summary>
    private static string Sanitize(string value)
    {
        var bounded = value.Length <= MaximumTextLength ? value : value[..MaximumTextLength] + "…[截斷]";
        // 先遮罩完整授權值，再處理 key=value，避免先移除 Bearer/Basic 標記而留下憑證本文。
        bounded = AuthorizationCredential.Replace(bounded, "[授權值已遮罩]");
        bounded = SecretAssignment.Replace(bounded, "[憑證欄位已遮罩]");
        bounded = JwtCredential.Replace(bounded, "[JWT已遮罩]");
        return UrlUserInfo.Replace(bounded, "$1[已遮罩]$2");
    }

    private static string? SanitizeNullable(string? value) => value is null ? null : Sanitize(value);
}
