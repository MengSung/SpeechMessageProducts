/*
檔案整體說明
目的與定位：供 goodshepherd20 第 11、12 與 13 階段，比較建立新表時的原生結構增量。
主要功能與流程：使用正式表回應及同輪讀回的物件型別碼，逐一核對七個多型查閱、八個物件型別
欄位和兩種擁有權的訊息註冊。比對前只從副本移除這些具名增量，其餘結構供外層完整比對。
參照來自 phase 10 寫前及寫後原件，組織擁有的註冊與原名額表一致，使用者擁有的註冊與原簽核表一致。
第 13 階段首批中斷時另以兩張已送外殼與其兩個 Core 方案根做完整來源比對，不降低三表結案門檻。
使用邊界與維護：呼叫端使用本輪合法計畫、同一組織鎖及正式回應，並分別處理完整 SDK 純值與 UI。
本檔不呼叫 SDK、不持有連線或寫入，純值索引只存活於本次同步比對，沒有跨回合快取。
正式識別、所有預期增量或同屬組織的任一條件失敗即停止，取消不交付部分結果。
*/
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpeechMessage.Dynamics.Deployment.Schema;

/// <summary>僅為已證明的平台原生增量做可逆比較，保留其餘觀測值供外層判定。</summary>
internal static class G4PlatformNativeAdditions
{
    private static readonly Guid OrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");
    private static readonly HashSet<(string Table, string Field)> Lookups =
    [
        ("asyncoperation", "regardingobjectid"), ("bulkdeletefailure", "regardingobjectid"),
        ("mailboxtrackingfolder", "regardingobjectid"), ("principalobjectattributeaccess", "objectid"),
        ("processsession", "regardingobjectid"), ("syncerror", "regardingobjectid"), ("userentityinstancedata", "objectid")
    ];
    private static readonly HashSet<(string Table, string Field)> Choices =
    [
        ("duplicaterule", "baseentitytypecode"), ("duplicaterule", "matchingentitytypecode"), ("importmap", "targetentity"),
        ("msdyn_callablecontext", "msdyn_EntityOTC"), ("msdyn_playbookactivity", "msdyn_activityType"),
        ("similarityrule", "baseentitytypecode"), ("similarityrule", "matchingentitytypecode"), ("sla", "objecttypecode")
    ];

    /// <summary>由外層將 CreateEntity 正式 ID 與同輪完整資料的 ObjectTypeCode 綁到同一個新表。</summary>
    internal sealed record CreatedTable(string LogicalName, Guid EntityId, int ObjectTypeCode);

    /// <summary>
    /// 按對應的寫前原欄、正式新表與註冊範本驗證，只移除已證明的原生查閱、選項和註冊增量。
    /// 回傳同一次觀測的實體、元件與既有註冊；呼叫端須另外精確比對保留下來的既有結構。
    /// </summary>
    internal static SchemaSnapshot Normalize(SchemaSnapshot before, SchemaSnapshot observed,
        IReadOnlyCollection<CreatedTable> createdTables, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (createdTables.Count is < 1 or > 7)
            throw Invalid();
        return NormalizeCore(before, observed, createdTables, G4ProductPhase.IsPlatformTable, PlatformOwnership, ct);
    }

    /// <summary>第 11 階段必須從尚無本階段資料表的基準比對正式二十二表收據。場地時格鎖採組織擁有。</summary>
    internal static SchemaSnapshot NormalizePhase11(SchemaSnapshot before, SchemaSnapshot observed,
        IReadOnlyCollection<CreatedTable> createdTables, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (createdTables.Count != 22)
            throw Invalid();
        return NormalizeCore(before, observed, createdTables, G3ProductPhase.IsNewTable, Phase11Ownership, ct);
    }

    /// <summary>
    /// 第 13 階段只接受同輪三張正式問卷表及完整原生增量。問卷及具名舉手屬使用者擁有，
    /// 匿名答案屬組織擁有，分別沿用既有兩種訊息註冊比對。缺收據或取消時不回傳部分投影。
    /// </summary>
    internal static SchemaSnapshot NormalizePhase13(SchemaSnapshot before, SchemaSnapshot observed,
        IReadOnlyCollection<CreatedTable> createdTables, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (createdTables.Count != 3)
            throw Invalid();
        return NormalizeCore(before, observed, createdTables,
            name => name is G5ProductPhase.Survey or G5ProductPhase.Answer or G5ProductPhase.Handraise,
            name => name == G5ProductPhase.Answer ? "OrganizationOwned" : "UserOwned", ct);
    }

