/*
 * 檔案整體說明
 * 目的與定位：讀取 MIG 4.1 第貳拾陸章的 ProcessResult 回訊，提供後續通道關聯與結果分流。
 * 主要功能與流程：依表 26-1 至 26-6 完整驗證 RoutingInfo、MessageInfo 與一到一萬個 Result/Info；
 * 保留封包 ID、訊息類型、代碼、描述及有序參數。命名空間取自部署指定值。
 * 使用邊界與維護：本檔只確認資料形狀；來源信任、同次操作關聯及代碼語意由通道另行驗證。
 * 不發布部分成功，格式錯誤會回空候選。串流仍由呼叫端擁有，解析資料只供當次通道，不能寫入通用診斷。
 * 沒有背景工作、共享可變狀態或資料快取，使用合成 XML 驗證正常、未知與資料元錯序案例。
 */
using System.Collections.Immutable;
using System.Xml;
using System.Xml.Linq;

namespace SpeechMessage.Invoicing.MofGateway.Mig41;

/// <summary>完成格式驗證的 ProcessResult 候選，只有取得可信來源與關聯證據才能判定業務結果。</summary>
/// <param name="MessageId">平台回覆的封包識別碼，待核對原發送資料。</param>
/// <param name="MessageType">回覆中的 MIG 訊息識別碼，須與本次操作相符。</param>
/// <param name="Infos">按平台回覆順序保留所有資料列，不忽略重複代碼或不同參數。</param>
internal sealed record MigProcessReply(string MessageId, string MessageType, ImmutableArray<MigResultInfo> Infos)
{
    /// <summary>避免外層診斷將回訊的 ID 或參數轉成字串。</summary>
    public override string ToString() => nameof(MigProcessReply);
}

/// <summary>平台 Result/Info 的單筆非權威資料；說明與參數可能含個資。</summary>
/// <param name="Code">待通道依核定代碼表解讀的字串。</param>
/// <param name="Description">僅依授權契約保存的原回覆描述，不進共用例外診斷。</param>
/// <param name="Parameters">表 26-6 的五個位置，缺值保留 null，保持各位置對應。</param>
internal sealed record MigResultInfo(string Code, string? Description, ImmutableArray<string?> Parameters)
{
    /// <summary>只輸出型別，防止格式化時把未受信文字交給日誌。</summary>
    public override string ToString() => nameof(MigResultInfo);
}

/// <summary>依資料交換標準逐欄解析回覆，不捏造平台結果碼。</summary>
internal static class MigProcessResultReader
{
    /// <summary>讀取表 26-1 的完整回訊，格式與已配置命名空間不符便傳回 null 以分類為未知。</summary>
    internal static MigProcessReply? Read(Stream source, XNamespace schema)
    {
        try
        {
            using var fields = new MigElements(MigXml.Read(source, schema + "ProcessResult"));
            CheckRouting(fields.Required("RoutingInfo"));
            var (messageId, messageType) = ReadMessage(fields.Required("MessageInfo"));
            var infos = ReadInfos(fields.Required("Result"));
            fields.Complete();
            return new(messageId, messageType, infos);
        }
        catch (Exception formatError) when (formatError is XmlException or InvalidDataException)
        {
            // 錯誤形狀沒有可發布的平台結論，也不能依其中的 Code 判拒絕。
            return null;
        }
    }

    /// <summary>表 26-3／27-3 和表 4-21／4-23 的收送方與繞送資訊必須依序、成組出現。</summary>
    internal static void CheckRouting(XElement element)
    {
        using var routing = new MigElements(element);
        CheckIdentifier(routing.Required("From"), "PartyId");
        CheckIdentifier(routing.Required("FromVAC"), "RoutingId");
        CheckIdentifier(routing.Required("To"), "PartyId");
        CheckIdentifier(routing.Required("ToVAC"), "RoutingId");
        routing.Complete();
    }

    /// <summary>核對指定識別資料元、選擇性說明及群組封閉性，不取用聯絡資料當操作權限。</summary>
    private static void CheckIdentifier(XElement element, string identifierName)
    {
        using var fields = new MigElements(element);
        _ = RequireNonblank(fields.Required(identifierName));
        _ = OptionalValue(fields, "Description");
        fields.Complete();
    }

    /// <summary>表 26-4 使用字串 Size；只取可驗證的 Id 與訊息種類，流程別限定官方列舉。</summary>
    private static (string Id, string Type) ReadMessage(XElement element)
    {
        using var fields = new MigElements(element);
        var id = RequireNonblank(fields.Required("Id"));
        _ = RequireNonblank(fields.Required("Size"));
        var type = RequireNonblank(fields.Required("MessageType"));
        var service = RequireNonblank(fields.Required("Service"));
        var action = RequireNonblank(fields.Required("Action"));
        fields.Complete();
        if (!IsMessageType(type) || service is not ("E" or "S") || action is not ("B2B" or "B2C" or "B2S"))
        {
            throw new InvalidDataException("MIG 回訊封包資訊列舉值不符。");
        }

        return (id, type);
    }

    /// <summary>表 4-3 允許的完整 MessageTypeEnum，避免僅看五個字就採用未知訊息。</summary>
    internal static bool IsMessageType(string type) => type is
        "A0101" or "A0102" or "A0201" or "A0202" or "A0301" or "A0302" or
        "B0101" or "B0102" or "B0201" or "B0202" or
        "E0401" or "E0402" or "E0501" or "E0502" or "E0503" or "E0504" or
        "F0401" or "F0501" or "F0701" or "G0401" or "G0501";

    /// <summary>表 26-5 的明細數最多 10000；表 26-6 依序保留每個已驗證的候選資料元。</summary>
    private static ImmutableArray<MigResultInfo> ReadInfos(XElement element)
    {
        using var fields = new MigElements(element);
        var infos = ImmutableArray.CreateBuilder<MigResultInfo>();
        while (fields.Optional("Info") is { } info)
        {
            if (infos.Count == 10000)
            {
                throw new InvalidDataException("MIG 回訊明細超過上限。");
            }

            using var values = new MigElements(info);
            var code = RequireNonblank(values.Required("Code"));
            var description = OptionalValue(values, "Description");
            var parameters = ImmutableArray.Create(
                OptionalValue(values, "Parameter0"), OptionalValue(values, "Parameter1"),
                OptionalValue(values, "Parameter2"), OptionalValue(values, "Parameter3"),
                OptionalValue(values, "Parameter4"));
            values.Complete();
            infos.Add(new(code, description, parameters));
        }

        fields.Complete();
        if (infos.Count == 0)
        {
            throw new InvalidDataException("MIG 回訊缺少處理結果明細。");
        }

        return infos.ToImmutable();
    }

    /// <summary>缺少選填元素傳回 null，文字與空值均保持原回覆形狀供當次操作驗證。</summary>
    private static string? OptionalValue(MigElements fields, string name) =>
        fields.Optional(name) is { } element ? MigXml.Value(element) : null;

    /// <summary>缺漏與空白的關聯或代碼不足以成立候選資料。</summary>
    internal static string RequireNonblank(XElement element)
    {
        var value = MigXml.Value(element);
        return !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidDataException("MIG 依據欄位缺漏必要識別內容。");
    }
}
