/*
檔案整體說明
目的與定位：將持久操作所需的可信欄位交給 E7 的 MIG 4.1 產生器，建立單次直連送件候選。
主要功能與流程：以原操作的賣方與識別、已配置的開立材料或同一來源的沖銷資料組成文件；註銷重開需先組成兩份文件。輸出只能由 E7 產生，適配者無法注入任意 XML。
使用邊界與維護：開立或折讓的編號與日期必須由可信資料來源提供，絕不能在重試時配置新值。候選的 XML 只保存在本次派送，無跨賣方快取或外部連線，序列化後的記憶體由通道清理。資料無法核對時丟棄整次候選，離線測試以同來源及錯誤關聯驗證。
*/
using System.Collections.Immutable;
using System.Xml.Linq;
using SpeechMessage.Invoicing.Models;
using SpeechMessage.Invoicing.MofGateway.Mig41;

namespace SpeechMessage.Invoicing.MofGateway.Channels;

/// <summary>提供當次已驗證操作的出站候選，適配器必須先以相同賣方讀取原操作與所需配號或折讓快照。</summary>
internal interface IMofOutboundDocuments
{
    /// <summary>回傳單次操作的所有候選。查無可信資料時傳回空集合，逾時或取消後不得保存候選。</summary>
    ValueTask<ImmutableArray<MofOutboundDocument>> PrepareAsync(SellerProfile seller, ChannelOperation operation,
        CancellationToken cancellationToken);
}

/// <summary>一次性 MIG 文件。自有 XML 不交給其他操作或呼叫端修改，通道只使用序列化後的副本。</summary>
internal sealed class MofOutboundDocument
{
    private readonly XElement _xml;
    private readonly SellerScope _scope;
    private readonly Guid _operationId;
    private readonly Guid _invoiceId;
    private readonly string _orderNumber;
    private readonly string _operationKey;

    private MofOutboundDocument(ChannelOperation operation, string messageType, XElement xml,
        string? invoiceNumber = null, string? randomCode = null, DateTimeOffset? issuedAtUtc = null)
    {
        _xml = xml;
        _scope = operation.Invoice.Scope;
        _operationId = operation.OperationId;
        _invoiceId = operation.Invoice.InvoiceId;
        _orderNumber = operation.Invoice.ChannelOrderNo;
        _operationKey = operation.OperationKey;
        MessageType = messageType;
        InvoiceNumber = invoiceNumber;
        RandomCode = randomCode;
        IssuedAtUtc = issuedAtUtc;
    }

    /// <summary>由標準產生器決定的訊息代號。</summary>
    internal string MessageType { get; }

    /// <summary>已配置的 F0401 發票號碼，才可與成功回訊一起回報。</summary>
    internal string? InvoiceNumber { get; }

    /// <summary>同一 F0401 開立證據的隨機碼，只由通道交給核心。</summary>
    internal string? RandomCode { get; }

    /// <summary>組成 F0401 時採用的原開立時間。</summary>
    internal DateTimeOffset? IssuedAtUtc { get; }

    /// <summary>依 E7 驗證 F0401。註銷重開沿用已儲存的號碼、隨機碼與日期時間，不另取號。</summary>
    internal static MofOutboundDocument Invoice(MigNamespaces namespaces, SellerProfile seller,
        ChannelOperation operation, MigInvoiceHeader header, IReadOnlyList<MigInvoiceItem> items,
        MigInvoiceAmount amount, DateTimeOffset issuedAtUtc)
    {
        EnsureSeller(seller, operation, header.Seller.Identifier);
        var local = issuedAtUtc.ToOffset(TimeSpan.FromHours(8));
        if (operation.Kind is not (OperationKind.Issue or OperationKind.CancelReissue)
            || issuedAtUtc == default || header.RandomNumber is not { Length: 4 }
            || header.Date != DateOnly.FromDateTime(local.DateTime)
            || header.Time != TimeOnly.FromDateTime(local.DateTime)
            || (operation.Kind == OperationKind.CancelReissue &&
                (operation.Invoice.InvoiceNumber != header.Number ||
                 operation.Invoice.RandomCode != header.RandomNumber || operation.Invoice.IssuedAtUtc != issuedAtUtc)))
        {
            throw new InvalidDataException("開立資料與原操作識別不符。");
        }

        return new(operation, "F0401", MigInvoiceMessage.Write(namespaces, header, items, amount),
            header.Number, header.RandomNumber, issuedAtUtc);
    }