    /// <summary>
    /// 對帳第 13 階段中斷留下的兩表外殼。依原生查閱、型別選項及註冊簽章還原原基準，
    /// 只略過兩張驗證身分的新表與各自唯一的 Core 根。既有行仍以完整 fingerprint 精確比對。
    /// </summary>
    internal static void RequirePhase13ResidueUnchanged(SchemaSnapshot before, SchemaSnapshot observed,
        IReadOnlyCollection<CreatedTable> createdTables, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (createdTables.Count != 2 || !createdTables.Select(table => table.LogicalName).ToHashSet(StringComparer.Ordinal)
                .SetEquals([G5ProductPhase.Survey, G5ProductPhase.Answer]))
            throw Invalid();

        var normalized = NormalizeCore(before, observed, createdTables, G5ProductPhase.IsSurveyTable,
            name => name == G5ProductPhase.Answer ? "OrganizationOwned" : "UserOwned", ct);
        var priorIds = before.Components.Select(component => component.Id).ToHashSet();
        var remainingRoots = createdTables.Select(table => table.EntityId).ToHashSet();
        var retained = new List<SchemaComponentState>(before.Components.Count);
        foreach (var component in normalized.Components)
        {
            ct.ThrowIfCancellationRequested();
            if (priorIds.Contains(component.Id))
                retained.Add(component);
            else if (component.Id == Guid.Empty || component.Type != 1 || component.RootId is not null ||
                component.RootBehavior != 0 || !remainingRoots.Remove(component.ObjectId))
                throw Invalid();
        }
        var originalShape = normalized with
        {
            Entities = normalized.Entities.Where(entity => !G5ProductPhase.IsSurveyTable(entity.LogicalName)).ToArray(),
            Components = retained,
        };
        if (remainingRoots.Count != 0 || SchemaFiles.HashValue(before) != SchemaFiles.HashValue(originalShape))
            throw Invalid();
    }

    /// <summary>以固定階段範圍驗證同輪正式表與原生增量，將其他差異留給外層驗收。</summary>
    private static SchemaSnapshot NormalizeCore(SchemaSnapshot before, SchemaSnapshot observed,
        IReadOnlyCollection<CreatedTable> createdTables, Func<string, bool> isStageTable, Func<string, string> ownership,
        CancellationToken ct)
    {
        RequireScope(before);
        RequireScope(observed);

        var names = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<Guid>();
        var codes = new HashSet<int>();
        var priorTables = before.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var currentTables = observed.Entities.ToDictionary(entity => entity.LogicalName, StringComparer.Ordinal);
        var priorIds = priorTables.Values.Select(entity => entity.Id).ToHashSet();
        foreach (var receipt in createdTables)
        {
            ct.ThrowIfCancellationRequested();
            if (!isStageTable(receipt.LogicalName) ||
                receipt.EntityId == Guid.Empty || receipt.ObjectTypeCode < 10_000 ||
                !names.Add(receipt.LogicalName) || !ids.Add(receipt.EntityId) || !codes.Add(receipt.ObjectTypeCode) ||
                priorIds.Contains(receipt.EntityId) || !currentTables.TryGetValue(receipt.LogicalName, out var newTable) ||
                newTable.Id != receipt.EntityId || newTable.Ownership != ownership(receipt.LogicalName))
                throw Invalid();
        }
        if (priorTables.Keys.Any(isStageTable) ||
            !names.SetEquals(currentTables.Keys.Where(isStageTable)))
            throw Invalid();

        var entities = ReverseFields(observed, priorTables, names, codes, ct);
        var (filters, steps) = ReverseRegistrations(before, observed, priorTables, names.Select(name => (name, ownership(name))), ct);
        ct.ThrowIfCancellationRequested();
        return observed with { Entities = entities, Filters = filters, Steps = steps };
    }

