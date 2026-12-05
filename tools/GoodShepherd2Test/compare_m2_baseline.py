# 檔案整體說明
# 目的與定位：比對 M2 彩排前與清理後的純計數證據，確認資源回到同一回合的基線。
# 主要功能與流程：以固定 goodshepherd20 複本與回合識別核對兩份本機收據，逐項比較
# 佇列、Hangfire、連線、每個 Channel 及每間測試教會的角色、權限與其他資源。
# 首寫檢查及正式清理皆要求教會初始計數為零。換部署、工作程序或正式 Channel，或任何範圍、計數缺漏皆中止，
# 不用總和掩蓋個別差異。通過時回傳兩份原檔的 SHA-256，差異時只列固定資源位置。
# 使用邊界與維護：每份檔案最多 64 KiB，在 with 區塊讀取並關閉。不建立網路連線、
# 背景工作或暫存檔。數據由彩排腳本的權威來源取得，精確主鍵清理另有讀回清冊。
# 正式清理會以建立時獨立保存的主鍵清冊核對兩份 D365 讀回，避免前後同時漏查。合成測試注入缺漏、跨教會及殘留。

import argparse
from datetime import datetime
import hashlib
import json
from pathlib import Path
import re
import sys
from uuid import UUID


ORG_ID = "ec4d281b-bbe7-f111-8cce-00155d007916"
HOST = {"webhookRetained", "hangfireEnqueued", "hangfireProcessing", "hangfireScheduled", "activeConnections"}
CHANNEL = {"menus", "aliases", "availableSlots"}
TENANT = {
    "accounts", "contacts", "groups", "nodes", "settings", "importJobs", "invites", "auditEvents",
    "sendRecords", "allocations", "applications", "approvals", "paymentIntents", "memberDrafts",
    "roles", "rolePermissions", "roleAssignments",
}
MAX_BYTES = 64 * 1024
CLEANUP_ENTITIES = {
    "account", "contact", "list", "new_pastoralnode", "new_tenantsetting", "new_importjob",
    "new_testinvite", "new_memberinvite", "new_role", "new_rolepermission", "new_roleassignment",
    "new_auditentry", "new_sendrecord", "new_slotrequest", "new_tenantapplication", "new_approval",
    "new_paymentintent", "new_memberdraft",
}


def distinct_object(pairs):
    """拒絕重複 JSON 屬性，保留計數及其範圍的一對一對應。"""
    result = {}
    for name, value in pairs:
        if name in result:
            raise ValueError("基線含重複欄位。")
        result[name] = value
    return result


def counts(value, expected):
    """先驗完整固定欄集合，各計數必須為非負整數。"""
    if not isinstance(value, dict) or set(value) != expected:
        raise ValueError("基線計數欄位不完整。")
    if any(type(count) is not int or count < 0 for count in value.values()):
        raise ValueError("基線計數必須為非負整數。")
    return value


def receipt(document):
    """同一固定複本使用唯一回合與具時區的實際取樣時間。"""
    if not isinstance(document, dict) or set(document) != {
        "organization", "organizationId", "runId", "capturedAt", "deploymentSha", "workerProcess", "host", "channels", "tenants"
    }:
        raise ValueError("基線收據欄位不符。")
    if document["organization"] != "goodshepherd20" or document["organizationId"] != ORG_ID:
        raise ValueError("基線收據組織不符。")
    if not isinstance(document["runId"], str):
        raise ValueError("彩排回合識別不符。")
    run = UUID(document["runId"])
    if run.int == 0 or not isinstance(document["capturedAt"], str):
        raise ValueError("彩排回合識別或時間不符。")
    captured = datetime.fromisoformat(document["capturedAt"])
    if captured.utcoffset() is None:
        raise ValueError("基線時間須含時區。")

    deployment = document["deploymentSha"]
    if not isinstance(deployment, str) or re.fullmatch(r"[0-9a-f]{40}", deployment) is None or deployment == "0" * 40:
        raise ValueError("基線部署 SHA 不符。")

    worker = document["workerProcess"]
    if not isinstance(worker, dict) or set(worker) != {"pid", "startedAt"}:
        raise ValueError("基線工作程序識別不完整。")
    pid = worker["pid"]
    started = worker["startedAt"]
    if type(pid) is not int or pid <= 0 or not isinstance(started, str):
        raise ValueError("基線工作程序識別不符。")
    started_at = datetime.fromisoformat(started)
    if started_at.utcoffset() is None or started_at > captured:
        raise ValueError("基線工作程序時序不符。")

    host = counts(document["host"], HOST)
    channels = document["channels"]
    if not isinstance(channels, dict) or not channels or set(channels) - {"T00", "T01", "T02"}:
        raise ValueError("基線 Channel 範圍不符。")
    channel_ids = {}
    channel_counts = {}
    for code, sample in channels.items():
        if not isinstance(sample, dict) or set(sample) != CHANNEL | {"lineChannelId"}:
            raise ValueError("基線 Channel 欄位不完整。")
        channel_id = sample["lineChannelId"]
        if not isinstance(channel_id, str) or re.fullmatch(r"[0-9]{10,20}", channel_id) is None:
            raise ValueError("基線缺正式 LINE Channel ID。")
        channel_ids[code] = channel_id
        channel_counts[f"channel.{code}"] = counts({field: sample[field] for field in CHANNEL}, CHANNEL)
    if len(set(channel_ids.values())) != len(channel_ids):
        raise ValueError("基線正式 LINE Channel ID 重複。")
    tenants = document["tenants"]
    if not isinstance(tenants, dict) or len(tenants) < 2 or any(
        re.fullmatch(r"g0(?:0[1-9]|[1-4][0-9])", code) is None for code in tenants
    ):
        raise ValueError("基線測試教會範圍不符。")
    return run, captured, (deployment, (pid, started_at), channel_ids), {
        "host": host,
        **channel_counts,
        **{f"tenant.{key}": counts(value, TENANT) for key, value in tenants.items()},
    }


