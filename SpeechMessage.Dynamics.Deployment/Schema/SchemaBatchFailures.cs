/*
檔案整體說明

目的與定位：保存單次合批命令已確認的 SDK 元件失敗與後續結構依賴，提供逐項讀回可用的失敗狀態及來源單號。
主要流程：套用迴圈按已驗證計畫的順序呼叫本類別。建表、建欄或建鍵失敗時記錄元件身分；後續同表操作、指向失敗目標的 Lookup、使用缺少欄位的替代鍵、對應的方案納入會略過。獨立操作不受影響。每筆略過保存其直接依賴項，可沿同一套回執追溯原始服務錯誤。
信任邊界：執行端只傳入已驗證計畫、原始來源清冊與確定失敗的服務回應；取消、逾時等結果不確定的情況由呼叫端立即中止。目錄由命令擁有，只用程式生成的 GUID 命名子目錄，來源名稱不構成路徑。SDK 原 request 和例外交由既有遮罩器處理，不序列化原物件。
資源與失敗處理：跟隨命令有序單執行緒執行，集合只保存有界計畫中的失敗操作與狀態，命令結束即可回收。寫入使用既有不可覆寫檔案工具同步完成 flush 與關閉；兩份直接失敗證據都寫完才更新狀態及回報。寫入失敗即拋出，保留原始 SDK fault 及 I/O 原因，已落檔證據留供稽核。
維護驗證：合成測試注入建表及建欄 fault，驗跨單 Lookup、鍵和方案納入依賴、同時刻多項 fault 的獨立回執，以及落檔失敗時會停止；不連 D365。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>追蹤同一次合批中已確認的失敗及其缺少的結構元件，讓無相依的原計畫操作可以繼續。</summary>
internal sealed class SchemaBatchFailures
{
    private const string Failed = "Failed";
    private const string DependencyFailed = "DependencyFailed";
    private const string OperationFile = "schema-batch-operation.json";
    private readonly string directory;
    private readonly TimeProvider clock;
    private readonly Action<Exception> report;
    private readonly Dictionary<SchemaOperation, string> outcomes = new();
    private readonly Dictionary<string, SchemaOperation> missingTables = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Entity, string Name), SchemaOperation> missingFields = new();
    private readonly Dictionary<(string Entity, string Name), SchemaOperation> missingKeys = new();

    /// <summary>建立由單一有序套用迴圈擁有的追蹤器，使用該次命令已選定的證據目錄與共用例外回報入口。</summary>
    internal SchemaBatchFailures(string directory, TimeProvider clock, Action<Exception> report)
    {
        this.directory = Path.GetFullPath(directory);
        this.clock = clock;
        this.report = report;
    }

    /// <summary>只在有實際 SDK 失敗時才需縮小發布範圍或再次確認缺失新表。</summary>
    internal bool HasFailures => outcomes.Count != 0;

    /// <summary>
    /// 檢查原變更單清冊定義的直接結構依賴，只有已確認失敗或已據此略過的建立操作才會阻斷後續項目。
    /// 略過項目先寫入含來源與相依項的回執，再登記狀態；寫入失敗交由整個命令停止。
    /// </summary>
    internal bool SkipDependent(SchemaOperation operation, SchemaDefinition source)
    {
        if (outcomes.Count == 0)
            return false;
        if (outcomes.ContainsKey(operation))
            return true;

        var dependency = missingTables.GetValueOrDefault(operation.Entity);
        if (dependency is null)
        {
            var component = (operation.Entity, operation.Name);
            dependency = operation.Kind switch
            {
                "CreateLookup" => missingTables.GetValueOrDefault(source.Entities.Single(entity => entity.LogicalName == operation.Entity)
                    .Fields.Single(field => field.LogicalName == operation.Name && field.Phase <= source.ActivePhase).Target),
                "CreateKey" => source.Entities.Single(entity => entity.LogicalName == operation.Entity)
                    .Keys.Single(key => key.LogicalName == operation.Name).Attributes
                    .Select(attribute => missingFields.GetValueOrDefault((operation.Entity, attribute)))
                    .FirstOrDefault(failed => failed is not null),
                "IncludeAttribute" => missingFields.GetValueOrDefault(component),
                "IncludeKey" => missingKeys.GetValueOrDefault(component),
                _ => null
            };
        }
        if (dependency is null)
            return false;

        var capturedUtc = clock.GetUtcNow();
        _ = SchemaFiles.WriteNew(NewEvidenceDirectory(), OperationFile,
            new { CapturedUtc = capturedUtc, Operation = operation, Status = DependencyFailed, DependsOn = dependency });
        Mark(operation, DependencyFailed);
        return true;
    }

    /// <summary>
    /// 保存已確認的原始 SDK request 類型及服務 fault，再記錄來源操作並回報原例外。
    /// 保存失敗會保留兩個原始例外，呼叫端必須停止；本方法不判定服務失敗是否足以允許續作。
    /// </summary>
    internal void Record(SchemaOperation operation, OrganizationRequest request, Exception exception, bool reportImmediately = true)
    {
        try
        {
            var receiptDirectory = NewEvidenceDirectory();
            var capturedUtc = clock.GetUtcNow();
            SchemaApplyFailureEvidence.Write(receiptDirectory, request, exception, capturedUtc);
            _ = SchemaFiles.WriteNew(receiptDirectory, OperationFile,
                new { CapturedUtc = capturedUtc, Operation = operation, Status = Failed });
        }
        catch (Exception evidenceFailure)
        {
            throw new AggregateException("Schema batch operation failed and its failure evidence could not be saved.",
                exception, evidenceFailure);
        }

        Mark(operation, Failed);
        // 已判終止者會由命令最外層送出同一原錯，避免一次事故重複告警。
        if (reportImmediately) report(exception);
    }

    /// <summary>依完整原計畫操作及來源讀回狀態；在追蹤器中沒有失敗紀錄時交由 Published 查驗決定結果。</summary>
    internal string? Status(SchemaOperation operation) => outcomes.GetValueOrDefault(operation);

    /// <summary>使用與清冊、SDK 回應文字及時間戳無關的目錄名稱，併用既有 writer 確保證據不會覆寫。</summary>
    private string NewEvidenceDirectory()
    {
        if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Schema batch evidence directory must not be a link.");
        return Path.Combine(directory, "batch-fault-" + Guid.NewGuid().ToString("N"));
    }

    /// <summary>建立項目失敗會阻斷依賴此元件的操作；只有方案納入失敗時，已建立的元件仍可供獨立結構操作使用。</summary>
    private void Mark(SchemaOperation operation, string status)
    {
        outcomes.Add(operation, status);
        switch (operation.Kind)
        {
            case "CreateEntity":
                missingTables.Add(operation.Entity, operation);
                break;
            case "CreateAttribute":
            case "CreateLookup":
                missingFields.Add((operation.Entity, operation.Name), operation);
                break;
            case "CreateKey":
                missingKeys.Add((operation.Entity, operation.Name), operation);
                break;
        }
    }
}