    /// <summary>先驗整批正式識別及來源上限，避免重複鍵或超過既有讀回預算進入差異比對。</summary>
    private static void RequireScope(SchemaSnapshot snapshot)
    {
        if (snapshot.Organization != "goodshepherd20" || snapshot.OrganizationId != OrganizationId ||
            snapshot.LanguageCode != 1028 || snapshot.Entities.Count is < 1 or > 4096 ||
            snapshot.Entities.Select(entity => entity.LogicalName).Distinct(StringComparer.Ordinal).Count() != snapshot.Entities.Count ||
            !UniqueIds(snapshot.Entities.Select(entity => entity.Id)) ||
            snapshot.Filters.Count > 50_000 || !UniqueIds(snapshot.Filters.Select(filter => filter.Id)) ||
            snapshot.Steps.Count > 50_000 || !UniqueIds(snapshot.Steps.Select(step => step.Id)))
            throw Invalid();
    }

    /// <summary>用正式原欄 ID 核對 7／8 組有序原集合加上本輪全部新成員，保留同一原欄的其他觀測值。</summary>
    private static ReadOnlyCollection<SchemaEntityState> ReverseFields(SchemaSnapshot observed,
        Dictionary<string, SchemaEntityState> priorTables, HashSet<string> names, HashSet<int> codes, CancellationToken ct)
    {
        var affectedTables = Lookups.Concat(Choices).Select(field => field.Table).ToHashSet(StringComparer.Ordinal);
        var entities = observed.Entities.ToArray();
        var seenLookups = new HashSet<(string Table, string Field)>();
        var seenChoices = new HashSet<(string Table, string Field)>();
        for (var index = 0; index < entities.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var entity = entities[index];
            if (!affectedTables.Contains(entity.LogicalName))
                continue;
            if (!priorTables.TryGetValue(entity.LogicalName, out var previous) || previous.Id != entity.Id ||
                entity.Fields.Count > 2048 || previous.Fields.Count > 2048)
                throw Invalid();

            var fields = entity.Fields.ToArray();
            for (var fieldIndex = 0; fieldIndex < fields.Length; fieldIndex++)
            {
                ct.ThrowIfCancellationRequested();
                var field = fields[fieldIndex];
                var scope = (entity.LogicalName, field.LogicalName);
                var isLookup = Lookups.Contains(scope);
                if (!isLookup && !Choices.Contains(scope))
                    continue;

                var original = previous.Fields.Where(row => row.LogicalName == field.LogicalName).Take(2).ToArray();
                if (original is not [var prior] || prior.Id == Guid.Empty || prior.Id != field.Id || prior.Type != field.Type)
                    throw Invalid();
                if (isLookup)
                {
                    if (!seenLookups.Add(scope) || field.Type != "lookup" || prior.Targets.Any(names.Contains) ||
                        field.Targets.Count > 4096 || field.Targets.Count != prior.Targets.Count + names.Count ||
                        !names.All(name => field.Targets.Count(target => target == name) == 1) ||
                        !field.Targets.Where(target => !names.Contains(target)).SequenceEqual(prior.Targets, StringComparer.Ordinal))
                        throw Invalid();
                    fields[fieldIndex] = field with { Targets = prior.Targets };
                }
                else
                {
                    if (!seenChoices.Add(scope) || field.Type != "choice" || prior.Options.Any(codes.Contains) ||
                        field.Options.Count > 4096 || field.Options.Count != prior.Options.Count + codes.Count ||
                        !codes.All(code => field.Options.Count(option => option == code) == 1) ||
                        !field.Options.Where(option => !codes.Contains(option)).SequenceEqual(prior.Options))
                        throw Invalid();
                    fields[fieldIndex] = field with { Options = prior.Options };
                }
            }
            entities[index] = entity with { Fields = Array.AsReadOnly(fields) };
        }
        if (!seenLookups.SetEquals(Lookups) || !seenChoices.SetEquals(Choices))
            throw Invalid();
        return Array.AsReadOnly(entities);
    }

