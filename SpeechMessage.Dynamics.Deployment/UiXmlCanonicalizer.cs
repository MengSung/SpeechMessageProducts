/*
檔案整體說明
目的與定位：提供 UI 檢視 XML 的有限正規化，用於已發布／未發布差異盤點與核准檢視指紋。
主要流程：每次呼叫獨立解析最多一 MiB 的 XML，禁止 DTD 與外部解析器；在每個元素內排序屬性，僅移除元素內容中的純格式空白，再以固定緊湊格式序列化。呼叫端以正規化結果比對 FetchXML 與 LayoutXML。
信任邊界與生命週期：輸入是本次 SDK 讀回或離線產生的 XML 字串，不跨命令快取；XDocument、reader 與序列化緩衝均由本方法在返回前釋放。資料列、文字值、元素／節點順序及混合內容空白仍參與比較。
失敗與驗證：空值、超長、格式錯誤、DTD 或外部資源一律拒絕，不回傳部分正規化結果。UiPendingComponentTests 與 UiViewDeploymentTests 驗證格式差異等值而實質差異仍被拒絕；離線測試不代表 D365 實機發布。
*/
using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace SpeechMessage.Dynamics.Deployment;

/// <summary>建立有界、離線、保留 XML 語意的 UI 比對字串；不提供發布授權或 SDK 操作。</summary>
internal static class UiXmlCanonicalizer
{
    private const int MaximumCharacters = 1024 * 1024;

    /// <summary>
    /// 將屬性順序及元素式內容的排版空白正規化，保留屬性值、實質文字、節點內容與子節點順序。
    /// DTD、外部解析、空 XML、超長輸入與 XML 格式錯誤 fail closed。
    /// </summary>
    /// <param name="xml">本次操作擁有的單一 UI XML 字串。</param>
    /// <returns>僅供精確內容比較的確定性緊湊 XML。</returns>
    internal static string Normalize(string xml)
    {
        if (xml.Length == 0) return "";
        if (string.IsNullOrWhiteSpace(xml) || xml.Length > MaximumCharacters)
            throw Invalid();

        try
        {
            using var text = new StringReader(xml);
            using var reader = XmlReader.Create(text, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumCharacters,
                MaxCharactersFromEntities = 0,
                IgnoreWhitespace = false
            });
            var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            if (document.Root is null) throw Invalid();
            NormalizeElement(document.Root);
            var result = document.ToString(SaveOptions.DisableFormatting);
            if (result.Length > MaximumCharacters) throw Invalid();
            return result;
        }
        catch (XmlException)
        {
            throw Invalid();
        }
    }

    private static void NormalizeElement(XElement element)
    {
        foreach (var child in element.Elements()) NormalizeElement(child);

        var textNodes = element.Nodes().OfType<XText>().ToArray();
        if (element.Elements().Any() && textNodes.Length != 0 && textNodes.All(node => string.IsNullOrWhiteSpace(node.Value)))
            foreach (var node in textNodes) node.Remove();

        var attributes = element.Attributes()
            .Select(attribute => new XAttribute(attribute))
            .OrderBy(attribute => attribute.Name.NamespaceName, StringComparer.Ordinal)
            .ThenBy(attribute => attribute.Name.LocalName, StringComparer.Ordinal)
            .ToArray();
        element.RemoveAttributes();
        element.Add(attributes);
        if (!element.Nodes().Any()) element.Add(new XText(string.Empty));
    }

    private static InvalidDataException Invalid() => new("UI XML is invalid or exceeds its bounded comparison size.");
}
