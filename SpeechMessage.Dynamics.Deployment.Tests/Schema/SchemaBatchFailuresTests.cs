/*
檔案整體說明

目的與定位：驗證結構合批命令遇到已確認的單項 SDK fault 時，正確保留原變更單、阻斷依賴並讓獨立元件留待套用。
主要功能：以兩張合成清冊建立跨來源 Lookup 依賴，注入建表與建欄 fault，驗證建鍵及相對應的方案納入狀態，並核對同表的獨立欄／鍵可以繼續。
證據與故障注入：同一 UTC 時刻注入兩個服務 fault，驗證各自的來源、操作、遮罩內容、SDK request 及錯誤碼完整留在不同目錄；另以一般檔案堵住回執目錄，確認保存失敗會連同原始 fault 拋出。
使用邊界與清理：資料、服務例外及回報 callback 都由個別測試建立，沒有真實客戶資料、連線、租約或後台工作。各測試只在自己的系統暫存目錄同步寫入，使用 finally 刪除整個測試證據目錄。
維護驗證：以受限部署測試專案的離線篩選執行本類別；結果證明元件依賴及回執契約，不代表實機套用、失敗型別分類或發布已完成。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>測試確定失敗的元件如何在合批中阻斷後續依賴，以及操作證據是否隔離。</summary>
public sealed class SchemaBatchFailuresTests
{
    /// <summary>注入跨單建表 fault 與同表建欄 fault，斷言略過會往鍵及方案納入傳遞，其他元件仍可套用。</summary>
    [Fact]
    public void SkipDependent_PropagatesOnlyMissingComponentDependencies()
    {
        var directory = Directory.CreateTempSubdirectory("schema-batch-dependencies-");
        try
        {
            var source = new SchemaDefinition
            {
                ChangeOrderId = "CR-B-014",
                Entities =
                [
                    new SchemaEntity
                    {
                        LogicalName = "new_other",
                        Fields =
                        [
                            new SchemaField { LogicalName = "new_targetid", Type = "lookup", Target = "new_missing" },
                            new SchemaField { LogicalName = "new_code", Type = "string" },
                            new SchemaField { LogicalName = "new_reference", Type = "string" }
                        ],
                        Keys =
                        [
                            new SchemaKey { LogicalName = "new_ak_target", Attributes = ["new_targetid"] },
                            new SchemaKey { LogicalName = "new_ak_code", Attributes = ["new_code"] },
                            new SchemaKey { LogicalName = "new_ak_reference", Attributes = ["new_reference"] }
                        ]
                    }
                ]
            };
            var tracker = new SchemaBatchFailures(directory.FullName, new FixedClock(), _ => { });
            var failedTable = Operation("CreateEntity", "new_missing", "new_name", "CR-A-011");
            var failedField = Operation("CreateAttribute", "new_other", "new_code");
            var fault = Fault(-1201);
            tracker.Record(failedTable, new CreateEntityRequest(), fault);
            tracker.Record(failedField, new CreateAttributeRequest(), fault);

            var skipped = new[]
            {
                Operation("CreateAttribute", "new_missing", "new_name", "CR-A-011"),
                Operation("IncludeEntity", "new_missing", "new_missing", "CR-A-011"),
                Operation("IncludeAttribute", "new_missing", "new_name", "CR-A-011"),
                Operation("CreateLookup", "new_other", "new_targetid"),
                Operation("CreateKey", "new_other", "new_ak_target"),
                Operation("CreateKey", "new_other", "new_ak_code"),
                Operation("IncludeAttribute", "new_other", "new_targetid"),
                Operation("IncludeAttribute", "new_other", "new_code"),
                Operation("IncludeKey", "new_other", "new_ak_target"),
                Operation("IncludeKey", "new_other", "new_ak_code")
            };
            Assert.All(skipped, operation =>
            {
                Assert.True(tracker.SkipDependent(operation, source));
                Assert.Equal("DependencyFailed", tracker.Status(operation));
            });
            Assert.True(tracker.SkipDependent(skipped[3], source));

            var independent = new[]
            {
                Operation("CreateAttribute", "new_other", "new_reference"),
                Operation("CreateKey", "new_other", "new_ak_reference"),
                Operation("IncludeEntity", "new_other", "new_other"),
                Operation("IncludeAttribute", "new_other", "new_reference"),
                Operation("IncludeKey", "new_other", "new_ak_reference")
            };
            Assert.All(independent, operation =>
            {
                Assert.False(tracker.SkipDependent(operation, source));
                Assert.Null(tracker.Status(operation));
            });

            var receipts = Directory.GetFiles(directory.FullName, "schema-batch-operation.json", SearchOption.AllDirectories)
                .Select(ReadReceipt).ToArray();
            Assert.Equal(skipped.Length + 2, receipts.Length);
            var lookup = Assert.Single(receipts, receipt => receipt.GetProperty("operation").GetProperty("kind").GetString() == "CreateLookup");
            Assert.Equal("CR-B-014", lookup.GetProperty("operation").GetProperty("changeOrderId").GetString());
            Assert.Equal("CR-A-011", lookup.GetProperty("dependsOn").GetProperty("changeOrderId").GetString());
            Assert.Equal("new_missing", lookup.GetProperty("dependsOn").GetProperty("entity").GetString());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>同秒兩個來源 fault 須各自留存且先落檔再回報，合成 fault 內的認證文字不得進入檔案。</summary>
    [Fact]
    public void Record_PersistsAndReportsTwoDistinctFaultsWithoutReplacingEvidence()
    {
        var directory = Directory.CreateTempSubdirectory("schema-batch-faults-");
        try
        {
            var first = Operation("CreateAttribute", "new_first", "new_text", "CR-A-011");
            var second = Operation("CreateLookup", "new_second", "new_lookup");
            var firstFault = Fault(-1201);
            var secondFault = Fault(-1202);
            var reported = new List<Exception>();
            var tracker = new SchemaBatchFailures(directory.FullName, new FixedClock(), exception =>
            {
                reported.Add(exception);
                Assert.Equal(reported.Count, Directory.GetFiles(directory.FullName, "schema-batch-operation.json",
                    SearchOption.AllDirectories).Length);
                Assert.Equal(reported.Count, Directory.GetFiles(directory.FullName, "schema-apply-failure.json",
                    SearchOption.AllDirectories).Length);
            });
            tracker.Record(first, new CreateAttributeRequest(), firstFault);
            tracker.Record(second, new CreateOneToManyRequest(), secondFault);

            Assert.Equal("Failed", tracker.Status(first));
            Assert.Equal("Failed", tracker.Status(second));
            Assert.Collection(reported, exception => Assert.Same(firstFault, exception),
                exception => Assert.Same(secondFault, exception));

            var folders = directory.GetDirectories();
            Assert.Equal(2, folders.Length);
            Assert.All(folders, folder => Assert.Matches("^batch-fault-[0-9a-f]{32}$", folder.Name));
            var bySource = folders.ToDictionary(folder => ReadReceipt(Path.Combine(folder.FullName, "schema-batch-operation.json"))
                .GetProperty("operation").GetProperty("changeOrderId").GetString()!, StringComparer.Ordinal);
            var firstReceipt = ReadReceipt(Path.Combine(bySource["CR-A-011"].FullName, "schema-apply-failure.json"));
            var secondReceipt = ReadReceipt(Path.Combine(bySource["CR-B-014"].FullName, "schema-apply-failure.json"));
            Assert.Equal("CreateAttribute", firstReceipt.GetProperty("requestType").GetString());
            Assert.Equal("CreateOneToMany", secondReceipt.GetProperty("requestType").GetString());
            Assert.Equal(-1201, firstReceipt.GetProperty("faults")[0].GetProperty("errorCode").GetInt32());
            Assert.Equal(-1202, secondReceipt.GetProperty("faults")[0].GetProperty("errorCode").GetInt32());
            Assert.DoesNotContain("synthetic-secret-value", secondReceipt.GetRawText(), StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>堵住目錄時，保存失敗必須保留真實 fault 並傳回呼叫端，未落檔不能發布狀態或回報成功。</summary>
    [Fact]
    public void Record_WhenEvidenceCannotBeWritten_PreservesOriginalFaultAndStops()
    {
        var directory = Directory.CreateTempSubdirectory("schema-batch-fault-write-");
        try
        {
            var blockedPath = Path.Combine(directory.FullName, "not-a-directory");
            File.WriteAllText(blockedPath, "occupied");
            var reported = new List<Exception>();
            var tracker = new SchemaBatchFailures(blockedPath, new FixedClock(), reported.Add);
            var operation = Operation("CreateEntity", "new_missing", "new_name");
            var fault = Fault(-1201);

            var exception = Assert.Throws<AggregateException>(() => tracker.Record(operation, new CreateEntityRequest(), fault));

            Assert.Same(fault, exception.InnerExceptions[0]);
            Assert.IsAssignableFrom<IOException>(exception.InnerExceptions[1]);
            Assert.Null(tracker.Status(operation));
            Assert.Empty(reported);
            Assert.Equal("occupied", File.ReadAllText(blockedPath));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>建立只具合成結構識別的操作，讓來源歸屬能與依賴元件身分分別驗證。</summary>
    private static SchemaOperation Operation(string kind, string entity, string name, string changeOrderId = "CR-B-014")
        => new(kind, entity, name, Guid.Empty) { ChangeOrderId = changeOrderId };

    /// <summary>建立含已知測試秘密及錯誤碼的 typed fault，完全在本機並可辨識遮罩前後差異。</summary>
    private static FaultException<OrganizationServiceFault> Fault(int code)
        => new(new OrganizationServiceFault { ErrorCode = code, Message = "synthetic fault token=synthetic-secret-value" });

    /// <summary>讀取脫離 JSON 文件生命週期的證據值，解析 owner 在方法返回前即釋放。</summary>
    private static JsonElement ReadReceipt(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }

    /// <summary>刻意讓不同 fault 具相同時間，驗證檔案隔離不仰賴時間戳記。</summary>
    private sealed class FixedClock : TimeProvider
    {
        /// <summary>回傳 UTC 固定時刻，不擁有可計時資源或回呼。</summary>
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }
}
