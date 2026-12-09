/*
檔案整體說明
目的與定位：G2-1 離線經文種子套用器，將版控的 verses-cuv.json 資料寫入已核對的 GoodShepherd2 測試組織 new_verse。
主要功能與流程：先驗證固定測試組織身分，再以 1 MiB 上限讀取完整 JSON，要求恰好 500 節 CUVt 經文且 new_code 唯一。匯入前以唯一代碼查詢既有列，完全相同的列視為已套用，不同內容即停止；只建立缺少列，最後重新讀取全部代碼並逐欄核對。
信任邊界與生命週期：呼叫端必須提供其唯一擁有且已連到固定測試組織的 IOrganizationService，並持續負責連線租約與 Dispose。本檔額外以 WhoAmI 固定組織 GUID 拒絕其他環境。傳入 Stream 由呼叫端擁有，本方法不保存、不關閉；最多暫存 1 MiB 輸入及 500 筆候選。SDK 呼叫為同步且次數固定有界，部分建立後失敗可安全重跑，唯一鍵避免重複列，讀回不符則失敗返回。
驗證：專用合成 SDK 測試覆蓋完整匯入、重跑、既有內容衝突、目標組織拒絕及寫後讀回；測試不連線 D365、LINE 或正式環境。
*/
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace SpeechMessageProducts.GoodShepherd2.Web.Daily.Seed;

/// <summary>以固定測試組織、穩定經文代碼及逐列讀回驗證匯入候選資料。</summary>
internal static class VerseSeedImporter
{
    /// <summary>goodshepherd20 測試組織的伺服器組織識別，不接受呼叫端覆寫。</summary>
    internal static readonly Guid TestOrganizationId = new("ec4d281b-bbe7-f111-8cce-00155d007916");

    /// <summary>每次輸入最多 1 MiB，與目前 500 筆固定來源相容並限制暫存記憶體。</summary>
    private const int MaximumSeedBytes = 1_048_576;

    /// <summary>固定來源筆數可防止截斷、空檔或非預期擴張被當成完整部署。</summary>
    private const int ExpectedVerseCount = 500;

    /// <summary>建立及讀回所需欄位；不取得或保留其他組織資料。</summary>
    private static readonly string[] Columns =
    [
        "new_code", "new_name", "new_text", "new_translation", "new_isactive", "statecode"
    ];

    /// <summary>
    /// 將呼叫端提供的固定來源資料冪等套用至已驗證測試組織。
    /// 同代碼既有內容必須完全相同；不更新或覆蓋既有列。Create 發生部分成功時可重跑，
    /// 重跑會承認相同列並繼續建立缺漏列，最後仍須全部讀回相符才返回成功。
    /// </summary>
    /// <param name="service">呼叫端借用的 SDK 服務，必須連至 goodshepherd20。</param>
    /// <param name="seedStream">呼叫端持有的 UTF-8 JSON 串流，本方法不關閉串流。</param>
    /// <returns>新建列數及原已存在且相符的列數。</returns>
    /// <exception cref="InvalidDataException">目標組織、輸入形狀或現有資料不符合固定契約。</exception>
    /// <exception cref="OrganizationServiceFault">SDK 讀寫或唯一鍵衝突失敗；可在確認服務狀態後重跑。</exception>
    internal static VerseSeedImportResult Import(IOrganizationService service, Stream seedStream)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(seedStream);
        if (!seedStream.CanRead)
            throw new InvalidDataException("經文種子來源不可讀取。");

        RequireTestOrganization(service);
        var candidates = ReadAndValidate(seedStream);
        var existing = ReadByCodes(service, candidates);
        ValidateExisting(candidates, existing);

        var createdCount = 0;
        foreach (var candidate in candidates)
        {
            if (existing.ContainsKey(candidate.Code))
                continue;

            service.Create(ToEntity(candidate));
            createdCount++;
        }

