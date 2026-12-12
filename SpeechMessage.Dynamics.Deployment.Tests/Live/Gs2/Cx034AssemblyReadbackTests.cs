/*
檔案整體說明
目的與定位：CX-034 的專用唯讀組件取證，以及同一查詢邊界的離線驗證。
主要功能與流程：先排除 F12 專屬組件同名占用，再沿正式組件 ID 及資料版本查內容、父型別與兩個 account 守門型別。證據只交正式 ID、版本、SHA-256 與固定狀態，
供部署者比對組件原件、確認型別是否需另行放行。角色、實際執行身分與同交易資格各自取證。
使用邊界與維護：實機只借已驗 goodshepherd20 的既有唯讀租約，單頁最多兩筆。SDK 回傳的組件只在當次
計算雜湊，原內容不寫入回執；取不到內容時保留未知。根 SDK 及鎖由原讀回 owner 在完成或取消後釋放。離線測試只使用合成
查詢結果，注入占名重複、正規大小寫不符、檔案無效及錯外鍵，核對出入與主鍵皆屬當次案例。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Threading;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>保護正式取證查詢只讀精確組件和父型別，返回的雜湊可和同版封存檔獨立比較。</summary>
public sealed class Cx034AssemblyReadbackContractTests
{
    private const string AssemblyName = "SpeechMessage.Dynamics.F12.Plugins";
    private const string ParentName = "SpeechMessage.Dynamics.Platform.Plugins.F12.F12ParentV2Plugin";
    private const string CreateGuardName = "SpeechMessage.Dynamics.F12.Plugins.F12AccountCreateGuardPlugin";
    private const string UpdateGuardName = "SpeechMessage.Dynamics.F12.Plugins.F12AccountBaselineUpdateGuardPlugin";
    private const string ExpectedSha = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
    private static readonly Guid AssemblyId = new("4a92ef8d-4c36-4fdb-bf24-d9b6fdeec802");
    private static readonly Guid TypeId = new("2b3cfa63-069f-4799-a1a2-fdcfd80e6267");
    private static readonly Guid CreateTypeId = new("f656f7b7-9f7c-4394-bf84-fb24894d5a2d");
    private static readonly Guid UpdateTypeId = new("9be7792b-5477-4bde-b74d-5bd69bbacfba");

    /// <summary>用獨立已知位元組雜湊及正式 lookup 證實只查一個組件和一個型別，不公開原內容。</summary>
    [Fact]
    public void Reads_Exact_Assembly_Hash_And_Its_Parent_Type()
    {
        var requests = new List<QueryExpression>();
        var evidence = Cx034AssemblyReadback.Read(query =>
        {
            requests.Add(query);
            return query.EntityName == "pluginassembly"
                ? Rows(AssemblyRow())
                : Rows(query.Criteria.Conditions[1].Values[0] switch
                {
                    CreateGuardName => TypeRow(AssemblyId, CreateGuardName, CreateTypeId),
                    UpdateGuardName => TypeRow(AssemblyId, UpdateGuardName, UpdateTypeId),
                    _ => ParentRow(AssemblyId),
                });
        }, CancellationToken.None);

        Assert.Collection(requests,
            query =>
            {
                Assert.Equal("pluginassembly", query.EntityName);
                Condition(query, 0, "name", AssemblyName);
                Assert.DoesNotContain("content", query.ColumnSet.Columns);
            },
            query =>
            {
                Assert.Equal("pluginassembly", query.EntityName);
                Condition(query, 0, "pluginassemblyid", AssemblyId);
                Assert.Contains("content", query.ColumnSet.Columns);
            },
            query =>
            {
                Assert.Equal("plugintype", query.EntityName);
                Condition(query, 0, "pluginassemblyid", AssemblyId);
                Condition(query, 1, "typename", ParentName);
            },
            query => Condition(query, 1, "typename", CreateGuardName),
            query => Condition(query, 1, "typename", UpdateGuardName));
        Assert.All(requests, query => Assert.Equal(2, query.PageInfo.Count));
        Assert.Equal("Verified", evidence.AssemblyState);
        Assert.Equal(AssemblyId, evidence.AssemblyId);
        Assert.Equal("1.2.3.4", evidence.Version);
        Assert.Equal(ExpectedSha, evidence.AssemblySha256);
        Assert.Equal("Verified", evidence.ParentTypeState);
        Assert.Equal(TypeId, evidence.ParentTypeId);
        Assert.Equal(new[] { CreateTypeId, UpdateTypeId }, evidence.Guards.Select(guard => guard.Id!.Value));
        Assert.All(evidence.Guards, guard => Assert.Equal("Verified", guard.State));
    }

    /// <summary>完整查無、同名多筆、還有後頁或錯身分不能用單筆結果推論，且不查下一類元件。</summary>
    [Theory]
    [InlineData("missing", "Absent")]
    [InlineData("duplicate", "Ambiguous")]
    [InlineData("paged", "Ambiguous")]
    [InlineData("wrong-name", "InvalidIdentity")]
    [InlineData("invalid-content", "ContentUnknown")]
    [InlineData("changed-version", "ContentIdentityChanged")]
    public void Keeps_Unknown_Or_Absent_Assembly_Outside_Parent_Readback(string scenario, string state)
    {
        var count = 0;
        var evidence = Cx034AssemblyReadback.Read(query =>
        {
            count++;
            Assert.Equal("pluginassembly", query.EntityName);
            return scenario switch
            {
                "missing" => Rows(),
                "duplicate" => Rows(AssemblyRow(), AssemblyRow()),
                "paged" => new EntityCollection([AssemblyRow()]) { MoreRecords = true },
                "wrong-name" => Rows(AssemblyRow("SpeechMessage.Dynamics.Platform.Plugins")),
                "changed-version" when count == 2 => Rows(AssemblyRow(rowVersion: 124L)),
                "invalid-content" when count == 2 => Rows(AssemblyRow(content: "invalid:base64")),
                _ => Rows(AssemblyRow()),
            };
        }, CancellationToken.None);
        Assert.Equal(scenario is "invalid-content" or "changed-version" ? 2 : 1, count);
        Assert.Equal(state, evidence.AssemblyState);
        Assert.Null(evidence.AssemblySha256);
        Assert.Equal("NotInspected", evidence.ParentTypeState);
        Assert.Null(evidence.ParentTypeId);
        Assert.Empty(evidence.Guards);
    }

    /// <summary>同名型別不在原組件時視為身分錯誤，無型別則只證明完整單頁查無。</summary>
    [Theory]
    [InlineData(true, "InvalidIdentity")]
    [InlineData(false, "Absent")]
    public void Never_Reuses_An_Orphaned_Or_Different_Assembly_Type(bool wrong, string state)
    {
        var evidence = Cx034AssemblyReadback.Read(query => query.EntityName == "pluginassembly"
            ? Rows(AssemblyRow())
            : wrong ? Rows(ParentRow(Guid.NewGuid())) : Rows(), CancellationToken.None);
        Assert.Equal(ExpectedSha, evidence.AssemblySha256);
        Assert.Equal(state, evidence.ParentTypeState);
        Assert.Null(evidence.ParentTypeId);
    }

    /// <summary>兩個型別回成同主鍵或不同組件時不能算守門已查驗，父入口的獨立證據保留。</summary>
    [Theory]
    [InlineData("duplicate", "Ambiguous")]
    [InlineData("foreign", "InvalidIdentity")]
    public void Guard_Type_Identity_Must_Be_Independent(string fault, string state)
    {
        var evidence = Cx034AssemblyReadback.Read(query => query.EntityName == "pluginassembly"
            ? Rows(AssemblyRow())
            : Rows(query.Criteria.Conditions[1].Values[0] switch
            {
                CreateGuardName => TypeRow(fault == "foreign" ? Guid.NewGuid() : AssemblyId, CreateGuardName, UpdateTypeId),
                UpdateGuardName => TypeRow(AssemblyId, UpdateGuardName, UpdateTypeId),
                _ => ParentRow(AssemblyId),
            }), CancellationToken.None);

        Assert.Equal(TypeId, evidence.ParentTypeId);
        Assert.Equal(state, evidence.Guards[0].State);
        Assert.Null(evidence.Guards[0].Id);
        Assert.Equal(fault == "duplicate" ? "Ambiguous" : "Verified", evidence.Guards[1].State);
    }

    /// <summary>在呼叫前取消必須零 SDK 作業，篩選參數不會在此時建立另一筆讀取。</summary>
    [Fact]
    public void Honors_Cancellation_Before_Using_The_Read_Port()
    {
        Assert.Throws<OperationCanceledException>(() => Cx034AssemblyReadback.Read(
            _ => throw new InvalidOperationException("The read port must stay unused."), new CancellationToken(true)));
    }

    /// <summary>以合成字串 abc 表示三個已知位元組，正式組件 ID 在每個案例固定且無網路資源。</summary>
    private static Entity AssemblyRow(string name = AssemblyName, string content = "YWJj", long rowVersion = 123L) =>
        new("pluginassembly", AssemblyId)
        {
            ["name"] = name, ["version"] = "1.2.3.4", ["content"] = content, ["versionnumber"] = rowVersion,
        };

    /// <summary>建立父入口的合成正式主鍵及組件查閱。</summary>
    private static Entity ParentRow(Guid owner) => TypeRow(owner, ParentName, TypeId);

    /// <summary>使用指定識別和名稱建立合成型別，供錯組件及重複主鍵注入。</summary>
    private static Entity TypeRow(Guid owner, string name, Guid id) =>
        new("plugintype", id) { ["typename"] = name, ["pluginassemblyid"] = new EntityReference("pluginassembly", owner) };

    /// <summary>單次合成回應獨立擁有列集合，不實作任意資料寫入。</summary>
    private static EntityCollection Rows(params Entity[] rows) => new(rows);

    /// <summary>核對真查詢的精確等值條件，避免合成傳輸把寬查詢當作有效。</summary>
    private static void Condition(QueryExpression query, int index, string field, object expected)
    {
        var condition = query.Criteria.Conditions[index];
        Assert.Equal(field, condition.AttributeName);
        Assert.Equal(ConditionOperator.Equal, condition.Operator);
        Assert.Equal(expected, Assert.Single(condition.Values));
    }
}

/// <summary>組合現有 G1-7 實機 owner，只為固定測試組織輸出組件證據。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Kind", "D365Readback")]
[Trait("WP", "G1-7")]
public sealed class Cx034AssemblyCaptureTests
{
    /// <summary>驗證同次組織鎖和複本識別，再保存精確平台組件及父型別讀回。</summary>
    [Fact]
    public void CaptureF12PlatformAssembly() =>
        Gs2ReadbackTestBase.Run("goodshepherd20", owner => Console.WriteLine(owner.CaptureF12PlatformAssembly()), "G1-7");
}

internal sealed partial class Gs2ReadbackTestBase
{
    /// <summary>不把 SDK 列或組件內容寫入回執。證據檔由單次觀察命名，避免其他回合覆蓋。</summary>
    internal string CaptureF12PlatformAssembly()
    {
        var target = ReadF12InventoryTarget();
        var evidence = Cx034AssemblyReadback.Read(service.RetrieveMultiple, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.Combine(artifactRoot, "cx034-dedicated-assembly-" + target.ObservationId.ToString("N"));
        return SchemaFiles.WriteNew(directory, "f12-dedicated-assembly.json", new
        {
            EvidenceVersion = 2,
            Target = target,
            ObservedUtc = DateTimeOffset.UtcNow,
            AssemblyName = Cx034AssemblyReadback.PlatformAssemblyName,
            ParentTypeName = Cx034AssemblyReadback.ParentTypeName,
            Evidence = evidence,
        });
    }
}

/// <summary>只透過注入的有界查詢讀取固定 F12 平台組件與父型別，不建立服務或持久化。</summary>
internal static class Cx034AssemblyReadback
{
    /// <summary>固定平台組件名稱，不能由呼叫者輸入其他組件。</summary>
    internal const string PlatformAssemblyName = "SpeechMessage.Dynamics.F12.Plugins";

    private const string CreateGuardName = "SpeechMessage.Dynamics.F12.Plugins.F12AccountCreateGuardPlugin";
    private const string UpdateGuardName = "SpeechMessage.Dynamics.F12.Plugins.F12AccountBaselineUpdateGuardPlugin";

    /// <summary>固定父入口類型；SDK 字串搜尋後仍比較精確正式名。</summary>
    internal const string ParentTypeName = "SpeechMessage.Dynamics.Platform.Plugins.F12.F12ParentV2Plugin";

    private const int MaxAssemblyBytes = 4 * 1024 * 1024;
    private const int PageBudget = 2;

    /// <summary>只回傳跨程序可保全的正式純值和判定狀態，不能用來代替角色或交易資格。</summary>
    internal sealed record Evidence(string AssemblyState, Guid? AssemblyId, string? Version, string? AssemblySha256,
        string ParentTypeState, Guid? ParentTypeId, IReadOnlyList<ComponentType> Guards);

    /// <summary>只回傳固定型別名、判定與原正式主鍵。型別存在仍需獨立驗步驟、階段及執行身分。</summary>
    internal sealed record ComponentType(string Name, string State, Guid? Id);

    /// <summary>
    /// 由單次取證 owner 借入固定組織的唯讀查詢。只比較首次完整單頁，資料侷限在當次方法；
    /// 取消向外傳播，SDK 故障保留固定分類，取不到內容時不推論有可部署的父型別。
    /// </summary>
    internal static Evidence Read(Func<QueryExpression, EntityCollection> retrieve, CancellationToken cancellationToken)
    {
        var query = Query("pluginassembly", new ColumnSet("name", "version", "versionnumber"));
        query.Criteria.AddCondition("name", ConditionOperator.Equal, PlatformAssemblyName);
        var (assemblyState, assembly) = ReadOne(retrieve, query, cancellationToken);
        if (assembly is null)
            return new(assemblyState, null, null, null, "NotInspected", null, Array.Empty<ComponentType>());

        if (!assembly.Attributes.TryGetValue("version", out var versionValue) ||
            versionValue is not string { Length: > 0 and <= 64 } version || !Version.TryParse(version, out _) ||
            !MatchesAssembly(assembly, version, out var rowVersion))
            return new("InvalidIdentity", null, null, null, "NotInspected", null, Array.Empty<ComponentType>());

        // 只有唯一列才取內容，避免名稱碰撞時下載兩份組件；用同一資料版本阻止跨快照取證。
        query = Query("pluginassembly", new ColumnSet("name", "version", "versionnumber", "content"));
        query.Criteria.AddCondition("pluginassemblyid", ConditionOperator.Equal, assembly.Id);
        var (contentState, content) = ReadOne(retrieve, query, cancellationToken);
        if (content is null)
            return new("Content" + contentState, assembly.Id, version, null, "NotInspected", null, Array.Empty<ComponentType>());
        if (content.Id != assembly.Id || !MatchesAssembly(content, version, out var readVersion) || readVersion != rowVersion)
            return new("ContentIdentityChanged", assembly.Id, version, null, "NotInspected", null, Array.Empty<ComponentType>());

        var sha = content.Attributes.TryGetValue("content", out var value) ? HashContent(value as string) : null;
        if (sha is null)
            return new("ContentUnknown", assembly.Id, version, null, "NotInspected", null, Array.Empty<ComponentType>());

        ComponentType[] entries =
        [
            ReadType(retrieve, assembly.Id, ParentTypeName, cancellationToken),
            ReadType(retrieve, assembly.Id, CreateGuardName, cancellationToken),
            ReadType(retrieve, assembly.Id, UpdateGuardName, cancellationToken),
        ];

        var repeatedIds = entries.Where(entry => entry.Id.HasValue).GroupBy(entry => entry.Id)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        if (repeatedIds.Count > 0)
            entries = entries.Select(entry => repeatedIds.Contains(entry.Id)
                ? entry with { State = "Ambiguous", Id = null }
                : entry).ToArray();

        return new("Verified", assembly.Id, version, sha, entries[0].State, entries[0].Id,
            Array.AsReadOnly(entries[1..]));
    }

    /// <summary>每個固定型別均以同一組件父鍵查詢，並重驗精確名稱及 lookup 正式值。</summary>
    private static ComponentType ReadType(Func<QueryExpression, EntityCollection> retrieve, Guid ownerId,
        string name, CancellationToken cancellationToken)
    {
        var query = Query("plugintype", new ColumnSet("typename", "pluginassemblyid"));
        query.Criteria.AddCondition("pluginassemblyid", ConditionOperator.Equal, ownerId);
        query.Criteria.AddCondition("typename", ConditionOperator.Equal, name);
        var (state, row) = ReadOne(retrieve, query, cancellationToken);
        if (row is null) return new(name, state, null);
        if (!row.Attributes.TryGetValue("typename", out var typeName) || typeName is not string exact || exact != name ||
            !row.Attributes.TryGetValue("pluginassemblyid", out var typeOwner) ||
            typeOwner is not EntityReference { LogicalName: "pluginassembly" } owner || owner.Id != ownerId)
            return new(name, "InvalidIdentity", null);
        return new(name, state, row.Id);
    }

    /// <summary>同名且同一組件版號仍需比對 SDK 資料版本，以防內容取自併行變更後的列。</summary>
    private static bool MatchesAssembly(Entity row, string version, out long rowVersion)
    {
        rowVersion = 0;
        if (!row.Attributes.TryGetValue("name", out var name) || name is not string exact || exact != PlatformAssemblyName ||
            !row.Attributes.TryGetValue("version", out var number) || number is not string raw || raw != version ||
            !row.Attributes.TryGetValue("versionnumber", out var revision) || revision is not long value || value <= 0)
            return false;

        rowVersion = value;
        return true;
    }

    /// <summary>以有界單頁辨識重複，頁面不完整就拒絕以第一筆推定唯一。</summary>
    private static QueryExpression Query(string table, ColumnSet columns) => new(table)
    {
        ColumnSet = columns,
        PageInfo = new PagingInfo { Count = PageBudget, PageNumber = 1 },
    };

    /// <summary>只接受完整且有正式 ID 的確切一筆。沒有後續分頁、重試或私有查詢輸出。</summary>
    private static (string State, Entity? Row) ReadOne(Func<QueryExpression, EntityCollection> retrieve,
        QueryExpression query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var result = retrieve(query);
            cancellationToken.ThrowIfCancellationRequested();
            if (result is null)
                return ("Unknown", null);
            if (result.MoreRecords || result.Entities.Count > 1)
                return ("Ambiguous", null);
            if (result.Entities.Count == 0)
                return ("Absent", null);

            var row = result.Entities[0];
            return row is not null && row.Id != Guid.Empty && row.LogicalName == query.EntityName
                ? ("Verified", row)
                : ("InvalidIdentity", null);
        }
        catch (FaultException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ("SdkFault", null);
        }
        catch (Exception failure) when (failure is CommunicationException or TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ("TransportFailure", null);
        }
    }

    /// <summary>解碼只供雜湊，限制單次緩衝並在返回或例外時清除位元組。</summary>
    private static string? HashContent(string? content)
    {
        if (content is not { Length: > 0 and <= ((MaxAssemblyBytes + 2) / 3) * 4 })
            return null;

        byte[] bytes;
        try { bytes = Convert.FromBase64String(content); }
        catch (FormatException) { return null; }

        try
        {
            return bytes.Length is > 0 and <= MaxAssemblyBytes
                ? Convert.ToHexString(SHA256.HashData(bytes))
                : null;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
