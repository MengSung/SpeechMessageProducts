/*
檔案整體說明
目的與定位：G4-5 開立意圖的離線核心橋，驗證線 A 已入帳通知與原帳期、付款商店及已核驗支付證據相符。
主要功能與流程：用固定部署、教會、帳單及原事件取得權威快照，確認同交易已入帳、明示幣別與原金額。
以正式帳期來源查或原子建立共通發票意圖。未知狀態只委派原發票通道號唯讀查回，且只讓同意圖及未過時
的證據進入帳期投影。正式發票號碼僅由共通層的開立或存證成功快照提供。
使用邊界與維護：不直接發送支付或開票請求，不重送、不換號，也不從匿名輸入建立授權。付款、共通發票
與帳期儲存分屬主機所提供的權威擁有者。橋只借用單次作業的不可變值及取消，不建立 Session、快取、外部
連線、計時器、背景作業或跨請求狀態。依賴的併發交易、取消、逾時與排空由其實作者管理。逾時不能代表
撤回交易，任何不確定重播都須保留原來源及原通道號，無法核對時不完成當次交接。
*/
using System;
using System.Threading;
using System.Threading.Tasks;

namespace SpeechMessageProducts.GoodShepherd.Core.InvoiceBridge;

/// <summary>只描述已入帳事件是否完成發票交接，發票開立與存證狀態由共通層管理。</summary>
public enum InvoiceBridgeResult
{
    /// <summary>原帳務、發票或範圍無法確認，保留已入帳事件供原鍵續辦。</summary>
    Deferred = 0,
    /// <summary>已確認原發票意圖及其目前帳期投影，發票仍可能由共通層追蹤處理。</summary>
    HandedOff = 1
}