def require_empty_tenants(samples):
    """首寫前的彩排教會各項資料須為零，Host 與 Channel 可保留既有基線。"""
    if any(count for scope, metrics in samples.items() if scope.startswith("tenant.")
           for count in metrics.values()):
        raise ValueError("首寫前的彩排教會基線含既有資料。")


def compare(before, after):
    """逐範圍比較同一回合的前後觀察值，回傳固定的差異位置。"""
    prior_run, prior_time, prior_scope, prior = receipt(before)
    next_run, next_time, next_scope, current = receipt(after)
    if prior_run != next_run or prior_time >= next_time or prior_scope != next_scope or prior.keys() != current.keys():
        raise ValueError("前後收據的回合、時序或資源範圍不符。")
    return [
        f"{scope}.{metric}"
        for scope in sorted(prior)
        for metric in sorted(prior[scope])
        if prior[scope][metric] != current[scope][metric]
    ]


def identity_receipt(document, baseline, stage):
    """驗證建立清冊與清理讀回的正式 ID。清理前每筆須存在，清理後須有明確布林結果。"""
    if not isinstance(document, dict) or set(document) != {
        "organization", "organizationId", "runId", "capturedAt", "tenants", "records"
    } or any(document[key] != baseline[key] for key in ("organization", "organizationId", "runId")):
        raise ValueError("清理回執範圍不符。")
    capture = document["capturedAt"]
    if not isinstance(capture, str):
        raise ValueError("清理讀回時間不符。")
    captured_at = datetime.fromisoformat(capture)
    if captured_at.utcoffset() is None:
        raise ValueError("清理讀回時間須含時區。")
    tenants = document["tenants"]
    if not isinstance(tenants, dict) or set(tenants) != set(baseline["tenants"]):
        raise ValueError("清理教會範圍不符。")
    owners = {code: formal_id(value) for code, value in tenants.items()}
    if len(set(owners.values())) != len(owners):
        raise ValueError("清理教會主鍵重複。")
    rows = document["records"]
    if not isinstance(rows, list) or not 1 <= len(rows) <= 256:
        raise ValueError("正式主鍵清冊容量不符。")
    evidence = {}
    fields = {"entity", "id", "tenantCode"}
    if stage != "created":
        fields.add("present")
    for row in rows:
        if not isinstance(row, dict) or set(row) != fields:
            raise ValueError("正式主鍵回執欄位不符。")
        entity, tenant = row["entity"], row["tenantCode"]
        if not isinstance(entity, str) or entity not in CLEANUP_ENTITIES or not isinstance(tenant, str) or tenant not in owners:
            raise ValueError("清理實體或教會不符。")
        present = row.get("present")
        if stage != "created" and (type(present) is not bool or stage == "before" and not present):
            raise ValueError("正式主鍵的存在證據不符。")
        identifier = formal_id(row["id"])
        identity = (entity, identifier)
        if identity in evidence or (entity == "account" and identifier != owners[tenant]):
            raise ValueError("清理主鍵重複或教會不符。")
        evidence[identity] = (tenant, present)
    if {identity[1] for identity in evidence if identity[0] == "account"} != set(owners.values()):
        raise ValueError("缺少正式教會主鍵讀回。")
    return captured_at, owners, evidence


