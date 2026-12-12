# 檔案整體說明
# 目的與定位：唯讀比對 G5-1 L2 壓力回合的資源取樣與 F12／業務資料逐筆清理收據。
# 主要功能與流程：固定 goodshepherd20 複本與 g050–g069。將首寫前、峰值、清理後樣本
# 繫結同回合、部署、程序與唯一測試 Channel，逐欄核對資源是否回到基線。獨立交易清冊
# 綁定教會正式主鍵、slot 與本輪業務主鍵，再對照清理前後兩份讀回。拒絕聚合後相抵、
# 重複主鍵或跨教會替換；結果附輸入 SHA-256，差異不輸出原主鍵。記憶體僅保留三個
# 取樣值，長時穩態需獨立量測。
# 使用邊界與維護：只讀操作員保存的受限 JSON，每檔最多 64 KiB，串流讀完立即關閉。
# 本工具不取得遠端權限、不接 D365／LINE、不建立背景工作或執行清理。各欄的真實來源
# 由同輪執行器保存；本機核對只證明資料結構及一致性，不替代 F12 或產品 LiveGS2 回執。

import argparse
import json
from pathlib import Path
import re
import sys

from compare_m2_baseline import (
    CHANNEL, CLEANUP_ENTITIES, HOST, ORG_ID, counts, evidence_time, formal_id, read_receipt, worker_identity,
)


TENANT_CODES = {f"g{number:03d}" for number in range(50, 70)}
COMMON = {"organization", "organizationId", "runId", "deploymentSha", "channelId", "capturedAt"}
HOST_COUNTERS = HOST | {"activeTimers", "processHandles", "pushBatchPending"}
TENANT_COUNTERS = {"availableCourseSeats", "retainedJobs", "reservedSlots"}
ENTITY_ALLOWLIST = CLEANUP_ENTITIES | {
    "new_present_record", "new_disciple_lessons", "new_gs2courseauthority", "new_gs2courseenrollment",
    "new_registration_form", "new_stor_lessons", "new_fee",
}
REQUIRED_ENTITIES = {"account", "new_slotrequest"}


def header(document, fields):
    """核對固定複本與同輪識別。呼叫端另驗各份收據的時序及結構。"""
    if not isinstance(document, dict) or set(document) != COMMON | fields:
        raise ValueError("L2 收據欄位不符。")
    if document["organization"] != "goodshepherd20" or document["organizationId"] != ORG_ID:
        raise ValueError("L2 組織不符。")
    commit = document["deploymentSha"]
    if not isinstance(commit, str) or not re.fullmatch(r"[a-f0-9]{40}", commit) or commit == "0" * 40:
        raise ValueError("L2 缺正式部署 SHA。")
    return (
        (formal_id(document["runId"]), commit, formal_id(document["channelId"])),
        evidence_time(document["capturedAt"]),
    )


def sample(document):
    """讀取固定指標與程序資源，同一教會範圍須完整逐項呈現。"""
    scope, captured = header(document, {"workerProcess", "host", "channel", "tenants", "privateBytes", "activeTenantCodes"})
    worker = worker_identity(document["workerProcess"])
    if worker[1] > captured:
        raise ValueError("L2 工作程序時序不符。")
    memory = document["privateBytes"]
    if type(memory) is not int or memory <= 0:
        raise ValueError("L2 缺程序記憶體樣本。")
    tenants = document["tenants"]
    if not isinstance(tenants, dict) or tenants.keys() != TENANT_CODES:
        raise ValueError("L2 未涵蓋固定二十間測試教會。")
    active = document["activeTenantCodes"]
    if (not isinstance(active, list) or len(active) > len(TENANT_CODES)
            or any(not isinstance(code, str) or code not in TENANT_CODES for code in active)
            or len(active) != len(set(active))):
        raise ValueError("L2 並行教會樣本不符。")
    return scope, captured, worker, memory, {
        "host": counts(document["host"], HOST_COUNTERS),
        "channel": counts(document["channel"], CHANNEL),
        **{code: counts(value, TENANT_COUNTERS) for code, value in tenants.items()},
    }, set(active)


