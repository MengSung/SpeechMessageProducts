/*
檔案整體說明
目的與定位：G4-5 CR-B-013【暫定】`new_billingperiod` 發票狀態投影 adapter，實作 `IBillingInvoiceStatusStore`。
主要功能與流程：每次先驗固定 goodshepherd20 的已發布 metadata；欄位、Owner、Audit、RowVersion、四態或既有
Active key 有任何缺件即在讀帳期列前拒絕。通過後只按原 `new_billingperiodid` 讀同教會帳期，以 seller GUID、共通
invoice GUID 與單調 String(19) revision 綁定單一投影，使用原 RowVersion `IfRowVersionMatches` 寫狀態／票號，再讀回。
未知回覆丟棄舊租約，另租約只按原帳期主鍵確認完整欄值，不重送 Update、不建立新列。
使用邊界與維護：僅固定測試組織可解析，資料列只更新既有帳期，不建立或修改 D365 結構，不連財政部或 LINE。
CR-B-013 三欄尚未新鮮讀回；自訂 revision 使用正 Int64 的固定 19 位 D19 字串，GUID 欄使用標準 D 格式 String(36)。正式 gate 應保持未就緒，歷史欄值不回填。
SDK lease 唯由共用 helper 借用及歸還，呼叫不保留跨請求帳務值、連線或背景工作。合成測試只驗 CAS 候選與 fail-closed。
*/
using System.Globalization;
using System.Runtime.ExceptionServices;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Scheduling;
using SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;
using SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;
using SpeechMessageProducts.GoodShepherd2.Web.Scheduling;
using ToolUtilityNameSpace.Dataverse;

namespace SpeechMessageProducts.GoodShepherd2.Web.Invoice;

