/*
 * 檔案整體說明
 * 目的與定位：為 MIG 4.1 訊息驗證與回訊解析提供共用的 XML 讀取邊界與順序檢核。
 * 主要功能與流程：由呼叫端指定已核對的根元素與命名空間，擋下不符的名稱、額外屬性與
 * 無法辨識的欄位；用單次列舉逐一消費各表列出的必填及選填節點，完成後才由上層發布結果。
 * 使用邊界與維護：回訊為不可信輸入。解析器禁用 DTD 與外部解析並限制文件大小。串流歸呼叫端，
 * 本檔只處置閱讀器與候選樹的子元素列舉器；文件與值限於同一次解析，不快取、不記錄原文。
 * 形狀錯誤以固定訊息拋出，上層統一分類為未知。各訊息的測試驗證可觀察的輸出與失敗類別。
 */
using System.Xml;
using System.Xml.Linq;

namespace SpeechMessage.Invoicing.MofGateway.Mig41;

/// <summary>載入單次 MIG XML；呼叫端使用配置指定的名稱，不從外部文件推導受信任的命名空間。</summary>
internal static class MigXml
{
    // 文件有界，避免未經授權的回訊在格式檢核開始前佔用無上限記憶體。
    internal const long MaxDocumentCharacters = 8 * 1024 * 1024;

    /// <summary>在有界解析器中校驗 XML 根；解析結束釋放 reader，原始串流交由接收端釋放。</summary>
    internal static XElement Read(Stream source, XName rootName)
    {
        using var reader = XmlReader.Create(source, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxDocumentCharacters,
            IgnoreComments = true,
            IgnoreProcessingInstructions = false,
        });
        var document = XDocument.Load(reader);
        if (document.Root is not { } root || root.Name != rootName)
        {
            throw new InvalidDataException("MIG 文件根元素或命名空間不符。");
        }

        return root;
    }

    /// <summary>只讀單一值元素；巢狀形狀及未核定屬性必須拒絕，不把外來字串放進診斷。</summary>
    internal static string Value(XElement element)
    {
        EnsureNoAttributes(element);
        if (element.Nodes().Any(node => node is not XText))
        {
            throw new InvalidDataException("MIG 資料元只能包含文字。");
        }

        return element.Value;
    }

    /// <summary>允許宣告語意相同的命名空間前綴，其餘屬性須待該訊息的正式規格確認後另行支援。</summary>
    internal static void EnsureNoAttributes(XElement element)
    {
        if (element.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration))
        {
            throw new InvalidDataException("MIG 元素含有未支援屬性。");
        }
    }
}

/// <summary>在同一次解析順序讀取子元素。讀取者擁有列舉器並需完成比對後才發布候選資料。</summary>
internal sealed class MigElements : IDisposable
{
    private readonly IEnumerator<XElement> _children;
    private readonly XNamespace _namespace;
    private bool _hasNext;

    /// <summary>驗證群組內容僅由資料元和排版空白組成，初始化本群組的單次列舉器。</summary>
    internal MigElements(XElement parent)
    {
        MigXml.EnsureNoAttributes(parent);
        if (parent.Nodes().Any(node => node is not XElement &&
            (node is not XText text || !string.IsNullOrWhiteSpace(text.Value))))
        {
            throw new InvalidDataException("MIG 群組具有無法辨識的內容。");
        }

        _namespace = parent.Name.Namespace;
        _children = parent.Elements().GetEnumerator();
        _hasNext = _children.MoveNext();
    }

    /// <summary>消費目前符合預期名稱與命名空間的元素。缺項時讓下一個規則接續比對。</summary>
    internal XElement? Optional(string name)
    {
        if (!_hasNext || _children.Current.Name != _namespace + name)
        {
            return null;
        }

        var element = _children.Current;
        _hasNext = _children.MoveNext();
        return element;
    }

    /// <summary>取出確定順序的必填元素，缺漏、錯序及錯命名空間一律拒絕。</summary>
    internal XElement Required(string name) =>
        Optional(name) ?? throw new InvalidDataException("MIG 必填元素缺漏或出現順序不符。");

    /// <summary>拒絕同一群組中的重複、錯序或未知欄位，不以略過方式發布部分結果。</summary>
    internal void Complete()
    {
        if (_hasNext)
        {
            throw new InvalidDataException("MIG 群組包含重複或未知元素。");
        }
    }

    /// <summary>釋放單次解析的子元素列舉器，文件仍由單次操作負責。</summary>
    public void Dispose() => _children.Dispose();
}