    /// <summary>作廢或註銷原發票。兩種動作的 MIG 文件各自使用原號碼及原開立日期。</summary>
    internal static MofOutboundDocument ReverseInvoice(MigNamespaces namespaces, SellerProfile seller,
        ChannelOperation operation, MigReversal reversal)
    {
        EnsureSeller(seller, operation, reversal.SellerId);
        if (operation.Invoice.InvoiceNumber != reversal.Reference || operation.Invoice.IssuedAtUtc is not { } issued
            || DateOnly.FromDateTime(issued.ToOffset(TimeSpan.FromHours(8)).DateTime) != reversal.OriginalDate)
        {
            throw new InvalidDataException("沖銷文件與原發票識別不符。");
        }

        return operation.Kind switch
        {
            OperationKind.Void => new(operation, "F0501", MigSimpleMessages.CancelInvoice(namespaces, reversal)),
            OperationKind.CancelReissue => new(operation, "F0701", MigSimpleMessages.VoidInvoice(namespaces, reversal)),
            _ => throw new InvalidDataException("發票沖銷文件與操作種類不符。")
        };
    }

    /// <summary>以 E7 產生與原發票、同一折讓操作關聯的 G0401 文件。</summary>
    internal static MofOutboundDocument Allowance(MigNamespaces namespaces, SellerProfile seller,
        ChannelOperation operation, MigAllowanceHeader header, IReadOnlyList<MigAllowanceItem> items,
        decimal tax, decimal total)
    {
        EnsureSeller(seller, operation, header.Seller.Identifier);
        if (operation.Kind != OperationKind.Allowance || operation.AllowanceId is null
            || operation.Invoice.IssuedAtUtc is not { } issued || operation.Invoice.InvoiceNumber is not { } number
            || items.Any(item => item.OriginalNumber != number ||
                item.OriginalDate != DateOnly.FromDateTime(issued.ToOffset(TimeSpan.FromHours(8)).DateTime)))
        {
            throw new InvalidDataException("折讓文件與原發票識別不符。");
        }

        return new(operation, "G0401", MigAllowanceMessage.Write(namespaces, header, items, tax, total));
    }

    /// <summary>使用可信來源核對過的同賣方原折讓快照產生 G0501。</summary>
    internal static MofOutboundDocument ReverseAllowance(MigNamespaces namespaces, SellerProfile seller,
        ChannelOperation operation, MigReversal reversal)
    {
        EnsureSeller(seller, operation, reversal.SellerId);
        if (operation.Kind != OperationKind.VoidAllowance || operation.AllowanceId is null)
        {
            throw new InvalidDataException("作廢折讓文件與原操作識別不符。");
        }

        return new(operation, "G0501", MigSimpleMessages.CancelAllowance(namespaces, reversal));
    }

    /// <summary>排除前次操作、其他賣方或使用不同命名空間設定所製作的候選。</summary>
    internal bool Matches(SellerProfile seller, ChannelOperation operation, MigNamespaces namespaces) =>
        _scope == seller.Scope && _operationId == operation.OperationId && _operationKey == operation.OperationKey
        && _invoiceId == operation.Invoice.InvoiceId && _orderNumber == operation.Invoice.ChannelOrderNo
        && _xml.Name == namespaces.For(MessageType) + MigNamespaces.RootName(MessageType);

    /// <summary>在通道借用期限內完成序列化。輸出是 XML 文件內容，外部封裝留待官方規格。</summary>
    internal string Serialize() => _xml.ToString(SaveOptions.DisableFormatting);

    /// <summary>依可信設定與原操作交叉確認文件賣方，防止替另一方使用配號、作廢或折讓。</summary>
    private static void EnsureSeller(SellerProfile seller, ChannelOperation operation, string sellerBan)
    {
        if (seller.Scope != operation.Invoice.Scope || seller.TaxId != sellerBan)
        {
            throw new InvalidDataException("MIG 文件賣方與原操作不符。");
        }
    }
}
