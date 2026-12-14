/*
檔案整體說明

目的與定位：使用產品固定清冊，構建 G3／G4／G5 資料讀回測試的一次性交易及精確主鍵清冊。
主要流程：固定必要欄及鍵欄，由同一圖建立合法依賴。用不同主鍵組成原列、對照列與故障列，
缺範圍案例為純關聯鍵另建同教會父列，避免重複鍵掩蓋缺欄拒絕。一般逐鍵驗收同交易清理，雙教會驗收在兩方刪除之間讀回原主鍵；場地競爭另外建構兩筆只建立交易。
使用邊界與維護：固定產品清冊與本案保留測試教會代碼，欄型或依賴無法解析即拒絕。外部父列僅允許
合成 account、contact、登錄中且無憑證的 Channel。未使用現場資料、SQL、LINE 或金流。
生命週期與驗證：每次建圖只擁有該案 SDK 請求資料，不接 SDK 或鎖。主鍵、請求及讀回位置由呼叫端
保存至交易與清理確認完成。離線測試檢查圖、鍵碰撞及反序清理，不能代替實機查證。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Dynamics.Deployment.Schema;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>只為具名階段驗收生成合成資料。所有外部查閱由同一交易內的新主鍵滿足。</summary>
internal static class PhaseReadbackFixtures
{
    private const string Tenant = "new_tenantid";

    /// <summary>由固定載入器讀取階段清冊。陌生工作包不得改指定路徑或組織。</summary>
    internal static SchemaDefinition Load(string wp)
    {
        var root = DeploymentCli.FindRepositoryRoot();
        return wp switch
        {
            "G3-0" => SchemaFiles.LoadG3ProductPhase(root),
            "G4-0" => SchemaFiles.LoadG4PlatformPhase(root, Gs2ReadbackTestBase.OrganizationName),
            "G5-0" => SchemaFiles.LoadG5ProductPhase(root),
            _ => throw new InvalidDataException("Unknown phase readback work package.")
        };
    }

    /// <summary>直屬表用教會，間接或平台範圍使用核定父列。匿名問卷回答不指向會友。</summary>
    internal static string Scope(string table) => table switch
    {
        "new_venueslotlock" => "new_venueid",
        "new_platformquotasnapshot" => "new_channelid",
        "new_surveyanswer" => "new_surveyid",
        _ => Tenant
    };

    /// <summary>建構兩筆借用及各自的半小時鎖。場地和教會是同案前置；只有中間一格共用鍵。</summary>
    internal static VenueRace OverlappingBookings(string code)
    {
        var graph = new Graph(Load("G3-0"), code);
        var left = graph.Record("new_venuebooking", 0);
        var right = graph.Record("new_venuebooking", 1);
        var origin = new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        left["new_starton"] = origin;
        left["new_endon"] = origin.AddHours(1);
        right["new_starton"] = origin.AddMinutes(30);
        right["new_endon"] = origin.AddMinutes(90);
        var leftRows = new[] { left, Slot(left, "203101010800"), Slot(left, "203101010830") };
        var rightRows = new[] { right, Slot(right, "203101010830"), Slot(right, "203101010900") };
        return new VenueRace(graph.Ordered.ToArray(), leftRows, rightRows);
    }

    /// <summary>每一格都由本案借用獨立擁有主鍵，借用間的重疊只透過場地與時段替代鍵呈現。</summary>
    private static Entity Slot(Entity booking, string slotKey)
    {
        var row = new Entity("new_venueslotlock", Guid.NewGuid());
        row["new_name"] = "GS2-PhaseProbe-" + row.Id.ToString("N");
        row["new_venueid"] = booking.GetAttributeValue<EntityReference>("new_venueid");
        row["new_bookingid"] = booking.ToEntityReference();
        row["new_slotkey"] = slotKey;
        return row;
    }

    /// <summary>本案前置列與兩個獨立候選，依請求順序保存。唯有守門實機案例可送出 SDK 請求。</summary>
    internal sealed record VenueRace(Entity[] Foundation, Entity[] Left, Entity[] Right);

    /// <summary>第 3 個業務候選與原案共享指定鍵，正向對照只在一個目標鍵欄不同。其他鍵不得一併碰撞。</summary>
    internal static Fixture Duplicate(SchemaDefinition schema, string table, SchemaKey key, string code)
    {
        var graph = new Graph(schema, code);
        var contract = schema.Entities.Single(entity => entity.LogicalName == table);
        var varying = key.Attributes.Select(name => contract.Fields.Single(field => field.LogicalName == name))
            .OrderBy(field => field.Type == "lookup").ThenBy(field => field.LogicalName == Tenant).First();
        var control = graph.Record(table, 0, varying.Type == "lookup" ? varying.LogicalName : null);
        var first = graph.Record(table, 1);
        var duplicate = graph.Record(table, 2);
        foreach (var name in key.Attributes)
        {
            if (name != varying.LogicalName) control[name] = first[name];
            duplicate[name] = first[name];
        }
        Gs2ReadbackTestBase.Require(!Equals(first[varying.LogicalName], control[varying.LogicalName]), "independent positive-control key");
        return CommitOrRollback([.. graph.Ordered, control, first, duplicate]);
    }

    /// <summary>生成合法控制列及同結構但缺指定範圍查閱的故障列，兩列各自擁有新主鍵。</summary>
    internal static Fixture MissingScope(SchemaDefinition schema, string table, string code)
    {
        var graph = new Graph(schema, code);
        var valid = graph.Record(table, 0);
        // 這兩張關聯表的鍵完全由父參照組成。只改其中一個父列，讓同教會的合法列與
        // 故障列在去掉範圍欄後仍有不同的鍵，避免先遇到 0x80040237。
        var distinctParent = table switch
        {
            "new_conflictmember" => "new_conflictgroupid",
            "new_serviceteammember" => "new_serviceteamid",
            _ => null
        };
        var missing = graph.Record(table, 1, distinctParent);
        Gs2ReadbackTestBase.Require(missing.Attributes.Remove(Scope(table)), "required scope fixture");
        return CommitOrRollback([.. graph.Ordered, valid, missing]);
    }

    /// <summary>以兩個獨立教會建立測試列，清理其一後同時查詢兩個原 ID，最後釋放另一方。</summary>
    internal static Fixture Cleanup(SchemaDefinition schema, string table, string[] codes)
    {
        Gs2ReadbackTestBase.Require(codes.Length == 2 && !string.Equals(codes[0], codes[1], StringComparison.OrdinalIgnoreCase),
            "distinct cleanup tenant codes");
        var left = new Graph(schema, codes[0]);
        var right = new Graph(schema, codes[1]);
        var first = left.Record(table, 0);
        var second = right.Record(table, 0);
        Entity[] firstRows = [.. left.Ordered, first];
        Entity[] secondRows = [.. right.Ordered, second];
        Entity[] rows = [.. firstRows, .. secondRows];
        var transaction = Create(rows, returnResponses: true);
        AppendCleanup(transaction, firstRows);
        var observation = transaction.Requests.Count;
        transaction.Requests.Add(new RetrieveMultipleRequest
        {
            Query = Gs2ReadbackTestBase.ExactIds(table, table + "id", [first.Id, second.Id], Tenant)
        });
        AppendCleanup(transaction, secondRows);
        return new Fixture(rows, transaction, observation);
    }

    /// <summary>即使故障列意外被接受，交易也包含反序精確刪除，成功回應仍會被驗收程式拒絕。</summary>
    private static Fixture CommitOrRollback(Entity[] rows)
    {
        var transaction = Create(rows, returnResponses: false);
        AppendCleanup(transaction, rows);
        return new Fixture(rows, transaction, rows.Length - 1);
    }

    /// <summary>依父子順序向全新的交易加入 Create，輸入是本案合成列全集。</summary>
    internal static ExecuteTransactionRequest Create(Entity[] rows, bool returnResponses)
    {
        var transaction = new ExecuteTransactionRequest { Requests = [], ReturnResponses = returnResponses };
        foreach (var row in rows) transaction.Requests.Add(new CreateRequest { Target = row });
        return transaction;
    }

    /// <summary>刪除只用本案新主鍵，子列先於父列。沒有按名稱或會員範圍批次刪除。</summary>
    private static void AppendCleanup(ExecuteTransactionRequest transaction, Entity[] rows)
    {
        foreach (var row in rows.Reverse())
            transaction.Requests.Add(new DeleteRequest { Target = row.ToEntityReference() });
    }

    /// <summary>單一測試的合成列與交易。Observation 指向故障請求或兩個精確主鍵的唯讀查詢。</summary>
    internal sealed record Fixture(Entity[] Rows, ExecuteTransactionRequest Transaction, int Observation);

    /// <summary>固定清冊的父列按需生成，在單案內快取已擁有的合成身份及建立順序。</summary>
    private sealed class Graph(SchemaDefinition schema, string code)
    {
        private readonly Dictionary<(string LogicalName, int Variant), Entity> parents = new();
        private readonly List<Entity> ordered = [];
        private readonly HashSet<string> visiting = new(StringComparer.Ordinal);

        /// <summary>先父後子的本案合成依賴順序，由同步建圖程式持有至交易建構完成。</summary>
        internal IReadOnlyList<Entity> Ordered => ordered;

        /// <summary>從最小必要欄及鍵欄建立合成列，必要時建立同案範圍的第二個查閱控制值。</summary>
        internal Entity Record(string name, int variant, string? variantLookup = null)
        {
            if (!visiting.Add(name)) throw new InvalidDataException("Cycle in phase readback fixture lookups.");
            try
            {
                var row = new Entity(name, Guid.NewGuid());
                var marker = "GS2-PhaseProbe-" + row.Id.ToString("N");
                switch (name)
                {
                    case "account":
                        row["name"] = marker;
                        row["new_tenantcode"] = code;
                        row["new_product"] = "GoodShepherd2";
                        row["new_istenant"] = new OptionSetValue(100000001);
                        row["new_istesttenant"] = new OptionSetValue(100000001);
                        break;
                    case "contact":
                        row["lastname"] = marker;
                        row["parentcustomerid"] = Reference("account", 0);
                        break;
                    case "new_linechannel":
                        row["new_name"] = marker;
                        row["new_channelid"] = "GS2-" + row.Id.ToString("N")[..16];
                        row["new_product"] = "GoodShepherd2";
                        row["new_channeltype"] = new OptionSetValue(100000000);
                        row["new_channelstatus"] = new OptionSetValue(100000000);
                        break;
                    default:
                        var table = schema.Entities.Single(entity => entity.LogicalName == name);
                        foreach (var field in table.Fields.Where(field => field.Required ||
                                     table.Keys.Any(key => key.Attributes.Contains(field.LogicalName, StringComparer.Ordinal))))
                        {
                            // 教會查閱不跨租戶。可變查閱欄只用另一個本案新建的非教會父列。
                            row[field.LogicalName] = field.Type == "lookup"
                                ? Reference(field.Target, field.LogicalName == variantLookup && field.Target != "account" ? 1 : 0)
                                : Scalar(field, row.Id, marker, variant);
                        }
                        break;
                }
                return row;
            }
            finally
            {
                visiting.Remove(name);
            }
        }

        /// <summary>相同角色的父列共享同案穩定主鍵。不同變體僅用於正向鍵對照。</summary>
        private EntityReference Reference(string target, int variant)
        {
            if (!parents.TryGetValue((target, variant), out var row))
            {
                row = Record(target, variant);
                parents.Add((target, variant), row);
                ordered.Add(row);
            }
            return row.ToEntityReference();
        }

        /// <summary>型別及值域皆由固定清冊約束，日期使用不受當前教會資料影響的合成時間。</summary>
        private static object Scalar(SchemaField field, Guid id, string marker, int variant) => field.Type switch
        {
            "string" => field.LogicalName switch
            {
                "new_name" => marker,
                "new_monthkey" or "new_periodkey" => FormattableString.Invariant($"2031-{variant + 1:D2}"),
                "new_slotkey" => FormattableString.Invariant($"2031010{variant + 1}0800"),
                _ => id.ToString("N")[..Math.Min(field.MaxLength, 32)]
            },
            "integer" => checked((field.Minimum ?? 1) + variant),
            "choice" => new OptionSetValue(field.Options[variant % field.Options.Count].Value),
            "datetime" => new DateTime(2031, 1, variant + 1,
                field.Format == "DateOnly" ? 0 : field.LogicalName == "new_endon" ? 10 : 8, 0, 0, DateTimeKind.Utc),
            _ => throw new InvalidDataException("Unsupported required phase fixture field type.")
        };
    }
}