/// <summary>協調原已付款事件的證據核對、共通發票唯一意圖及原帳期狀態投影。</summary>
/// <param name="organizationId">Host 固定且已驗證的部署組織。</param>
/// <param name="authority">由帳務交易及其原付款證據提供的權威讀取。</param>
/// <param name="ledger">共通電子發票意圖及原號查回的正式擁有者。</param>
/// <param name="writer">將最小發票欄位寫回原帳期的業務邊界。</param>
public sealed class InvoiceIssueHandler(
    Guid organizationId, IBillingInvoiceAuthority authority, IBillingInvoiceLedger ledger, InvoiceStatusWriter writer)
{
    private const string Currency = "TWD";
    private const int MaximumIdentifierLength = 180;

    /// <summary>
    /// 每次先查原帳務權威，再以同一帳期取得或建立一次意圖。共通層狀態不明時，只讀回該意圖的原通道號。
    /// 發票持久化或帳期投影若失去回應，呼叫端必須保留原通知並沿同一來源重播。
    /// </summary>
    /// <param name="notice">可信帳務 outbox 提供的純值，需要和正式帳務及入帳證據精確相符。</param>
    /// <param name="cancellationToken">當次呼叫的取消權杖。取消不代表遠端交易可被視為未提交。</param>
    /// <returns>可確認已交接，或還需就原事件查證。</returns>
    public async Task<InvoiceBridgeResult> HandleAsync(BillingPaidNotice notice, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (organizationId == Guid.Empty)
            throw new InvalidOperationException("未配置發票交接的固定組織。");

        if (notice is null || notice.EventId == Guid.Empty || notice.TenantId == Guid.Empty ||
            notice.BillId == Guid.Empty || !IsIdentifier(notice.OrderNumber) ||
            notice.Amount <= 0 || !string.Equals(notice.Currency, Currency, StringComparison.Ordinal) ||
            notice.PaidAtUtc == default || notice.PaidAtUtc.Offset != TimeSpan.Zero)
            return InvoiceBridgeResult.Deferred;

        var payment = await authority.ReadAsync(organizationId, notice.TenantId, notice.EventId, notice.BillId,
            cancellationToken).ConfigureAwait(false);
        if (payment is null || !MatchesPayment(notice, payment))
            return InvoiceBridgeResult.Deferred;

        var intent = new BillingInvoiceIntent(payment.Source, payment.SellerId, payment.BillId,
            payment.MerchantId, payment.OrderNumber, payment.Amount, payment.Currency);
        cancellationToken.ThrowIfCancellationRequested();
        var current = await ledger.FindBySourceAsync(intent.Source, cancellationToken).ConfigureAwait(false);
        if (current is null)
        {
            // 權威帳期先固定唯一賣方，共通 SQL 才能建立原意圖。即使兩個程序並行且設定改變，原賣方不得變更。
            cancellationToken.ThrowIfCancellationRequested();
            current = await ledger.CreateOrReadAsync(intent, cancellationToken).ConfigureAwait(false);
        }
        if (!MatchesInvoice(intent, current))
            return InvoiceBridgeResult.Deferred;

        if (current.State == BillingInvoiceState.Unknown)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var readback = await ledger.ReadOriginalAsync(current, cancellationToken).ConfigureAwait(false);
            if (readback is not null)
            {
                if (!MatchesInvoice(intent, readback) || readback.InvoiceId != current.InvoiceId ||
                    !string.Equals(readback.ChannelOrderNumber, current.ChannelOrderNumber, StringComparison.Ordinal) ||
                    readback.Revision < current.Revision || (readback.Revision == current.Revision && readback != current))
                    return InvoiceBridgeResult.Deferred;

                current = readback;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        await writer.ApplyAsync(current, cancellationToken).ConfigureAwait(false);
        return InvoiceBridgeResult.HandedOff;
    }

    /// <summary>用固定組織、權威帳期及完整支付憑據界線精確驗證通知，缺欄位不假設成功或幣別。</summary>
    private bool MatchesPayment(BillingPaidNotice notice, BillingInvoicePayment payment)
    {
        var source = payment.Source;
        var evidence = payment.Evidence;
        return payment.IsCommitted && payment.IsTestSeller && payment.SellerId != Guid.Empty &&
               source.OrganizationId == organizationId && source.TenantId == notice.TenantId &&
               source.BillingPeriodId != Guid.Empty && payment.EventId == notice.EventId && payment.BillId == notice.BillId &&
               IsIdentifier(payment.MerchantId) && string.Equals(payment.OrderNumber, notice.OrderNumber, StringComparison.Ordinal) &&
               payment.Amount == notice.Amount && string.Equals(payment.Currency, notice.Currency, StringComparison.Ordinal) &&
               evidence is { IsVerified: true, IsSettled: true } && evidence.TenantId == source.TenantId &&
               string.Equals(evidence.MerchantId, payment.MerchantId, StringComparison.Ordinal) &&
               string.Equals(evidence.OrderNumber, payment.OrderNumber, StringComparison.Ordinal) &&
               evidence.Amount == payment.Amount && string.Equals(evidence.Currency, payment.Currency, StringComparison.Ordinal) &&
               evidence.PaidAtUtc.Offset == TimeSpan.Zero && evidence.PaidAtUtc == notice.PaidAtUtc;
    }

    /// <summary>驗證共通層原意圖、正式識別、狀態與票號形狀，避免不完整或其他租戶的讀回被投影。</summary>
    private static bool MatchesInvoice(BillingInvoiceIntent intent, InvoiceIssueSnapshot snapshot)
    {
        if (snapshot.Intent != intent || snapshot.InvoiceId == Guid.Empty || snapshot.Revision == 0 ||
            !IsIdentifier(snapshot.ChannelOrderNumber))
            return false;

        return snapshot.State switch
        {
            BillingInvoiceState.Pending or BillingInvoiceState.Unknown or BillingInvoiceState.NeedsFix or
                BillingInvoiceState.ManualReview => snapshot.InvoiceNumber is null,
            BillingInvoiceState.Issued or BillingInvoiceState.Deposited => IsInvoiceNumber(snapshot.InvoiceNumber),
            _ => false
        };
    }

    /// <summary>限制原商店及原單字串的大小與形狀，保留 Ordinal 原文，不修剪、轉大小寫或換號。</summary>
    private static bool IsIdentifier(string? value)
    {
        if (value is not { Length: > 0 and <= MaximumIdentifierLength })
            return false;
        foreach (var character in value)
        {
            if (character is < '!' or > '~') return false;
        }
        return true;
    }

    /// <summary>共通層確認號碼後才接受投影，正式形狀為兩個 ASCII 大寫字母及八個數字。</summary>
    private static bool IsInvoiceNumber(string? value)
    {
        if (value is not { Length: 10 } || value[0] is < 'A' or > 'Z' || value[1] is < 'A' or > 'Z')
            return false;
        for (var index = 2; index < value.Length; index++)
        {
            if (value[index] is < '0' or > '9') return false;
        }
        return true;
    }
}