def formal_id(value):
    """只接受非空、標準連字號格式的正式 GUID，正規化大小寫後比較。"""
    if not isinstance(value, str):
        raise ValueError("正式主鍵格式不符。")
    identifier = UUID(value)
    if identifier.int == 0 or str(identifier) != value.lower():
        raise ValueError("正式主鍵格式不符。")
    return identifier


def compare_cleanup(before, after, prior, current, created):
    """逐筆核對建立清冊與兩次讀回的範圍及時序，僅回傳殘留實體類型。"""
    first_run, first_sample, first_scope, first_counts = receipt(before)
    require_empty_tenants(first_counts)
    last_run, last_sample, last_scope, _ = receipt(after)
    if first_run != last_run or first_scope != last_scope:
        raise ValueError("清理前後部署、工作程序或正式 Channel 範圍不符。")
    inventory_time, owners, identities = identity_receipt(created, before, "created")
    first_check, first_owners, first_rows = identity_receipt(prior, before, "before")
    last_check, last_owners, last_rows = identity_receipt(current, after, "after")
    if not first_sample < inventory_time <= first_check < last_check <= last_sample:
        raise ValueError("建立清冊或清理讀回的時序不符。")
    if owners != first_owners or owners != last_owners:
        raise ValueError("清理教會與建立清冊不符。")
    if identities.keys() != first_rows.keys() or identities.keys() != last_rows.keys():
        raise ValueError("清理主鍵與建立清冊不符。")
    if any(identities[key][0] != first_rows[key][0] or identities[key][0] != last_rows[key][0] for key in identities):
        raise ValueError("清理的資料歸屬與建立清冊不符。")
    return sorted({entity for (entity, _), (_, present) in last_rows.items() if present})


def read_receipt(path):
    """只讀有界本機證據，關閉檔案後回傳純值與原檔雜湊。"""
    with path.open("rb") as stream:
        source = stream.read(MAX_BYTES + 1)
    if not source or len(source) > MAX_BYTES:
        raise ValueError("基線收據大小不符。")
    return json.loads(source.decode("utf-8"), object_pairs_hook=distinct_object), hashlib.sha256(source).hexdigest()


def main():
    """首寫證據有效或前後一致回傳 0，清理差異回傳 1，證據不符回傳 2。"""
    parser = argparse.ArgumentParser(description="比對 M2 彩排資源的前後計數。")
    parser.add_argument("before", type=Path)
    parser.add_argument("after", type=Path, nargs="?")
    parser.add_argument("--first-write-baseline", action="store_true", help="只驗證首筆寫入前的單份基線。")
    parser.add_argument("--cleanup-before", type=Path)
    parser.add_argument("--cleanup-after", type=Path)
    parser.add_argument("--created-records", type=Path)
    options = parser.parse_args()
    cleanup_paths = (options.cleanup_before, options.cleanup_after, options.created_records)
    if options.first_write_baseline:
        if options.after is not None or any(cleanup_paths):
            parser.error("首寫核對只接受一份資源基線。")
    elif options.after is None:
        parser.error("比對須提供前後兩份資源基線。")
    if any(cleanup_paths) and not all(cleanup_paths):
        parser.error("正式清理驗收須提供建立清冊及前後兩份主鍵讀回。")
    try:
        before, before_hash = read_receipt(options.before)
        if options.first_write_baseline:
            _, _, _, first_counts = receipt(before)
            require_empty_tenants(first_counts)
            print(json.dumps({"beforeSha256": before_hash.upper()}))
            return 0
        after, after_hash = read_receipt(options.after)
        differences = compare(before, after)
        result = {
            "beforeSha256": before_hash.upper(),
            "afterSha256": after_hash.upper(),
            "differentCounters": differences,
        }
        remaining = []
        if options.cleanup_before is not None:
            prior, prior_hash = read_receipt(options.cleanup_before)
            current, current_hash = read_receipt(options.cleanup_after)
            created, created_hash = read_receipt(options.created_records)
            remaining = compare_cleanup(before, after, prior, current, created)
            result.update(cleanupBeforeSha256=prior_hash.upper(), cleanupAfterSha256=current_hash.upper(),
                          createdRecordsSha256=created_hash.upper(), residualEntityTypes=remaining)
    except (OSError, ValueError, RecursionError):
        print("無法驗證 M2 基線收據。", file=sys.stderr)
        return 2
    print(json.dumps(result))
    return 1 if differences or remaining else 0


if __name__ == "__main__":
    raise SystemExit(main())
