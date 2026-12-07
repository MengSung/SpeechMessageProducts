/*
檔案整體說明
目的與定位：將 G3-0 行事曆八值欄取證綁到 goodshepherd20 的原 371 筆結構計畫。
主要流程：只選原計畫的行事曆建表、主欄和事件類型欄。依同一 SDK 回應表 ID 與方案根模式，
逐筆算出僅建表或建表與建欄均已完成的餘項。外層仍須以獨立的已發布／工作中繼資料重算並比對。
使用邊界與維護：計畫雜湊是內容完整性，須由外層比對釘選原件及當次鮮讀。沒有寫入、發布、
SDK、密鑰、跨組織或跨命令狀態。測試注入組織、操作、根模式和正式 ID 漂移，確認無部分餘項。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>比對原計畫身分，只為新建的行事曆表計算兩種取證狀態的原案餘項。</summary>
internal static class G3CalendarSamplingPlan
{
    /// <summary>原 phase 11 計畫的行事曆主表。</summary>
    internal const string Table = "new_calendarevent";

    /// <summary>原 phase 11 核定的八值局部選項欄。</summary>
    internal const string Column = "new_eventtype";

    /// <summary>選取兩筆正式操作。完整計畫重新規劃及固定來源驗證由外層執行。</summary>
    internal static (SchemaOperation Table, SchemaOperation Column) SelectOperations(SchemaPlan original)
    {
        if (original.Organization != "goodshepherd20" ||
            original.OrganizationId != new Guid("ec4d281b-bbe7-f111-8cce-00155d007916") ||
            original.SchemaVersion != 1 || original.Operations.Count != 371 || original.PendingKeys.Count != 0 ||
            original.Sha256 != SchemaFiles.HashValue(original with { Sha256 = "" }))
            throw Invalid();

        var table = new SchemaOperation("CreateEntity", Table, "new_name", Guid.Empty);
        var column = new SchemaOperation("CreateAttribute", Table, Column, Guid.Empty);
        if (original.Operations[0] != table || original.Operations[21] != column ||
            original.Operations.Count(operation => operation == table) != 1 ||
            original.Operations.Count(operation => operation == column) != 1)
            throw Invalid();
        return (table, column);
    }

    /// <summary>
    /// 只在同表正式根明確涵蓋所有子元件時省略其納入。尚未建立的欄位保留建立與納入兩項，
    /// 使一般規劃器計算出的實際餘項能逐筆重驗，避免遺漏新成員。
    /// </summary>
    internal static IReadOnlyList<SchemaOperation> ExpectedRemaining(SchemaPlan original, Guid tableId,
        SchemaComponentState root, bool columnCaptured)
    {
        var (table, column) = SelectOperations(original);
        if (tableId == Guid.Empty || root is not { Type: 1, RootBehavior: 0, RootId: null } ||
            root.ObjectId != tableId || root.Id == Guid.Empty || root.Id == tableId ||
            original.Operations[175] != new SchemaOperation("IncludeEntity", Table, Table, Guid.Empty) ||
            original.Operations[176] != new SchemaOperation("IncludeAttribute", Table, "new_name", Guid.Empty) ||
            original.Operations[178] != new SchemaOperation("IncludeAttribute", Table, Column, Guid.Empty))
            throw Invalid();

        var remaining = original.Operations.Where(operation => operation != table &&
            operation != original.Operations[175] && operation != original.Operations[176] &&
            (!columnCaptured || operation != column && operation != original.Operations[178])).ToArray();
        if (remaining.Length != (columnCaptured ? 366 : 368))
            throw Invalid();
        return Array.AsReadOnly(remaining);
    }

    /// <summary>拒絕不完整、被改寫或超出原案的資料，不回顯來源本文。</summary>
    private static InvalidDataException Invalid() =>
        new("G3 calendar sampling requires the exact original calendar operations and the same approved solution root.");
}
