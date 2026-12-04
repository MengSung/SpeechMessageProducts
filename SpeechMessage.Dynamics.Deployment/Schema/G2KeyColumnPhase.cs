/*
 * 檔案整體說明
 * 目的與定位：提供 G2-0 第一份結構計畫及補值命令共用的六個既有表鍵欄規格。
 * 主要功能與流程：以固定 logical name、顯示名稱與字串長度產生單階段定義。
 * 驗證逐項核對六個可空字串欄，避免補值前加入索引、其他欄位或既有實體變更。
 * 使用邊界與維護：只傳遞不可變規格和操作內資料，無 SDK、檔案、連線或背景工作。
 * 由結構規劃與合成 SDK 測試覆蓋欄位一致、組織識別、建立及已發布讀回。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>核定的 G2-0 六個待補鍵欄，供結構部署及舊列補值共用。</summary>
internal static class G2KeyColumnPhase
{
    internal const int Number = 10;
    internal const string Option = "10-key-columns";
    internal const string Organization = "goodshepherd20";

    /// <summary>補鍵前必須已發布的表與欄位規格。資料不含任何 SDK 狀態或資料列。</summary>
    internal static IReadOnlyList<(string Entity, string DisplayName, string Field, string FieldDisplayName, int MaximumLength)> Columns { get; } =
        Array.AsReadOnly(new[]
        {
            ("new_present_record", "出席紀錄", "new_dedupekey", "去重鍵", 150),
            ("new_group_present_weekly_report", "小組週報", "new_dedupekey", "去重鍵", 100),
            ("new_registration_form", "報名單", "new_dedupekey", "去重鍵", 100),
            ("new_fee", "收費單", "new_merchantorderno", "商家訂單編號", 40),
            ("new_dedication", "奉獻", "new_merchantorderno", "商家訂單編號", 40),
            ("new_dedication_booking", "奉獻預約", "new_merchantorderno", "商家訂單編號", 40)
        });

    /// <summary>產生只含六個既有表與待補欄位的定義，先保持可空直到舊資料盤點完成。</summary>
    internal static SchemaDefinition Create() => new()
    {
        SchemaVersion = 1,
        ActivePhase = Number,
        PhaseScope = Option,
        Solution = "SpeechMessageCore",
        Publisher = "SpeechMessagePublisher",
        Prefix = "new",
        Entities = Array.AsReadOnly(Columns.Select(column => new SchemaEntity
        {
            LogicalName = column.Entity,
            DisplayName = column.DisplayName,
            PluralName = column.DisplayName,
            Fields = Array.AsReadOnly(new[] { new SchemaField
            {
                LogicalName = column.Field,
                DisplayName = column.FieldDisplayName,
                Type = "string",
                Phase = Number,
                MaxLength = column.MaximumLength
            } })
        }).ToArray())
    };

    /// <summary>核對完整定義雜湊，範圍與欄位規格任一偏離即拒絕整批。</summary>
    internal static void Validate(SchemaDefinition definition)
    {
        if (definition.Views is not { Count: 0 } || definition.Forms is not { Count: 0 } ||
            !string.Equals(SchemaFiles.HashValue(definition), SchemaFiles.HashValue(Create()), StringComparison.Ordinal))
            throw new InvalidDataException("G2 key column schema must match the six approved columns.");
    }
}