/// <summary>把共通層已核對狀態條件投影到同一既有帳期列；不建立新帳期或重送未知更新。</summary>
internal sealed class D365BillingInvoiceStatusStore(
    IDataverseConnectionManager manager, SchedulingOptions deployment) : IBillingInvoiceStatusStore
{
    private const string Table = "new_billingperiod";
    private const string TenantField = "new_tenantid";
    private const string SellerField = "new_invoicesellerid";
    private const string InvoiceField = "new_invoiceledgerid";
    private const string RevisionField = "new_invoicerevision";
    private const string StatusField = "new_invoicestatus";
    private const string NumberField = "new_invoiceno";
    private const int Pending = 100000000;
    private const int Issued = 100000001;
    private const int NeedsFix = 100000002;
    private const int Unknown = 100000003;
    private readonly IDataverseConnectionManager manager = manager ?? throw new ArgumentNullException(nameof(manager));
    private readonly SchedulingOptions deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));

    /// <summary>先驗部署與欄鍵，CAS 更新原帳期並讀回；未知結果只用新租約查原主鍵。</summary>
    public Task ApplyAsync(BillingInvoiceStatusUpdate update, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateUpdate(update);
        if (deployment.Product != GoodShepherd2Product.Name ||
            deployment.OrganizationId != D365BillingInvoiceStatusSchemaCapability.GoodsShepherd20Organization)
            throw new InvalidOperationException("帳期發票投影只允許固定 goodshepherd20 測試部署。");

        var readiness = D365BillingInvoiceStatusSchemaCapability.Read(manager, deployment.OrganizationId,
            cancellationToken);
        if (!readiness.IsReady)
            throw new BillingInvoiceStatusConflictException("CR-B-013 帳期投影欄位尚未通過已發布 metadata gate。");

        try
        {
            GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                service =>
                {
                    ApplyWithService(service, update, cancellationToken);
                    return true;
                }, cancellationToken);
            return Task.CompletedTask;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (BillingInvoiceStatusConflictException)
        {
            throw;
        }
        catch (Exception writeFailure)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var recovered = GoodShepherd2SchedulingCrmLease.Execute(manager, deployment.OrganizationId,
                    service => ReadPeriod(service, update.Source), cancellationToken);
                if (Matches(recovered, update))
                    return Task.CompletedTask;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception readbackFailure)
            {
                throw new AggregateException("帳期發票投影結果不明，原帳期讀回亦失敗。", writeFailure, readbackFailure);
            }

            ExceptionDispatchInfo.Capture(writeFailure).Throw();
            throw;
        }
    }

    /// <summary>在單一租約以原 RowVersion 更新並即時讀回；呼叫端在不明結果後另借新租約對帳。</summary>
    internal static void ApplyWithService(IOrganizationService service, BillingInvoiceStatusUpdate update,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        cancellationToken.ThrowIfCancellationRequested();
        var row = ReadPeriod(service, update.Source);
        var request = CreateUpdateRequest(row, update);
        if (request is null)
            return;

        cancellationToken.ThrowIfCancellationRequested();
        if (service.Execute(request) is not UpdateResponse)
            throw new InvalidOperationException("D365 未確認帳期發票狀態更新。");
        cancellationToken.ThrowIfCancellationRequested();
        if (!Matches(ReadPeriod(service, update.Source), update))
            throw new InvalidOperationException("帳期發票狀態更新後的原列讀回不符。");
    }

    /// <summary>純投影 planner，供合成測試斷言原列鍵、欄值、版次規則與 IfRowVersionMatches。</summary>
    internal static UpdateRequest? CreateUpdateRequest(Entity existing, BillingInvoiceStatusUpdate update)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ValidateUpdate(update);
        if (existing.LogicalName != Table || existing.Id != update.Source.BillingPeriodId ||
            existing.RowVersion is not { Length: > 0 } rowVersion ||
            existing.GetAttributeValue<EntityReference>(TenantField) is not { LogicalName: "account" } tenant ||
            tenant.Id != update.Source.TenantId)
            throw new BillingInvoiceStatusConflictException("原帳期主鍵、RowVersion 或教會範圍不符。");

        var currentSeller = existing.GetAttributeValue<string>(SellerField);
        var currentInvoice = existing.GetAttributeValue<string>(InvoiceField);
        var currentRevision = ReadRevision(existing);
        var hasSeller = TryReadGuid(currentSeller, out var sellerId);
        var hasInvoice = TryReadGuid(currentInvoice, out var invoiceId);
        if (hasSeller != hasInvoice || hasSeller != (currentRevision > 0))
            throw new BillingInvoiceStatusConflictException("帳期既有發票來源欄位不完整或版次無效。");

        var targetState = ToDisplayState(update.State);
        var targetNumber = update.InvoiceNumber;
        if (currentRevision == 0)
        {
            if (currentSeller is not null || currentInvoice is not null ||
                existing.GetAttributeValue<OptionSetValue>(StatusField)?.Value is not (null or Pending) ||
                existing.GetAttributeValue<string>(NumberField) is not null)
                throw new BillingInvoiceStatusConflictException("既有帳期已含發票狀態，不能以新意圖覆寫歷史列。");
        }
        else
        {
            if (sellerId != update.SellerId || invoiceId != update.InvoiceId)
                throw new BillingInvoiceStatusConflictException("原帳期已綁定另一賣方或正式發票識別。");
            if (update.Revision < (ulong)currentRevision)
                return null;

            var currentState = existing.GetAttributeValue<OptionSetValue>(StatusField)?.Value ??
                throw new BillingInvoiceStatusConflictException("原帳期已有版次但狀態缺漏。");
            var currentNumber = existing.GetAttributeValue<string>(NumberField);
            if (update.Revision == (ulong)currentRevision)
            {
                if (currentState == targetState && currentNumber == targetNumber)
                    return null;
                throw new BillingInvoiceStatusConflictException("同版次帳期發票內容不一致。");
            }
            if (!CanAdvance(currentState, targetState) || currentNumber is not null && currentNumber != targetNumber)
                throw new BillingInvoiceStatusConflictException("帳期發票狀態回退或已確認票號變更。");
        }

        var target = new Entity(Table, existing.Id)
        {
            RowVersion = rowVersion,
            [SellerField] = update.SellerId.ToString("D"),
            [InvoiceField] = update.InvoiceId.ToString("D"),
            [RevisionField] = update.Revision.ToString("D19", CultureInfo.InvariantCulture),
            [StatusField] = new OptionSetValue(targetState),
            [NumberField] = targetNumber
        };
        return new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }

    /// <summary>只讀原帳期正式主鍵；部署、教會或資料列歸屬不符時不建立替代列。</summary>
    private static Entity ReadPeriod(IOrganizationService service, BillingInvoiceSource source)
    {
        var row = service.Retrieve(Table, source.BillingPeriodId,
            new ColumnSet(TenantField, "new_periodkey", SellerField, InvoiceField, RevisionField, StatusField, NumberField,
                "versionnumber"));
        if (row is not { LogicalName: Table } || row.Id != source.BillingPeriodId ||
            row.GetAttributeValue<EntityReference>(TenantField) is not { LogicalName: "account" } tenant ||
            tenant.Id != source.TenantId)
            throw new BillingInvoiceStatusConflictException("正式帳期查無或其教會範圍不符。");
        return row;
    }

    /// <summary>確認故障後同一帳期列已保存完整賣方、發票、版次、狀態與票號。</summary>
    private static bool Matches(Entity row, BillingInvoiceStatusUpdate update) =>
        row.Id == update.Source.BillingPeriodId &&
        row.GetAttributeValue<EntityReference>(TenantField)?.Id == update.Source.TenantId &&
        row.GetAttributeValue<string>(SellerField) == update.SellerId.ToString("D") &&
        row.GetAttributeValue<string>(InvoiceField) == update.InvoiceId.ToString("D") &&
        ReadRevision(row) == checked((long)update.Revision) &&
        row.GetAttributeValue<OptionSetValue>(StatusField)?.Value == ToDisplayState(update.State) &&
        row.GetAttributeValue<string>(NumberField) == update.InvoiceNumber;

    /// <summary>只接受固定寬度十九位正 Int64 十進位文字；缺值只代表尚未投影。</summary>
    private static long ReadRevision(Entity row)
    {
        var raw = row.Attributes.TryGetValue(RevisionField, out var value) ? value : null;
        return raw switch
        {
            null => 0,
            string revision when revision.Length == 19 && revision.All(character => character is >= '0' and <= '9') &&
                long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 => parsed,
            _ => throw new BillingInvoiceStatusConflictException("帳期 new_invoicerevision 不是標準 D19 正 Int64 字串。")
        };
    }

    /// <summary>限制狀態不倒退：issued／deposited 共用已開立顯示，NeedsFix 為明確終態。</summary>
    private static bool CanAdvance(int current, int next) => current switch
    {
        Pending => true,
        Unknown => next is Unknown or Issued or NeedsFix,
        Issued => next == Issued,
        NeedsFix => next == NeedsFix,
        _ => false
    };

    /// <summary>將 Core 六態投影為 D365 已發布四態；票號只允許已開立／已存證。</summary>
    private static int ToDisplayState(BillingInvoiceState state) => state switch
    {
        BillingInvoiceState.Pending => Pending,
        BillingInvoiceState.Issued or BillingInvoiceState.Deposited => Issued,
        BillingInvoiceState.NeedsFix => NeedsFix,
        BillingInvoiceState.Unknown or BillingInvoiceState.ManualReview => Unknown,
        _ => throw new BillingInvoiceStatusConflictException("共通發票狀態超出已核定六態。")
    };

    /// <summary>在取得租約前拒絕跨產品／教會識別、版次溢位及不符已核驗狀態的票號。</summary>
    private static void ValidateUpdate(BillingInvoiceStatusUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        var isIssued = update.State is BillingInvoiceState.Issued or BillingInvoiceState.Deposited;
        var invoiceNumberValid = update.InvoiceNumber is { Length: 10 } number &&
            number[0] is >= 'A' and <= 'Z' && number[1] is >= 'A' and <= 'Z' &&
            number.Skip(2).All(character => character is >= '0' and <= '9');
        if (update.Source.OrganizationId != D365BillingInvoiceStatusSchemaCapability.GoodsShepherd20Organization ||
            update.Source.TenantId == Guid.Empty || update.Source.BillingPeriodId == Guid.Empty ||
            update.SellerId == Guid.Empty || update.InvoiceId == Guid.Empty || update.Revision is 0 or > long.MaxValue ||
            !Enum.IsDefined(update.State) || isIssued != (invoiceNumberValid && update.InvoiceNumber is not null) ||
            !isIssued && update.InvoiceNumber is not null)
            throw new BillingInvoiceStatusConflictException("帳期發票投影範圍、版次、狀態或票號形狀無效。");
    }

    /// <summary>只讀 canonical GUID，不接受空白、括號或不同格式作為原持久身分。</summary>
    private static bool TryReadGuid(string? value, out Guid result) =>
        Guid.TryParseExact(value, "D", out result) && value == result.ToString("D");
}

/// <summary>表示帳期與正式發票來源或狀態欄位不一致的安全拒絕。</summary>
internal sealed class BillingInvoiceStatusConflictException(string message) : InvalidOperationException(message);