        var readback = ReadByCodes(service, candidates);
        ValidateCompleteReadback(candidates, readback);
        return new VerseSeedImportResult(createdCount, candidates.Count - createdCount);
    }

    /// <summary>使用 SDK 回報的伺服器組織 GUID 固定拒絕非測試環境。</summary>
    private static void RequireTestOrganization(IOrganizationService service)
    {
        var response = service.Execute(new WhoAmIRequest());
        if (response is not WhoAmIResponse { OrganizationId: var organizationId } || organizationId != TestOrganizationId)
            throw new InvalidDataException("經文種子只允許寫入已核對的 GoodShepherd2 測試組織。");
    }

    /// <summary>一次有界讀取完整來源並拒絕無效 JSON、缺欄、超長欄位及重複正式代碼。</summary>
    private static List<VerseSeedRow> ReadAndValidate(Stream seedStream)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = seedStream.Read(chunk, 0, chunk.Length);
            if (read == 0)
                break;
            if (buffer.Length + read > MaximumSeedBytes)
                throw new InvalidDataException("經文種子超過 1 MiB 上限。");
            buffer.Write(chunk, 0, read);
        }

        List<VerseSeedRow>? rows;
        try
        {
            rows = JsonSerializer.Deserialize<List<VerseSeedRow>>(buffer.ToArray());
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("經文種子 JSON 無法解析。", exception);
        }

        if (rows is not { Count: ExpectedVerseCount })
            throw new InvalidDataException("經文種子必須恰好包含 500 筆。");

        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row is null || string.IsNullOrWhiteSpace(row.Code) || row.Code.Length > 20 ||
                string.IsNullOrWhiteSpace(row.Reference) || row.Reference.Length > 100 ||
                string.IsNullOrWhiteSpace(row.Text) || row.Text.Length > 1000 ||
                !string.Equals(row.Translation, "CUVt", StringComparison.Ordinal) ||
                !codes.Add(row.Code))
                throw new InvalidDataException("經文種子欄位缺漏、超長、譯本不符或代碼重複。");
        }

        return rows;
    }

    /// <summary>依經文正式唯一代碼一次查詢候選集合，TopCount 多留一筆以偵測重複資料。</summary>
    private static Dictionary<string, Entity> ReadByCodes(IOrganizationService service, IReadOnlyList<VerseSeedRow> candidates)
    {
        var query = new QueryExpression("new_verse")
        {
            ColumnSet = new ColumnSet(Columns),
            TopCount = ExpectedVerseCount + 1
        };
        query.Criteria.AddCondition("new_code", ConditionOperator.In, candidates.Select(row => row.Code).Cast<object>().ToArray());
        var result = service.RetrieveMultiple(query);
        if (result.Entities.Count > ExpectedVerseCount)
            throw new InvalidDataException("經文代碼查詢回傳超過固定候選上限。");

        var rows = new Dictionary<string, Entity>(StringComparer.Ordinal);
        foreach (var entity in result.Entities)
        {
            var code = entity.GetAttributeValue<string>("new_code");
            if (entity.LogicalName != "new_verse" || string.IsNullOrWhiteSpace(code) || !rows.TryAdd(code, entity))
                throw new InvalidDataException("經文資料存在缺少或重複的正式代碼。");
        }
        return rows;
    }

    /// <summary>已存在的相同代碼只接受完整相符列，絕不以種子值覆蓋既有內容。</summary>
    private static void ValidateExisting(IReadOnlyList<VerseSeedRow> candidates, Dictionary<string, Entity> existing)
    {
        foreach (var candidate in candidates)
        {
            if (existing.TryGetValue(candidate.Code, out var entity) && !Matches(candidate, entity))
                throw new InvalidDataException("既有經文與固定種子內容不同，停止匯入以保留原資料。");
        }
    }

    /// <summary>最終讀回必須是恰好 500 個代碼且每欄逐值一致。</summary>
    private static void ValidateCompleteReadback(IReadOnlyList<VerseSeedRow> candidates, Dictionary<string, Entity> readback)
    {
        if (readback.Count != candidates.Count || candidates.Any(candidate =>
                !readback.TryGetValue(candidate.Code, out var entity) || !Matches(candidate, entity)))
            throw new InvalidDataException("經文種子寫入後讀回不完整或內容不符。");
    }

    /// <summary>由封閉 DTO 建立新 Entity，並明確設定為啟用；不帶入使用者或租戶狀態。</summary>
    private static Entity ToEntity(VerseSeedRow row) => new("new_verse")
    {
        ["new_code"] = row.Code,
        ["new_name"] = row.Reference,
        ["new_text"] = row.Text,
        ["new_translation"] = row.Translation,
        ["new_isactive"] = new OptionSetValue(100000001)
    };

    /// <summary>比對唯一鍵、所有種子欄位與平台列啟用狀態。</summary>
    private static bool Matches(VerseSeedRow row, Entity entity) =>
        entity.LogicalName == "new_verse" &&
        string.Equals(entity.GetAttributeValue<string>("new_code"), row.Code, StringComparison.Ordinal) &&
        string.Equals(entity.GetAttributeValue<string>("new_name"), row.Reference, StringComparison.Ordinal) &&
        string.Equals(entity.GetAttributeValue<string>("new_text"), row.Text, StringComparison.Ordinal) &&
        string.Equals(entity.GetAttributeValue<string>("new_translation"), row.Translation, StringComparison.Ordinal) &&
        entity.GetAttributeValue<OptionSetValue>("new_isactive")?.Value == 100000001 &&
        entity.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0;

    /// <summary>固定 JSON 欄位到平台 new_verse 欄位的不可變投影。</summary>
    private sealed class VerseSeedRow
    {
        /// <summary>平台唯一鍵 new_code。</summary>
        [JsonPropertyName("code")]
        public string Code { get; init; } = string.Empty;
        /// <summary>正式出處欄位 new_name。</summary>
        [JsonPropertyName("reference")]
        public string Reference { get; init; } = string.Empty;
        /// <summary>經文正文欄位 new_text。</summary>
        [JsonPropertyName("text")]
        public string Text { get; init; } = string.Empty;
        /// <summary>固定為 CUVt 的譯本代碼。</summary>
        [JsonPropertyName("translation")]
        public string Translation { get; init; } = string.Empty;
    }
}

/// <summary>一次經文種子匯入結果的純值摘要，不含 SDK 物件或經文正文。</summary>
internal sealed record VerseSeedImportResult(int CreatedCount, int AlreadyPresentCount);
