/*
 * 檔案整體說明
 *
 * 目的與定位：驗證 F12 父動作回滾取證端，只有獨立讀者在核定範圍內完整讀完四表才可產生快照。
 * 主要功能與流程：每案以記憶體 SDK 替身供應 WhoAmI、有效權限、已發布欄位與原案關聯列。
 * 先核對有界查詢及版本指紋，再逐一注入身分替換、權限不足、缺頁、衝突列、版本錯誤與取消。
 * 決定性斷言為錯誤類別及停止時的讀取次數，避免把部分可見或缺漏結果視為已完成的回滾證據。
 * 使用邊界與維護：僅驗離線取證契約，無實際 D365 連線、註冊或交易。每案獨占四列與合成權限，
 * 無跨案狀態或背景工作；取消來源只借給同步替身觸發，測試方法離開時以 using 釋放。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Readback = SpeechMessage.Dynamics.Deployment.Schema.F12ParentRollbackReadback;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>從部署端的同步取證入口驗證讀者隔離、完整性與提交版本，所有故障均在單案替身內注入。</summary>
public sealed class F12ParentRollbackCaptureTests
{
    private const string Application = "new_tenantapplication";
    private const string Grant = "new_f12roundgrant";
    private const string Reservation = "new_f12reservation";
    private const string Account = "account";

    /// <summary>相同提交版本在不同租約下應有相同摘要；保留與帳戶尚未建立時也必須完成四次查詢。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CapturesCompleteScopedSnapshot(bool hasReservation)
    {
        var service = new Reader();
        if (!hasReservation)
        {
            service.Rows.Remove(Reservation);
            service.Rows.Remove(Account);
        }

        var first = service.Capture();
        var second = service.Capture();

        Assert.True(first.Complete);
        Assert.Equal(service.Round.OrganizationId, first.OrganizationId);
        Assert.Equal(service.Round.RoundId, first.RoundId);
        Assert.Equal(service.Scope, first.Scope);
        Assert.Equal(new SchemaEngineTests.Clock().GetUtcNow(), first.ObservedUtc);
        Assert.NotEqual(Guid.Empty, first.LeaseId);
        Assert.NotEqual(first.LeaseId, second.LeaseId);
        Assert.Matches("^[A-F0-9]{64}$", first.ResourceSha256);
        Assert.Equal(first.ResourceSha256, second.ResourceSha256);
        Assert.Equal(8, service.DataReads);
        Assert.Equal(0, service.Writes);
    }

    /// <summary>保留先配給帳戶識別，實際建戶前仍應能取證。若交易留下帳戶，摘要必須辨認出差異。</summary>
    [Fact]
    public void DistinguishesPreallocatedAccountIdFromCommittedAccount()
    {
        var service = new Reader();
        var account = service.Rows[Account];
        service.Rows.Remove(Account);

        var reserved = service.Capture();
        service.Rows.Add(Account, account);
        var created = service.Capture();

        Assert.True(reserved.Complete);
        Assert.NotEqual(reserved.ResourceSha256, created.ResourceSha256);
        Assert.Equal(8, service.DataReads);
        Assert.Equal(0, service.Writes);
    }

    /// <summary>只改動一個已關聯資源的合法提交版本，原快照須維持原值且後續摘要必須可辨識漂移。</summary>
    [Theory]
    [InlineData(Grant)]
    [InlineData(Reservation)]
    [InlineData(Account)]
    public void IncludesEachDependentVersionInDigest(string table)
    {
        var service = new Reader();
        var first = service.Capture();
        service.Rows[table]["versionnumber"] = 18L;
        service.Rows[table].RowVersion = "18";

        Assert.NotEqual(first.ResourceSha256, service.Capture().ResourceSha256);
    }

    /// <summary>借用操作身分、替換原案或實際讀者不符時應在第一個權限查詢前停止，避免跨身分觀察。</summary>
    [Theory]
    [InlineData("executor", 0)]
    [InlineData("operator", 0)]
    [InlineData("other operation", 0)]
    [InlineData("other reader", 1)]
    [InlineData("other organization", 1)]
    public void RejectsUnapprovedReaderOrScope(string fault, int calls)
    {
        var service = new Reader { Fault = fault };

        var error = Assert.Throws<InvalidDataException>(() => service.Capture());

        Assert.Contains(calls == 0 ? "readback scope" : "readback identity", error.Message, StringComparison.Ordinal);
        Assert.Equal(calls, service.MessageCount);
        Assert.Equal(0, service.DataReads);
    }

    /// <summary>最後一表缺組織級權限或欄位不可見，也應在讀取第一筆原案之前拒絕整組查詢。</summary>
    [Theory]
    [InlineData("local only")]
    [InlineData("wrong privilege")]
    [InlineData("secured")]
    [InlineData("unreadable")]
    public void RequiresPublishedCoverageBeforeReadingAnyRows(string fault)
    {
        var service = new Reader { Fault = fault };

        var error = Assert.Throws<InvalidDataException>(() => service.Capture());

        Assert.Contains("published readback coverage", error.Message, StringComparison.Ordinal);
        Assert.Equal(6, service.MessageCount);
        Assert.Equal(0, service.DataReads);
    }

    /// <summary>模擬缺頁、重複正式主鍵、跨回合或權威版本漂移。依實際停止表驗證沒有後續查詢或重試。</summary>
    [Theory]
    [InlineData("more records", "bounded readback", 4)]
    [InlineData("duplicate", "bounded readback", 3)]
    [InlineData("missing version", "row version", 2)]
    [InlineData("conflicting version", "row version", 4)]
    [InlineData("zero version", "row version", 3)]
    [InlineData("changed application", "original application", 1)]
    [InlineData("other round", "original grant", 2)]
    [InlineData("other application", "reservation scope", 3)]
    [InlineData("orphan account", "account scope", 4)]
    [InlineData("other account", "account scope", 4)]
    public void RejectsIncompleteOrUnrelatedRows(string fault, string gate, int reads)
    {
        var service = new Reader { Fault = fault };
        switch (fault)
        {
            case "missing version":
                service.Rows[Grant].Attributes.Remove("versionnumber");
                break;
            case "conflicting version":
                service.Rows[Account].RowVersion = "18";
                break;
            case "zero version":
                service.Rows[Reservation]["versionnumber"] = 0L;
                service.Rows[Reservation].RowVersion = null;
                break;
            case "changed application":
                service.Rows[Application]["versionnumber"] = 18L;
                service.Rows[Application].RowVersion = "18";
                break;
            case "other round":
                service.Rows[Grant]["new_roundguid"] = Guid.NewGuid().ToString("D");
                break;
            case "other application":
                service.Rows[Reservation]["new_applicationguid"] = Guid.NewGuid().ToString("D");
                break;
            case "orphan account":
                service.Rows.Remove(Reservation);
                break;
            case "other account":
                service.Rows[Account].Id = Guid.NewGuid();
                break;
        }

        var error = Assert.Throws<InvalidDataException>(() => service.Capture());

        Assert.Contains(gate, error.Message, StringComparison.Ordinal);
        Assert.Equal(reads, service.DataReads);
    }

    /// <summary>在呼叫前、身分回應、資料讀取中途或最後一筆回應時取消，應保留原 token 並立即停止取證。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(10)]
    public void HonorsCancellationAcrossSdkBoundaries(int stopAfter)
    {
        using var cancellation = new CancellationTokenSource();
        var service = new Reader
        {
            AfterCall = count =>
            {
                if (count == stopAfter)
                    cancellation.Cancel();
            }
        };
        if (stopAfter == 0)
            cancellation.Cancel();

        var error = Assert.Throws<OperationCanceledException>(() => service.Capture(cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(stopAfter, service.MessageCount + service.DataReads);
    }

    /// <summary>單案唯讀 SDK，沿用既有拒寫替身。只持有本案身分與四張合成表，所有查詢均同步完成。</summary>
    private sealed class Reader : SchemaMetadataTests.MetadataService
    {
        private readonly Guid readerId = Guid.NewGuid();
        private readonly Guid accountId = Guid.NewGuid();
        private readonly Dictionary<string, Guid> readPrivileges = new()
        {
            [Application] = Guid.NewGuid(), [Grant] = Guid.NewGuid(),
            [Reservation] = Guid.NewGuid(), [Account] = Guid.NewGuid()
        };

        /// <summary>核定動詞與原案供同輪查詢比對，故障案只替換傳入值，不改核准來源。</summary>
        internal Readback.ActionScope Scope { get; } = new("new_F12CreateReservedAccount", Guid.NewGuid(),
            Guid.NewGuid(), "17", "g101", Guid.NewGuid());

        /// <summary>使用候選指定的組織及本案獨立操作人和執行人，避免取證者兼任交易身分。</summary>
        internal Readback.ApprovedRound Round { get; }

        /// <summary>四表各一列的合成提交狀態，測試可刪除未建立的列或改動單欄以模擬故障。</summary>
        internal Dictionary<string, Entity> Rows { get; }

        /// <summary>逐次觀察身分、權限及已發布結構的呼叫次數，檢查拒絕時機。</summary>
        internal int MessageCount { get; private set; }

        /// <summary>業務查詢單獨計數，確保未驗完四表的權限時沒有讀取資料。</summary>
        internal int DataReads { get; private set; }

        /// <summary>取消測試才借用同步回呼，該測試負責在取證結束後釋放取消來源。</summary>
        internal Action<int>? AfterCall { get; init; }

        /// <summary>建立能獨立核對的原案、核定列、保留與帳戶。GUID 統一採小寫 D 格式，補零版本依各表持久契約設定。</summary>
        internal Reader()
        {
            Round = new(Guid.NewGuid(), F12ParentActionDeployment.Candidate().OrganizationId, Guid.NewGuid(),
                Guid.NewGuid(), new string('A', 64), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [Scope]);
            Rows = new()
            {
                [Application] = new Entity(Application, Scope.ApplicationId),
                [Grant] = new Entity(Grant, Guid.NewGuid())
                {
                    ["new_applicationguid"] = Scope.ApplicationId.ToString("D"),
                    ["new_applicationversion"] = "0000000000000000017",
                    ["new_code"] = Scope.TenantCode,
                    ["new_roundguid"] = Round.RoundId.ToString("D"),
                    ["new_executorid"] = Round.ExecutorId.ToString("D"),
                    ["new_operatorid"] = Round.OperatorId.ToString("D"),
                    ["statecode"] = new OptionSetValue(0)
                },
                [Reservation] = new Entity(Reservation, Guid.NewGuid())
                {
                    ["new_applicationguid"] = Scope.ApplicationId.ToString("D"),
                    ["new_code"] = Scope.TenantCode,
                    ["new_roundguid"] = Round.RoundId.ToString("D"),
                    ["new_accountguid"] = accountId.ToString("D")
                },
                [Account] = new Entity(Account, accountId)
                {
                    ["new_applicationid"] = new EntityReference(Application, Scope.ApplicationId),
                    ["new_tenantcode"] = Scope.TenantCode,
                    ["new_f12protectedcode"] = Scope.TenantCode
                }
            };
            foreach (var row in Rows.Values)
            {
                row["versionnumber"] = 17L;
                row.RowVersion = "17";
            }
        }

        /// <summary>每次觀察指定新租約，只有身分或範圍故障才改動核准以外的輸入。</summary>
        internal Readback.Snapshot Capture(CancellationToken cancellation = default)
        {
            var reader = Fault switch
            {
                "executor" => Round.ExecutorId,
                "operator" => Round.OperatorId,
                _ => readerId
            };
            var scope = Fault == "other operation" ? Scope with { OperationId = Guid.NewGuid() } : Scope;
            return F12ParentRollbackCapture.Capture(this, Round, scope, reader, Guid.NewGuid(),
                new SchemaEngineTests.Clock(), cancellation);
        }

        /// <summary>只有身分、指定讀者權限及已發布欄位與權限查詢可通過，其他訊息立即使案例失敗。</summary>
        public override OrganizationResponse Execute(OrganizationRequest request)
        {
            MessageCount++;
            AfterCall?.Invoke(MessageCount + DataReads);
            if (request is WhoAmIRequest)
                return new WhoAmIResponse { Results =
                {
                    ["OrganizationId"] = Fault == "other organization" ? Guid.NewGuid() : Round.OrganizationId,
                    ["UserId"] = Fault == "other reader" ? Guid.NewGuid() : readerId
                } };
            if (request is RetrieveUserPrivilegesRequest user)
            {
                Assert.Equal(readerId, user.UserId);
                var privileges = readPrivileges.Select(pair => new RolePrivilege
                {
                    PrivilegeId = pair.Value,
                    Depth = pair.Key == Account && Fault == "local only" ? PrivilegeDepth.Local : PrivilegeDepth.Global
                }).ToArray();
                return new RetrieveUserPrivilegesResponse { Results = { ["RolePrivileges"] = privileges } };
            }
            var read = Assert.IsType<RetrieveEntityRequest>(request);
            Assert.False(read.RetrieveAsIfPublished);
            Assert.Equal(EntityFilters.Attributes | EntityFilters.Privileges, read.EntityFilters);
            return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = Published(read.LogicalName) } };
        }

        /// <summary>合成已發布的查詢欄與每表唯一 Read 權限。僅以 SDK 回應設定器填入唯讀欄位，不依資料列有無推斷結構。</summary>
        private EntityMetadata Published(string table)
        {
            string[] fields = table switch
            {
                Application => ["versionnumber"],
                Grant => ["versionnumber", "new_applicationguid", "new_applicationversion", "new_code",
                    "new_roundguid", "new_executorid", "new_operatorid", "statecode"],
                Reservation => ["versionnumber", "new_applicationguid", "new_code", "new_roundguid", "new_accountguid"],
                Account => ["versionnumber", "new_applicationid", "new_tenantcode", "new_f12protectedcode"],
                _ => throw new InvalidOperationException()
            };
            var metadata = new EntityMetadata { LogicalName = table };
            var attributes = fields.Select(name =>
            {
                var protectedField = name == "new_f12protectedcode";
                var attribute = new AttributeMetadata { LogicalName = name, IsSecured = protectedField && Fault == "secured" };
                SetResponse(attribute, nameof(AttributeMetadata.IsValidForRead), !protectedField || Fault != "unreadable");
                return attribute;
            }).ToArray();
            var read = (SecurityPrivilegeMetadata)Activator.CreateInstance(typeof(SecurityPrivilegeMetadata), nonPublic: true)!;
            SetResponse(read, nameof(SecurityPrivilegeMetadata.PrivilegeType), PrivilegeType.Read);
            SetResponse(read, nameof(SecurityPrivilegeMetadata.PrivilegeId),
                table == Account && Fault == "wrong privilege" ? Guid.NewGuid() : readPrivileges[table]);
            SetResponse(metadata, nameof(EntityMetadata.Privileges), new[] { read });
            SetResponse(metadata, nameof(EntityMetadata.Attributes), attributes);
            return metadata;
        }

        /// <summary>核對四次查詢皆有列數及欄位上限，保留與帳戶以聯集找出關聯衝突，缺頁與重複列只注入一次。</summary>
        public override EntityCollection RetrieveMultiple(QueryBase query)
        {
            var read = Assert.IsType<QueryExpression>(query);
            Assert.Equal(2, read.TopCount);
            Assert.False(read.ColumnSet.AllColumns);
            Assert.Contains("versionnumber", read.ColumnSet.Columns);
            Assert.Empty(read.LinkEntities);
            Assert.Equal(read.EntityName is Reservation or Account ? LogicalOperator.Or : LogicalOperator.And,
                read.Criteria.FilterOperator);
            var conditions = read.Criteria.Conditions.ToDictionary(condition => condition.AttributeName, condition =>
            {
                Assert.Equal(ConditionOperator.Equal, condition.Operator);
                return Assert.Single(condition.Values);
            });
            switch (read.EntityName)
            {
                case Application:
                    Assert.Equal(Scope.ApplicationId, conditions["new_tenantapplicationid"]);
                    break;
                case Grant:
                    Assert.Equal(Scope.ApplicationId.ToString("D"), conditions["new_applicationguid"]);
                    break;
                case Reservation:
                    Assert.Equal(Scope.ApplicationId.ToString("D"), conditions["new_applicationguid"]);
                    Assert.Equal(Scope.TenantCode, conditions["new_code"]);
                    break;
                case Account:
                    Assert.Equal(Scope.ApplicationId, conditions["new_applicationid"]);
                    Assert.Equal(Scope.TenantCode, conditions["new_tenantcode"]);
                    Assert.Equal(Scope.TenantCode, conditions["new_f12protectedcode"]);
                    if (Rows.ContainsKey(Reservation))
                        Assert.Equal(accountId, conditions["accountid"]);
                    break;
                default:
                    throw new InvalidOperationException();
            }
            DataReads++;
            AfterCall?.Invoke(MessageCount + DataReads);
            var response = new EntityCollection { MoreRecords = read.EntityName == Account && Fault == "more records" };
            if (Rows.TryGetValue(read.EntityName, out var row))
            {
                response.Entities.Add(row);
                if (read.EntityName == Reservation && Fault == "duplicate")
                    response.Entities.Add(row);
            }
            return response;
        }
    }
}