    /// <summary>
    /// 以既有原生同類表註冊驗證新表完整訊息結構。每筆已移除的正式篩選器與步驟皆須
    /// 是本輪新身分，同一訊息內保留處理器、階段、模式、次序、啟用狀態和篩選屬性的全部重數。
    /// </summary>
    private static (ReadOnlyCollection<SchemaFilterState> Filters, ReadOnlyCollection<SchemaStepState> Steps) ReverseRegistrations(
        SchemaSnapshot before, SchemaSnapshot observed, Dictionary<string, SchemaEntityState> priorTables,
        IEnumerable<(string Name, string Ownership)> created, CancellationToken ct)
    {
        var priorFilters = before.Filters.ToLookup(filter => filter.Primary, StringComparer.Ordinal);
        var currentFilters = observed.Filters.ToLookup(filter => filter.Primary, StringComparer.Ordinal);
        var priorSteps = before.Steps.ToLookup(step => step.FilterId);
        var currentSteps = observed.Steps.ToLookup(step => step.FilterId);
        var priorFilterIds = before.Filters.Select(filter => filter.Id).ToHashSet();
        var priorStepIds = before.Steps.Select(step => step.Id).ToHashSet();
        var removedFilters = new HashSet<Guid>();
        var removedSteps = new HashSet<Guid>();
        var signatures = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (name, owner) in created)
        {
            ct.ThrowIfCancellationRequested();
            var userOwned = owner == "UserOwned";
            var peer = userOwned ? "new_approval" : "new_channelslot";
            var filterCount = userOwned ? 16 : 10;
            var stepCount = userOwned ? 21 : 15;
            if (priorFilters.Contains(name) || !priorTables.TryGetValue(peer, out var peerTable) ||
                peerTable.Ownership != owner)
                throw Invalid();
            if (!signatures.TryGetValue(peer, out var signature))
            {
                signature = Signature(priorFilters[peer], priorSteps, filterCount, stepCount, ct);
                signatures.Add(peer, signature);
            }
            var filters = currentFilters[name].ToArray();
            if (Signature(filters, currentSteps, filterCount, stepCount, ct) != signature)
                throw Invalid();
            foreach (var filter in filters)
            {
                if (priorFilterIds.Contains(filter.Id) || priorSteps.Contains(filter.Id) || !removedFilters.Add(filter.Id))
                    throw Invalid();
                foreach (var step in currentSteps[filter.Id])
                {
                    if (priorStepIds.Contains(step.Id) || !removedSteps.Add(step.Id))
                        throw Invalid();
                }
            }
        }

        return (Array.AsReadOnly(observed.Filters.Where(filter => !removedFilters.Contains(filter.Id)).ToArray()),
            Array.AsReadOnly(observed.Steps.Where(step => !removedSteps.Contains(step.Id)).ToArray()));
    }

    /// <summary>以正式訊息配對同類註冊，核對固定筆數及每筆步驟的訊息連結，排除僅筆數相同的異動。</summary>
    private static string Signature(IEnumerable<SchemaFilterState> filters, ILookup<Guid, SchemaStepState> steps,
        int filterCount, int stepCount, CancellationToken ct)
    {
        var byMessage = filters.OrderBy(filter => filter.MessageId).ToArray();
        if (byMessage.Length != filterCount || !UniqueIds(byMessage.Select(filter => filter.MessageId)) ||
            byMessage.Any(filter => filter.Secondary != "none"))
            throw Invalid();
        var signatures = new Dictionary<Guid, string[]>(filterCount);
        var total = 0;
        foreach (var filter in byMessage)
        {
            ct.ThrowIfCancellationRequested();
            var group = steps[filter.Id].ToArray();
            total += group.Length;
            if (total > stepCount || group.Any(step => step.MessageId != filter.MessageId || step.HandlerId == Guid.Empty))
                throw Invalid();
            signatures.Add(filter.MessageId, group.Select(step => SchemaFiles.HashValue(new
            {
                step.HandlerId, step.Stage, step.Mode, step.Rank, step.State, step.FilteringAttributes
            })).Order(StringComparer.Ordinal).ToArray());
        }
        if (total != stepCount)
            throw Invalid();
        return SchemaFiles.HashValue(signatures);
    }

    /// <summary>兩張固定平台表使用使用者擁有，其他核定平台表使用組織擁有。</summary>
    private static string PlatformOwnership(string logicalName) =>
        logicalName is "new_billingcontact" or "new_quotamonth" ? "UserOwned" : "OrganizationOwned";

    /// <summary>第 11 階段僅場地時格鎖採組織擁有，其餘二十一表採使用者擁有。</summary>
    private static string Phase11Ownership(string logicalName) =>
        logicalName == "new_venueslotlock" ? "OrganizationOwned" : "UserOwned";

    /// <summary>正式識別不可為空或重複，避免把衝突資料從比較結果消去。</summary>
    private static bool UniqueIds(IEnumerable<Guid> values)
    {
        var seen = new HashSet<Guid>();
        return values.All(value => value != Guid.Empty && seen.Add(value));
    }

    /// <summary>只回固定故障訊息，完整組織中繼資料由外層依權限保存。</summary>
    private static InvalidDataException Invalid() => new("Native table deltas do not match the approved created tables.");
}