def inventory(document, stage):
    """建立正式教會／實體主鍵對照。清理後仍須逐筆提供是否存在，缺項視為驗證失敗。"""
    scope, captured = header(document, {"records"})
    rows = document["records"]
    if not isinstance(rows, list) or not 40 <= len(rows) <= 1024:
        raise ValueError("L2 正式主鍵清冊容量不符。")
    records = {}
    anchors = {code: {} for code in TENANT_CODES}
    fields = {"code", "tenantId", "entity", "id"}
    if stage != "created":
        fields = fields | {"present"}
    for row in rows:
        if not isinstance(row, dict):
            raise ValueError("L2 正式主鍵欄位不符。")
        account_fields = {"isTestTenant"} if row.get("entity") == "account" else set()
        if set(row) != fields | account_fields:
            raise ValueError("L2 正式主鍵欄位不符。")
        code, entity = row["code"], row["entity"]
        if (not isinstance(code, str) or code not in TENANT_CODES
                or not isinstance(entity, str) or entity not in ENTITY_ALLOWLIST):
            raise ValueError("L2 正式主鍵的教會或實體不符。")
        record_id, tenant_id = formal_id(row["id"]), formal_id(row["tenantId"])
        key = (entity, record_id)
        if key in records or entity == "account" and record_id != tenant_id:
            raise ValueError("L2 正式主鍵重複或教會主鍵不符。")
        present = row.get("present")
        if stage != "created" and (type(present) is not bool or stage == "before" and not present):
            raise ValueError("L2 正式主鍵的存在證據不符。")
        if entity == "account":
            expected_flag = None if stage == "after" and not present else True
            if row["isTestTenant"] is not expected_flag:
                raise ValueError("L2 缺正式測試教會旗標。")
        if entity in REQUIRED_ENTITIES:
            if entity in anchors[code]:
                raise ValueError("L2 每間教會須有唯一原 account 及 slot。")
            anchors[code][entity] = record_id
        records[key] = (code, tenant_id, present)
    if any(values.keys() != REQUIRED_ENTITIES for values in anchors.values()):
        raise ValueError("L2 缺原 account 或 slot 主鍵。")
    if any(anchors[code]["account"] != tenant for code, tenant, _ in records.values()):
        raise ValueError("L2 正式主鍵跨教會。")
    return scope, captured, records


def verify(baseline, peak, drained, created, prior, current):
    """逐筆對照兩個獨立來源及同輪樣本，保留差異位置與計數，避免輸出 GUID。"""
    first, busy, last = map(sample, (baseline, peak, drained))
    start, before, after = (inventory(document, stage) for document, stage in
                            ((created, "created"), (prior, "before"), (current, "after")))
    if any(entry[0] != first[0] for entry in (busy, last, start, before, after)):
        raise ValueError("L2 回合、部署或 Channel 不符。")
    if not first[2] == busy[2] == last[2]:
        raise ValueError("L2 工作程序不符。")
    if not first[1] < busy[1] <= start[1] <= before[1] < after[1] <= last[1]:
        raise ValueError("L2 資源取樣及清理時序不符。")
    if start[2].keys() != before[2].keys() or start[2].keys() != after[2].keys():
        raise ValueError("L2 清理讀回缺少原主鍵或含額外主鍵。")
    if any(record[:2] != before[2][key][:2] or record[:2] != after[2][key][:2]
           for key, record in start[2].items()):
        raise ValueError("L2 清理讀回的教會與原清冊不符。")
    if first[5] or busy[5] != TENANT_CODES or last[5]:
        raise ValueError("L2 缺固定二十教會同時在場與完整退場的樣本。")
    initial, final = first[4], last[4]
    if any(any(initial[code].values()) for code in TENANT_CODES):
        raise ValueError("L2 固定測試教會在首寫前有既有資源。")
    return {
        "differentCounters": [
            f"{scope}.{metric}" for scope in sorted(initial) for metric in sorted(initial[scope])
            if initial[scope][metric] != final[scope][metric]
        ],
        "residualRecordTypes": sorted({entity for (entity, _), (_, _, present) in after[2].items() if present}),
        "originalRecordCount": len(start[2]),
        "privateBytesSamples": {"baseline": first[3], "peak": busy[3], "drained": last[3]},
    }


def main():
    """驗證通過回傳 0，殘留或資源差異回傳 1，輸入缺漏或證據錯置回傳 2。"""
    names = ("baseline", "peak", "drained", "created", "cleanup_before", "cleanup_after")
    parser = argparse.ArgumentParser(description="唯讀核對 G5-1 L2 同輪資源與逐主鍵清理收據。")
    for name in names:
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    try:
        documents, hashes = zip(*(read_receipt(getattr(args, name)) for name in names), strict=True)
        result = verify(*documents)
    except (OSError, ValueError, RecursionError):
        print("無法驗證 G5-1 L2 收據。", file=sys.stderr)
        return 2
    result["inputSha256"] = dict(zip(names, (digest.upper() for digest in hashes), strict=True))
    print(json.dumps(result))
    return 1 if result["differentCounters"] or result["residualRecordTypes"] else 0


if __name__ == "__main__":
    raise SystemExit(main())
