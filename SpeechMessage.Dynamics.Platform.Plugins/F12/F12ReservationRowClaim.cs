/*
檔案整體說明
目的與定位：CX-034 受限父 Action 的 Xrm 保留列 CAS 候選，證明寫者以原 RowVersion 取得同一筆的下一個世代。
主要流程：核對精確測試組織、同步事務與正式保留主鍵；以 UpdateRequest 只遞增世代，再取得同列寫後版本。錯組織、版本、主鍵、回應或世代皆拒絕。
使用邊界與維護：服務來自平台當次 Action 權威執行者，由平台擁有；本檔不另開連線、不持久保存 SDK 或實體。只在驗證原案、用途與操作者後使用。上層必須讓拒絕及 SDK 原錯誤離開 Action 以供平台回滾；不能捕捉後提交，也不能透過重送越過原世代。合成測試只證請求形狀與拒絕判斷。
*/
using System;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessage.Dynamics.Platform.Plugins.F12;

/// <summary>只在已借用的 D365 同步交易內，將正式 RowVersion 轉成保留列寫入順序。</summary>
internal static class F12ReservationRowClaim
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private const string ReservationTable = "new_f12reservation";
    private const string GenerationColumn = "new_generation";

    /// <summary>同一服務先以原版本條件取得保留，再讀寫後世代與版本。呼叫端可提供包含世代的完整讀回投影，避免重讀同一列。RowVersion 衝突及不明 SDK 結果原樣外拋。</summary>
    internal static Entity Run(IOrganizationService service, IPluginExecutionContext context, Entity prior,
        ColumnSet? readbackColumns = null)
    {
        if (!context.IsInTransaction || context.Mode != 0 || context.OrganizationId != OrganizationId ||
            context.OrganizationName != "goodshepherd20" || prior.LogicalName != ReservationTable ||
            prior.Id == Guid.Empty || !ValidVersion(prior.RowVersion) ||
            !prior.Attributes.TryGetValue(GenerationColumn, out var value) ||
            value is not int generation || generation < 0 || generation == int.MaxValue)
            throw Rejected();

        var next = generation + 1;
        var target = new Entity(ReservationTable, prior.Id) { RowVersion = prior.RowVersion };
        target[GenerationColumn] = next;
        if (service.Execute(new UpdateRequest
            {
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
                Target = target,
            }) is not UpdateResponse)
            throw Rejected();

        var current = service.Retrieve(ReservationTable, prior.Id, (readbackColumns ?? new ColumnSet(GenerationColumn, "versionnumber")));
        if (current == null || current.LogicalName != ReservationTable || current.Id != prior.Id ||
            !ValidVersion(current.RowVersion) || string.Equals(current.RowVersion, prior.RowVersion, StringComparison.Ordinal) ||
            !current.Attributes.TryGetValue(GenerationColumn, out var actual) || actual is not int read || read != next)
            throw Rejected();

        return current;
    }

    /// <summary>預期正式版本為正整數。缺值或非十進位格式不能在 SDK 轉換後滑入非條件更新。</summary>
    internal static bool ValidVersion(string? value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version > 0;

    /// <summary>拒絕時只給固定動作代碼，避免外部推知正式保留主鍵或版本。</summary>
    private static InvalidOperationException Rejected() => new("GS2_F12_RESERVATION_ROW_CLAIM_REJECTED");
}
