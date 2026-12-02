/*
 * 檔案整體說明
 * 目的與定位：依 MIG 4.1 第貳拾柒章驗證 SummaryResult 封包收件摘要。
 * 主要功能與流程：使用提供的命名空間讀取完整回訊，依序驗證繞送資訊、封包基本資料及
 * Total、Good、Failed 三組計數，確認不同封包有不同來源 ID，最後只發布不可變的摘要候選。
 * 使用邊界與維護：受信來源及當次操作關聯均由收件端另行核對。有錯的一份文件保持未知，
 * 不能因單筆計數或自由文字判為被拒。呼叫端擁有串流，本檔只保留單次解析中的 ID、訊息種類及計數；
 * 不寫檔、不進診斷、不開連線、不建立背景工作。以不含個資的合成回訊驗證。
 */
using System.Collections.Immutable;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace SpeechMessage.Invoicing.MofGateway.Mig41;

/// <summary>一份摘要中的封包處理計數，缺任何必填資料元便不發布此候選。</summary>
/// <param name="MessageId">表 4-25 的封包識別，供呼叫端關聯。</param>
/// <param name="MessageType">封包 MIG 訊息種類。</param>
/// <param name="Total">來源總計筆數。</param>
/// <param name="Good">來源有效筆數。</param>
/// <param name="Failed">來源失敗筆數。只有摘要含義，無法直接決定業務狀態。</param>
internal sealed record MigSummaryLine(string MessageId, string MessageType, int Total, int Good, int Failed)
{
    /// <summary>不回顯摘要的封包內容。</summary>
    public override string ToString() => nameof(MigSummaryLine);
}

/// <summary>提供有界、完整的 SummaryResult 解析。不在此解讀權威結果。</summary>
internal static class MigSummaryResultReader
{
    /// <summary>表 27-1 至 27-5：任何錯序、重複或不一致回傳空候選。</summary>
    internal static ImmutableArray<MigSummaryLine>? Read(Stream source, XNamespace schema)
    {
        try
        {
            using var root = new MigElements(MigXml.Read(source, schema + "SummaryResult"));
            MigProcessResultReader.CheckRouting(root.Required("RoutingInfo"));
            using var details = new MigElements(root.Required("DetailList"));
            var result = ImmutableArray.CreateBuilder<MigSummaryLine>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            while (details.Optional("Message") is { } messageElement)
            {
                var message = ReadMessage(messageElement);
                if (result.Count >= 5000 || !ids.Add(message.MessageId))
                {
                    return null;
                }

                result.Add(message);
            }

            details.Complete();
            root.Complete();
            return result.Count == 0 ? null : result.ToImmutable();
        }
        catch (Exception error) when (error is XmlException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>表 4-25、4-27：核對封包及處理筆數，保留後續比對所需識別。</summary>
    private static MigSummaryLine ReadMessage(XElement message)
    {
        using var fields = new MigElements(message);
        using var info = new MigElements(fields.Required("Info"));
        var messageId = MigProcessResultReader.RequireNonblank(info.Required("Id"));
        _ = ReadCount(info.Required("Size"), 1);
        var type = MigProcessResultReader.RequireNonblank(info.Required("MessageType"));
        if (!MigProcessResultReader.IsMessageType(type))
        {
            throw new InvalidDataException("MIG 摘要訊息類型無效。");
        }

        MigInvoiceMessage.RequireEnum(MigXml.Value(info.Required("Service")), "E", "S");
        MigInvoiceMessage.RequireEnum(MigXml.Value(info.Required("Action")), "B2B", "B2C", "B2S");
        info.Complete();

        using var result = new MigElements(fields.Required("ResultType"));
        var total = ReadResultDetail(result.Required("Total"));
        var good = ReadResultDetail(result.Required("Good"));
        var failed = ReadResultDetail(result.Required("Failed"));
        result.Complete();
        fields.Complete();
        if (total != (long)good + failed)
        {
            throw new InvalidDataException("MIG 摘要計數不相符。");
        }

        return new(messageId, type, total, good, failed);
    }

    /// <summary>表 4-29、4-30：核對 Count 與 Invoices 群組。表 4-30 把日期資料元印為 Invoices，
    /// 在取得官方 XSD 前只如實接受這個詞彙。群組資料不帶進候選，也不以其表示權威結果。</summary>
    private static int ReadResultDetail(XElement element)
    {
        using var fields = new MigElements(element);
        var count = ReadCount(fields.Required("Count"), 0);
        using var invoices = new MigElements(fields.Required("Invoices"));
        var reference = invoices.Optional("ReferenceNumber");
        if (count > 0)
        {
            _ = MigProcessResultReader.RequireNonblank(
                reference ?? throw new InvalidDataException("MIG 摘要缺少發票參照。"));
            _ = MigField.Date(MigXml.Value(invoices.Required("Invoices")));
        }
        else if (reference is not null)
        {
            throw new InvalidDataException("MIG 摘要空集合含有發票參照。");
        }

        invoices.Complete();
        fields.Complete();
        return count;
    }

    /// <summary>數值先限位再解析，使錯誤或超出容量的回訊仍分類為未知。</summary>
    private static int ReadCount(XElement element, int minimum)
    {
        var value = MigField.Digits(MigXml.Value(element), 1, 10);
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < minimum)
        {
            throw new InvalidDataException("MIG 摘要計數格式或上限不符。");
        }

        return count;
    }
}
