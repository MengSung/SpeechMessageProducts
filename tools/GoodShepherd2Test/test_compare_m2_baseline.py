# 檔案整體說明
# 目的與定位：保護 M2 基線工具對固定資源範圍、完整計數及同回合時序的檢查。
# 主要功能與流程：使用獨立合成前後收據，注入分組計數錯置、活動作業殘留、缺欄、
# 重複欄、非零首寫基線、角色或 D365 宮格版本殘留、時序錯誤、切換部署、工作程序或正式 Channel，以及清理同時漏查。
# F11 樣本另注入缺欄、跳值、重用、換 worker 與日期偏移。正式首寫及清理驗收移除原始 CSV
# 或來源回執時，須回傳 2 且不輸出成功收據。Hangfire 注入錯儲存、回合、部署與三項計數，
# 清理後另驗原件重用或取樣早於逐鍵讀回。完整證據逐項核對退出碼與原始檔雜湊。
# 使用邊界與維護：全部資料由單案擁有，命令測試的獨立暫存目錄於 finally 路徑清除。
# 不接觸真實組織、網路、憑證或背景服務，合成計數不代表彩排環境結果。

from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest

import compare_m2_baseline as baseline


def fixture():
    """建立可獨立核對的合成回合，兩個 Channel 與兩個測試教會分開呈現。"""
    prior = {
        "organization": "goodshepherd20",
        "organizationId": "ec4d281b-bbe7-f111-8cce-00155d007916",
        "runId": "df4b6959-be45-4ac9-9535-9023fa25f65e",
        "capturedAt": "2026-12-04T20:00:00+08:00",
        "deploymentSha": "a" * 40,
        "workerProcess": dict(pid=6420, startedAt="2026-12-04T19:58:00+08:00"),
        "host": dict(webhookRetained=0, hangfireEnqueued=0, hangfireProcessing=0,
                     hangfireScheduled=8, activeConnections=1),
        "channels": {"T00": dict(lineChannelId="2000000001", menus=1, aliases=0, availableSlots=0),
                     "T01": dict(lineChannelId="2000000002", menus=2, aliases=1, availableSlots=12)},
        "tenants": {code: dict(accounts=0, contacts=0, groups=0, nodes=0, settings=0,
                               importJobs=0, invites=0, auditEvents=0, sendRecords=0, allocations=0,
                               applications=0, approvals=0, paymentIntents=0, memberDrafts=0,
                               roles=0, rolePermissions=0, roleAssignments=0, bulletins=0, menuSets=0)
                    for code in ("g001", "g002")},
    }
    current = deepcopy(prior)
    current["capturedAt"] = "2026-12-04T21:00:00+08:00"
    return prior, current


def write_sample(csv_path, source_path, document, hour, minute):
    """以合成時刻生成獨立的兩個指標及同一期間的工作程序回執。"""
    source = "Timestamp,Provider,Counter Name,Counter Type,Mean/Increment\n"
    source += "".join(
        f"12/04/2026 {hour}:{minute}:{second},SpeechMessage.Hosting,{metric},Metric,{value}\n"
        for second in ("55", "56")
        for metric, value in (("webhook.queue.depth.current", 0), ("dataverse.leases.active.current", 1))
    )
    csv_path.write_bytes(source.encode("utf-8"))
    data = dict(machine="D365APP01", site="GoodShepherd2Test", runId=document["runId"],
                deploymentSha=document["deploymentSha"], collectorVersion="10.0.750501", exitCode=0,
                startedAt=f"2026-12-04T{hour}:{minute}:54+08:00", endedAt=f"2026-12-04T{hour}:{minute}:57+08:00",
                workerBefore=document["workerProcess"], workerAfter=document["workerProcess"],
                csvSha256=sha256(csv_path.read_bytes()).hexdigest().upper())
    source_path.write_text(json.dumps(data), encoding="utf-8")


def write_hangfire(path, document, captured_at, **overrides):
    """以獨立的合成監控原件模擬同回合的三項排程絕對值。"""
    window = {
        "source": "GoodShepherd2Platform.scheduler_goodshepherd2",
        "runId": document["runId"],
        "deploymentSha": document["deploymentSha"],
        "capturedAt": captured_at,
        "counts": {"Enqueued": 0, "Processing": 0, "Scheduled": 8},
    }
    path.write_text(json.dumps(window | overrides), encoding="utf-8")


class M2RecoverySetTests(unittest.TestCase):
    """以合成回復原件驗同回合、唯讀重算和失敗時零成功收據。"""

    def test_formal_recovery_set_binds_bytes_scope_and_time(self):
        """三份檔案成功才列雜湊；跨回合、未驗證、過時或原件遭替換時回 2。"""
        before, _ = fixture()
        with TemporaryDirectory() as folder:
            root = Path(folder)
            baseline_file = root / "before.json"
            baseline_file.write_text(json.dumps(before), encoding="utf-8")
            csv_path, f11_path, hangfire_path = (root / f for f in ("f11.csv", "f11.json", "hangfire.json"))
            write_sample(csv_path, f11_path, before, "19", "59")
            write_hangfire(hangfire_path, before, "2026-12-04T19:59:55+08:00")
            manifest = root / "recovery.json"
            originals = [root / f for f in ("ui.zip", "platform.bak", "previous.zip")]
            for index, artifact in enumerate(originals):
                artifact.write_bytes(bytes((index + 1,)) * (1100 * 1024))
            hashes = [sha256(artifact.read_bytes()).hexdigest().upper() for artifact in originals]
            receipt = dict(
                organization=before["organization"], organizationId=before["organizationId"],
                runId=before["runId"], deploymentSha=before["deploymentSha"],
                startedAt="2026-12-04T19:50:00+08:00",
                ui=dict(solution="SpeechMessagePlatformUi", exportedAt="2026-12-04T19:51:00+08:00", sha256=hashes[0]),
                platform=dict(database="GoodShepherd2Platform", completedAt="2026-12-04T19:53:00+08:00",
                              verifiedAt="2026-12-04T19:54:00+08:00", verified=True, sha256=hashes[1]),
                previous=dict(site="GoodShepherd2Test", deploymentSha="b" * 40,
                              retainedAt="2026-12-04T19:52:00+08:00", sha256=hashes[2]),
            )
            gate = [sys.executable, "-B", str(Path(baseline.__file__)), str(baseline_file),
                    "--first-write-baseline", "--f11-before-csv", str(csv_path),
                    "--f11-before-source", str(f11_path), "--hangfire-before-source", str(hangfire_path),
                    "--recovery-set", str(manifest), *map(str, originals)]
            manifest.write_text(json.dumps(receipt), encoding="utf-8")
            passed = subprocess.run(gate, capture_output=True, timeout=20)
            self.assertEqual(0, passed.returncode, passed.stderr)
            proof = json.loads(passed.stdout)
            self.assertEqual(hashes, [proof[key] for key in ("uiExportSha256", "platformBackupSha256", "previousPackageSha256")])
            self.assertEqual(sha256(manifest.read_bytes()).hexdigest().upper(), proof["recoveryReceiptSha256"])

            for field, value in (("runId", "a" * 32), ("deploymentSha", "b" * 40),
                                 ("organization", "association"),
                                 ("platform", receipt["platform"] | {"verified": False}),
                                 ("ui", receipt["ui"] | {"exportedAt": "2026-12-04T19:49:59+08:00"}),
                                 ("previous", receipt["previous"] | {"retainedAt": "2026-12-04T20:01:00+08:00"})):
                with self.subTest(field=field):
                    manifest.write_text(json.dumps(receipt | {field: value}), encoding="utf-8")
                    result = subprocess.run(gate, capture_output=True, timeout=20)
                    self.assertEqual((2, b""), (result.returncode, result.stdout))

            manifest.write_text(json.dumps(receipt), encoding="utf-8")
            for artifact in originals:
                with self.subTest(artifact=artifact.name):
                    old = artifact.read_bytes()
                    try:
                        artifact.write_bytes(old[:-1] + b"\x00")
                        result = subprocess.run(gate, capture_output=True, timeout=20)
                        self.assertEqual((2, b""), (result.returncode, result.stdout))
                    finally:
                        artifact.write_bytes(old)
            result = subprocess.run(gate[:-1], capture_output=True, timeout=20)
            self.assertEqual((2, b""), (result.returncode, result.stdout))


class M2BaselineTests(unittest.TestCase):
    """測試逐項差異、回合邊界及檔案介面，避免缺值與加總抵銷。"""

    def test_independent_counts_and_background_work(self):
        """兩個 Channel 的宮格總數相同時，各自的偏差仍會保留。"""
        before, after = fixture()
        self.assertEqual([], baseline.compare(before, after))
        after["channels"]["T00"]["menus"] += 1
        after["channels"]["T01"]["menus"] -= 1
        after["host"]["hangfireProcessing"] = 1
        after["tenants"]["g001"]["importJobs"] = 1
        self.assertEqual(["channel.T00.menus", "channel.T01.menus", "host.hangfireProcessing",
                          "tenant.g001.importJobs"], baseline.compare(before, after))

    def test_rejects_replaced_channel_or_deployed_revision_even_with_equal_counts(self):
        """同回合 T01 換正式頻道或 Host 換部署版本時，全部計數相同仍不能判定回到原基線。"""
        for mutate in (
            lambda value: value["channels"]["T01"].__setitem__("lineChannelId", "2000000003"),
            lambda value: value["channels"]["T01"].__setitem__("lineChannelId", value["channels"]["T00"]["lineChannelId"]),
            lambda value: value["channels"]["T01"].pop("lineChannelId"),
            lambda value: value.__setitem__("deploymentSha", "b" * 40),
            lambda value: value.pop("deploymentSha"),
        ):
            before, after = fixture()
            mutate(after)
            with self.assertRaises(ValueError):
                baseline.compare(before, after)

    def test_matches_the_same_worker_across_timezone_formats(self):
        """同一工作程序的啟動時刻即使以不同時區表示，仍是同一筆觀察。"""
        before, after = fixture()
        after["workerProcess"]["startedAt"] = "2026-12-04T11:58:00+00:00"
        self.assertEqual([], baseline.compare(before, after))

    def test_rejects_recycled_worker_with_equal_counts(self):
        """換 PID 或回收後重用舊 PID 時，相等的資源數無法證明原 Host 已排空。"""
        for field, value in (("pid", 6432), ("startedAt", "2026-12-04T20:50:00+08:00")):
            before, after = fixture()
            after["workerProcess"][field] = value
            with self.subTest(field=field), self.assertRaises(ValueError):
                baseline.compare(before, after)

    def test_rejects_invalid_worker_identity(self):
        """拒絕缺工作程序、無時區、晚於取樣及不合法 PID。"""
        for worker in (
            None,
            dict(pid=True, startedAt="2026-12-04T19:58:00+08:00"),
            dict(pid=0, startedAt="2026-12-04T19:58:00+08:00"),
            dict(pid=6420, startedAt="2026-12-04T19:58:00"),
            dict(pid=6420, startedAt="2026-12-04T21:05:00+08:00"),
        ):
            before, after = fixture()
            if worker is None:
                after.pop("workerProcess")
            else:
                after["workerProcess"] = worker
            with self.subTest(worker=worker), self.assertRaises(ValueError):
                baseline.compare(before, after)

    def test_onboarding_approval_and_invite_draft_cannot_be_omitted(self):
        """開通申請、F9 審核、付款意圖與待核驗草稿均獨立比較，不得省略。"""
        before, after = fixture()
        after["tenants"]["g001"]["approvals"] = 1
        after["tenants"]["g002"]["memberDrafts"] = 1
        self.assertEqual(["tenant.g001.approvals", "tenant.g002.memberDrafts"],
                         baseline.compare(before, after))
        del after["tenants"]["g001"]["paymentIntents"]
        with self.assertRaises(ValueError):
            baseline.compare(before, after)

    def test_bulletin_count_is_required_and_exposes_residual(self):
        """公告獨立計數。兩份回執皆漏列公告時，不能把相同的總數當成清理結果。"""
        before, after = fixture()
        for snapshot in (before, after):
            for sample in snapshot["tenants"].values():
                sample.pop("bulletins", None)
        with self.assertRaises(ValueError):
            baseline.compare(before, after)
        before, after = fixture()
        after["tenants"]["g001"]["bulletins"] = 1
        self.assertEqual(["tenant.g001.bulletins"], baseline.compare(before, after))

    def test_menu_set_count_detects_residual_despite_equal_line_counts(self):
        """兩份舊回執都缺宮格版本時須拒絕；LINE 資源一致也須回報 D365 殘留。"""
        before, after = fixture()
        for snapshot in (before, after):
            for sample in snapshot["tenants"].values():
                del sample["menuSets"]
        with self.assertRaises(ValueError):
            baseline.compare(before, after)

        before, after = fixture()
        after["tenants"]["g001"]["menuSets"] = 1
        self.assertEqual(["tenant.g001.menuSets"], baseline.compare(before, after))

    def test_role_counts_require_all_three_sources_and_expose_residual(self):
        """三種權限資料各自不可省略，殘留回報對應教會與計數。"""
        for field in ("roles", "rolePermissions", "roleAssignments"):
            before, after = fixture()
            after["tenants"]["g002"][field] = 1
            with self.subTest(field=field):
                self.assertEqual([f"tenant.g002.{field}"], baseline.compare(before, after))
                del after["tenants"]["g002"][field]
                with self.assertRaises(ValueError):
                    baseline.compare(before, after)

    def test_first_write_cli_rejects_nonzero_tenant_counts(self):
        """正式首寫須有同一 worker 證據及零教會計數，Host 與 Channel 可有既定基線。"""
        before, _ = fixture()
        with TemporaryDirectory() as folder:
            path, csv_path, source_path = (Path(folder) / name for name in ("before.json", "before.csv", "source.json"))
            command = [sys.executable, str(Path(baseline.__file__)), str(path), "--first-write-baseline"]
            path.write_text(json.dumps(before), encoding="utf-8")
            write_sample(csv_path, source_path, before, "19", "59")
            for extra in ([], ["--f11-before-csv", str(csv_path)]):
                with self.subTest(extra=extra):
                    rejected = subprocess.run(command + extra, capture_output=True, timeout=20)
                    self.assertEqual(2, rejected.returncode)
                    self.assertEqual(b"", rejected.stdout)
            monitor = Path(folder) / "hangfire.json"
            write_hangfire(monitor, before, "2026-12-04T19:59:55+08:00")
            command += ["--f11-before-csv", str(csv_path), "--f11-before-source", str(source_path),
                        "--hangfire-before-source", str(monitor)]
            result = subprocess.run(command, capture_output=True, text=True, timeout=20, check=True)
            self.assertEqual(sha256(path.read_bytes()).hexdigest().upper(),
                             json.loads(result.stdout)["beforeSha256"])
            for field in ("roleAssignments", "menuSets"):
                with self.subTest(field=field):
                    before["tenants"]["g002"][field] = 1
                    path.write_text(json.dumps(before), encoding="utf-8")
                    rejected = subprocess.run(command, capture_output=True, timeout=20)
                    self.assertEqual(2, rejected.returncode)
                    self.assertEqual(b"", rejected.stdout)
                    before["tenants"]["g002"][field] = 0

    def test_first_write_cli_requires_matching_operations_hangfire_receipt(self):
        """即使 F11 有效，Hangfire 原件缺漏、錯範圍、時序或任一計數不符時都拒絕首寫。"""
        before, _ = fixture()
        with TemporaryDirectory() as folder:
            root = Path(folder)
            document, csv_path, f11, monitor = (root / name for name in
                                                 ("before.json", "before.csv", "f11.json", "hangfire.json"))
            document.write_text(json.dumps(before), encoding="utf-8")
            write_sample(csv_path, f11, before, "19", "59")
            command = [sys.executable, "-B", str(Path(baseline.__file__)), str(document),
                       "--first-write-baseline", "--f11-before-csv", str(csv_path),
                       "--f11-before-source", str(f11)]
            result = subprocess.run(command, capture_output=True, timeout=20)
            self.assertEqual(2, result.returncode)
            self.assertEqual(b"", result.stdout)

            command.extend(("--hangfire-before-source", str(monitor)))
            write_hangfire(monitor, before, "2026-12-04T11:59:55+00:00")
            result = subprocess.run(command, capture_output=True, text=True, timeout=20, check=True)
            self.assertEqual(sha256(monitor.read_bytes()).hexdigest().upper(),
                             json.loads(result.stdout)["hangfireBeforeSourceSha256"])
            variants = (
                {"source": "GoodShepherd2Platform.scheduler_other"},
                {"runId": "df4b6959-be45-4ac9-9535-9023fa25f65a"},
                {"deploymentSha": "b" * 40},
                {"capturedAt": "2026-12-04T19:57:59+08:00"},
                {"capturedAt": "2026-12-04T20:00:01+08:00"},
                {"capturedAt": "2026-12-04T19:59:55"},
                {"counts": {"Enqueued": 0, "Processing": 0}},
                {"counts": {"Enqueued": 0, "Processing": 0, "Scheduled": 7}},
                {"counts": {"Enqueued": 0, "Processing": False, "Scheduled": 8}},
            )
            for changes in variants:
                with self.subTest(changes=changes):
                    write_hangfire(monitor, before, "2026-12-04T19:59:55+08:00", **changes)
                    rejected = subprocess.run(command, capture_output=True, timeout=20)
                    self.assertEqual(2, rejected.returncode)
                    self.assertEqual(b"", rejected.stdout)

    def test_rejects_missing_counts_and_wrong_run(self):
        """任何範圍、必需欄位、組織與時間缺漏均無法判為清理通過。"""
        for change in (
            lambda value: value["host"].pop("activeConnections"),
            lambda value: value["tenants"].pop("g002"),
            lambda value: value["channels"]["T01"].__setitem__("menus", True),
            lambda value: value.__setitem__("organization", "construction"),
            lambda value: value.__setitem__("capturedAt", "2026-12-04T20:00:00+08:00"),
        ):
            before, after = fixture()
            change(after)
            with self.assertRaises(ValueError):
                baseline.compare(before, after)

    def test_cleanup_requires_each_formal_identity_to_be_absent(self):
        """即使計數相等，保留某個主鍵、錯教會或漏一筆查驗時，仍不能通過。"""
        before, after = fixture()
        tenant = "df4b6959-be45-4ac9-9535-9023fa25f65a"
        before_cleanup = {key: before[key] for key in ("runId", "organization", "organizationId")}
        before_cleanup["capturedAt"] = "2026-12-04T20:30:00+08:00"
        other = "df4b6959-be45-4ac9-9535-9023fa25f65c"
        before_cleanup["tenants"] = {"g001": tenant, "g002": other}
        before_cleanup["records"] = [
            dict(entity="account", id=tenant, tenantCode="g001", present=True),
            dict(entity="account", id=other, tenantCode="g002", present=True),
            dict(entity="new_importjob", id="df4b6959-be45-4ac9-9535-9023fa25f65b", tenantCode="g001", present=True),
            dict(entity="new_tenantapplication", id="df4b6959-be45-4ac9-9535-9023fa25f65d", tenantCode="g001", present=True),
            dict(entity="new_bulletin", id="df4b6959-be45-4ac9-9535-9023fa25f65f", tenantCode="g001", present=True),
            dict(entity="new_menuset", id="df4b6959-be45-4ac9-9535-9023fa25f670", tenantCode="g002", present=True),
        ]
        created = deepcopy(before_cleanup)
        created["capturedAt"] = "2026-12-04T20:20:00+08:00"
        for record in created["records"]:
            record.pop("present")
        after_cleanup = deepcopy(before_cleanup)
        after_cleanup["capturedAt"] = "2026-12-04T20:55:00+08:00"
        for record in after_cleanup["records"]:
            record["present"] = False
        self.assertEqual([], baseline.compare_cleanup(before, after, before_cleanup, after_cleanup, created))
        after_cleanup["records"][2]["present"] = True
        self.assertEqual(["new_importjob"], baseline.compare_cleanup(before, after, before_cleanup, after_cleanup, created))
        for index, entity in ((-2, "new_bulletin"), (-1, "new_menuset")):
            with self.subTest(entity=entity):
                after_cleanup["records"][index]["present"] = True
                self.assertEqual(sorted([entity, "new_importjob"]),
                                 baseline.compare_cleanup(before, after, before_cleanup, after_cleanup, created))
                after_cleanup["records"][index]["present"] = False
        with TemporaryDirectory() as folder:
            paths = [Path(folder) / f"{index}.json" for index in range(5)]
            for path, document in zip(paths, (before, after, before_cleanup, after_cleanup, created)):
                path.write_text(json.dumps(document), encoding="utf-8")
            comparison_only = [sys.executable, str(Path(baseline.__file__)), str(paths[0]), str(paths[1])]
            command = comparison_only + ["--cleanup-before", str(paths[2]), "--cleanup-after", str(paths[3]),
                                         "--created-records", str(paths[4])]
            for stage, document, hour in (("before", before, "19"), ("after", after, "20")):
                csv_path, source_path = Path(folder) / f"{stage}.csv", Path(folder) / f"{stage}-source.json"
                write_sample(csv_path, source_path, document, hour, "59")
                monitor = Path(folder) / f"hangfire-{stage}.json"
                write_hangfire(monitor, document, f"2026-12-04T{hour}:59:55+08:00")
                command.extend((f"--f11-{stage}-csv", str(csv_path), f"--f11-{stage}-source", str(source_path),
                                f"--hangfire-{stage}-source", str(monitor)))
            result = subprocess.run(command, capture_output=True, text=True, timeout=20)
            self.assertEqual(1, result.returncode)
            self.assertEqual(["new_importjob"], json.loads(result.stdout)["residualEntityTypes"])
            after_cleanup["records"][2]["present"] = False
            paths[3].write_text(json.dumps(after_cleanup), encoding="utf-8")
            result = subprocess.run(command, capture_output=True, text=True, timeout=20, check=True)
            self.assertEqual(sha256(paths[3].read_bytes()).hexdigest().upper(),
                             json.loads(result.stdout)["cleanupAfterSha256"])
            for proof, path in ((before, paths[0]), (after, paths[1])):
                proof["tenants"]["g001"]["roles"] = 1
                path.write_text(json.dumps(proof), encoding="utf-8")
            self.assertEqual(0, subprocess.run(comparison_only, capture_output=True, timeout=20).returncode)
            self.assertEqual(2, subprocess.run(command, capture_output=True, timeout=20).returncode)
            before["tenants"]["g001"]["roles"] = 0
            paths[0].write_text(json.dumps(before), encoding="utf-8")
            result = subprocess.run(command, capture_output=True, text=True, timeout=20)
            self.assertEqual(1, result.returncode)
            self.assertEqual(["tenant.g001.roles"], json.loads(result.stdout)["differentCounters"])
            after["tenants"]["g001"]["roles"] = 0
        after_cleanup["records"][2]["tenantCode"] = "g002"
        with self.assertRaises(ValueError):
            baseline.compare_cleanup(before, after, before_cleanup, after_cleanup, created)
        after_cleanup["records"].pop()
        with self.assertRaises(ValueError):
            baseline.compare_cleanup(before, after, before_cleanup, after_cleanup, created)

    def test_cleanup_cli_requires_all_created_identities(self):
        """清理前後若同時漏掉一筆建立清冊的節點，計數仍相等也須拒絕。"""
        before, after = fixture()
        owners = {"g001": "df4b6959-be45-4ac9-9535-9023fa25f65a",
                  "g002": "df4b6959-be45-4ac9-9535-9023fa25f65c"}
        node = dict(entity="new_pastoralnode", id="df4b6959-be45-4ac9-9535-9023fa25f65b",
                    tenantCode="g001")
        created = {key: before[key] for key in ("runId", "organization", "organizationId")}
        created.update(capturedAt="2026-12-04T20:20:00+08:00", tenants=owners,
                       records=[dict(entity="account", id=identifier, tenantCode=code)
                                for code, identifier in owners.items()] + [node])
        prior = deepcopy(created)
        prior.update(capturedAt="2026-12-04T20:30:00+08:00",
                     records=[dict(row, present=True) for row in created["records"]])
        current = deepcopy(prior)
        current.update(capturedAt="2026-12-04T20:55:00+08:00",
                       records=[dict(row, present=False) for row in prior["records"]])
        with TemporaryDirectory() as folder:
            paths = [Path(folder) / f"{index}.json" for index in range(5)]
            for path, document in zip(paths, (before, after, prior, current, created)):
                path.write_text(json.dumps(document), encoding="utf-8")
            command = [sys.executable, str(Path(baseline.__file__)), str(paths[0]), str(paths[1]),
                       "--cleanup-before", str(paths[2]), "--cleanup-after", str(paths[3])]
            self.assertEqual(2, subprocess.run(command, capture_output=True, timeout=20).returncode)
            command.extend(("--created-records", str(paths[4])))
            rejected = subprocess.run(command, capture_output=True, timeout=20)
            self.assertEqual(2, rejected.returncode)
            self.assertEqual(b"", rejected.stdout)
            # 數值、主鍵與來源均完整時，清理後的 F11 時窗仍須晚於逐筆讀回。
            sample_paths = {
                stage: (Path(folder) / f"{stage}.csv", Path(folder) / f"{stage}-source.json")
                for stage in ("before", "after")
            }
            write_sample(*sample_paths["before"], before, "19", "59")
            write_sample(*sample_paths["after"], after, "20", "59")
            csv_options = [option for stage, (csv_path, _) in sample_paths.items()
                           for option in (f"--f11-{stage}-csv", str(csv_path))]
            rejected = subprocess.run(command + csv_options, capture_output=True, timeout=20)
            self.assertEqual(2, rejected.returncode)
            self.assertEqual(b"", rejected.stdout)
            command += csv_options
            for stage, (_, source_path) in sample_paths.items():
                command.extend((f"--f11-{stage}-source", str(source_path)))
            missing_monitor = subprocess.run(command, capture_output=True, timeout=20)
            self.assertEqual(2, missing_monitor.returncode)
            self.assertEqual(b"", missing_monitor.stdout)
            hangfire_before = Path(folder) / "hangfire-before.json"
            hangfire_after = Path(folder) / "hangfire-after.json"
            write_hangfire(hangfire_before, before, "2026-12-04T19:59:55+08:00")
            write_hangfire(hangfire_after, after, "2026-12-04T20:59:58+08:00")
            command.extend(("--hangfire-before-source", str(hangfire_before),
                            "--hangfire-after-source", str(hangfire_after)))
            cases = (("54", "20:55:00", 2), ("59", "20:59:54", 2), ("59", "20:55:00", 0))
            for minute, cleanup_time, expected_exit in cases:
                with self.subTest(after_minute=minute, cleanup_time=cleanup_time):
                    current["capturedAt"] = f"2026-12-04T{cleanup_time}+08:00"
                    paths[3].write_text(json.dumps(current), encoding="utf-8")
                    write_sample(*sample_paths["after"], after, "20", minute)
                    run = subprocess.run(command, capture_output=True, timeout=20)
                    self.assertEqual(expected_exit, run.returncode, run.stderr or run.stdout)
                    if expected_exit == 0:
                        receipt = json.loads(run.stdout)
                        self.assertEqual(sha256(paths[4].read_bytes()).hexdigest().upper(),
                                         receipt["createdRecordsSha256"])
                        self.assertEqual(sha256(hangfire_before.read_bytes()).hexdigest().upper(),
                                         receipt["hangfireBeforeSourceSha256"])
                        self.assertEqual(sha256(hangfire_after.read_bytes()).hexdigest().upper(),
                                         receipt["hangfireAfterSourceSha256"])
            write_hangfire(hangfire_after, after, "2026-12-04T20:55:00+08:00")
            too_early = subprocess.run(command, capture_output=True, timeout=20)
            self.assertEqual(2, too_early.returncode)
            self.assertEqual(b"", too_early.stdout)
            hangfire_after.write_bytes(hangfire_before.read_bytes())
            reused = subprocess.run(command, capture_output=True, timeout=20)
            self.assertEqual(2, reused.returncode)
            self.assertEqual(b"", reused.stdout)
            write_hangfire(hangfire_after, after, "2026-12-04T20:59:58+08:00")
            for path, document in zip(paths[2:4], (prior, current)):
                document["records"].pop()
                path.write_text(json.dumps(document), encoding="utf-8")
            self.assertEqual(2, subprocess.run(command, capture_output=True, timeout=20).returncode)



    def test_f11_csv_requires_two_matching_absolute_series(self):
        """以取樣工具的 CSV 格式驗證穩定計數並拒絕缺列、累計值及轉錄錯值。"""
        with TemporaryDirectory() as folder:
            path = Path(folder) / "f11.csv"
            header = "Timestamp,Provider,Counter Name,Counter Type,Mean/Increment\r\n"
            rows = [
                f"12/05/2026 22:59:{second},SpeechMessage.Hosting,{metric},Metric,{count}\r\n"
                for second in (25, 26)
                for metric, count in (("webhook.queue.depth.current", 0), ("dataverse.leases.active.current", 1))
            ]
            source = header + "".join(rows)
            path.write_bytes(source.encode("utf-8"))
            before, _ = fixture()
            self.assertEqual(sha256(path.read_bytes()).hexdigest(),
                             baseline.verify_f11_csv(path, before["host"]))
            variants = (
                header,
                header + "".join(rows[:-1]),
                header + rows[0] + rows[0] + "".join(rows[1:]),
                source.replace("SpeechMessage.Hosting", "System.Runtime", 1),
                source.replace("dataverse.leases.active.current", "dataverse.leases.active", 1),
                source.replace(",Metric,1", ",Rate,1", 1),
                source.replace(",Metric,1", ",Metric,NaN", 1),
                source.replace(",Metric,1", ",Metric,2", 1),
                source.replace(",Metric,1", ",Metric,-1", 1),
                source.replace("22:59:25", "garbled", 1),
            )
            for malformed in variants:
                with self.subTest(malformed=malformed), self.assertRaises(ValueError):
                    path.write_bytes(malformed.encode("utf-8"))
                    baseline.verify_f11_csv(path, before["host"])

    def test_f11_csv_cli_binds_both_original_hashes(self):
        """雙檔診斷可核對原始 CSV 雜湊，單檔正式首寫須另有來源回執。"""
        with TemporaryDirectory() as folder:
            root = Path(folder)
            before, after = fixture()
            prior, current = root / "before.json", root / "after.json"
            prior.write_text(json.dumps(before), encoding="utf-8")
            current.write_text(json.dumps(after), encoding="utf-8")
            header = "Timestamp,Provider,Counter Name,Counter Type,Mean/Increment\n"
            samples = (
                ("12/05/2026 22:59:25", "12/05/2026 22:59:26"),
                ("12/05/2026 23:59:25", "12/05/2026 23:59:26"),
            )
            csv_paths = root / "before.csv", root / "after.csv"
            for target, times in zip(csv_paths, samples):
                rows = (
                    f"{stamp},SpeechMessage.Hosting,{metric},Metric,{count}\n"
                    for stamp in times
                    for metric, count in (("webhook.queue.depth.current", 0), ("dataverse.leases.active.current", 1))
                )
                target.write_bytes((header + "".join(rows)).encode("utf-8"))
            command = [sys.executable, str(Path(baseline.__file__)), str(prior)]
            earlier = ["--f11-before-csv", str(csv_paths[0])]
            later = ["--f11-after-csv", str(csv_paths[1])]
            first = subprocess.run(command + ["--first-write-baseline"] + earlier,
                                   capture_output=True, timeout=20)
            self.assertEqual(2, first.returncode)
            self.assertEqual(b"", first.stdout)
            self.assertEqual(2, subprocess.run(command + [str(current)] + earlier,
                                              capture_output=True, timeout=20).returncode)
            result = subprocess.run(command + [str(current)] + earlier + later,
                                    capture_output=True, text=True, timeout=20, check=True)
            self.assertEqual(sha256(csv_paths[1].read_bytes()).hexdigest().upper(),
                             json.loads(result.stdout)["f11AfterCsvSha256"])
            csv_paths[1].write_bytes(csv_paths[0].read_bytes())
            self.assertEqual(2, subprocess.run(command + [str(current)] + earlier + later,
                                              capture_output=True, timeout=20).returncode)

    def test_f11_source_rejects_other_worker_and_out_of_window_samples(self):
        """同值 CSV 交錯程序、部署、回合或取樣時窗，也須由正式首寫命令拒絕。"""
        with TemporaryDirectory() as folder:
            root = Path(folder)
            before, _ = fixture()
            sample_path, csv_path, source_path = (root / name for name in ("before.json", "f11.csv", "source.json"))
            sample_path.write_text(json.dumps(before), encoding="utf-8")
            header = "Timestamp,Provider,Counter Name,Counter Type,Mean/Increment\n"
            rows = (
                f"12/04/2026 19:59:{seconds},SpeechMessage.Hosting,{metric},Metric,{value}\n"
                for seconds in ("55", "56")
                for metric, value in (("webhook.queue.depth.current", 0), ("dataverse.leases.active.current", 1))
            )
            csv_path.write_bytes((header + "".join(rows)).encode("utf-8"))
            source = dict(machine="D365APP01", site="GoodShepherd2Test", runId=before["runId"],
                          deploymentSha=before["deploymentSha"], collectorVersion="10.0.750501", exitCode=0,
                          startedAt="2026-12-04T19:59:54.500+08:00", endedAt="2026-12-04T19:59:57+08:00",
                          workerBefore=deepcopy(before["workerProcess"]),
                          workerAfter=dict(pid=6420, startedAt="2026-12-04T11:58:00+00:00"),
                          csvSha256=sha256(csv_path.read_bytes()).hexdigest().upper())
            monitor = root / "hangfire.json"
            write_hangfire(monitor, before, "2026-12-04T19:59:55+08:00")
            command = [sys.executable, "-B", str(Path(baseline.__file__)), str(sample_path),
                       "--first-write-baseline", "--f11-before-csv", str(csv_path),
                       "--f11-before-source", str(source_path), "--hangfire-before-source", str(monitor)]
            source_path.write_text(json.dumps(source), encoding="utf-8")
            result = subprocess.run(command, capture_output=True, text=True, timeout=20)
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertEqual(sha256(source_path.read_bytes()).hexdigest().upper(),
                             json.loads(result.stdout)["f11BeforeSourceSha256"])
            variants = (
                dict(workerAfter=dict(pid=6432, startedAt="2026-12-04T11:58:00+00:00")),
                dict(workerAfter=dict(pid=6420, startedAt="2026-12-04T11:59:00+00:00")),
                dict(deploymentSha="b" * 40),
                dict(runId="df4b6959-be45-4ac9-9535-9023fa25f65a"),
                dict(startedAt="2026-12-04T19:59:56+08:00"),
                dict(endedAt="2026-12-04T20:01:00+08:00"),
                dict(csvSha256="A" * 64),
                dict(exitCode=True),
                dict(exitCode=1),
            )
            for changes in variants:
                with self.subTest(changes=changes):
                    source_path.write_text(json.dumps(source | changes), encoding="utf-8")
                    self.assertEqual(2, subprocess.run(command, capture_output=True, timeout=20).returncode)
            without_csv = command[:5] + command[7:]
            self.assertEqual(2, subprocess.run(without_csv, capture_output=True, timeout=20).returncode)

    def test_f11_source_pair_rejects_old_capture_even_if_csv_is_distinct(self):
        """清理後 CSV 與雜湊都不同，來源早於首寫基線時仍拒絕；遺漏任一來源回執也拒絕。"""
        with TemporaryDirectory() as folder:
            root = Path(folder)
            before, after = fixture()
            arguments = []
            evidence = []
            for label, document, hour, minute in (("before", before, "19", "59"), ("after", after, "20", "59")):
                sample_path = root / f"{label}.json"
                sample_path.write_text(json.dumps(document), encoding="utf-8")
                csv_path = root / f"{label}.csv"
                source_path = root / f"{label}-source.json"
                arguments.append(str(sample_path))
                evidence.extend((f"--f11-{label}-csv", str(csv_path), f"--f11-{label}-source", str(source_path)))
                write_sample(csv_path, source_path, document, hour, minute)

            command = [sys.executable, "-B", str(Path(baseline.__file__)), *arguments, *evidence]
            result = subprocess.run(command, capture_output=True, text=True, timeout=20, check=True)
            self.assertEqual(sha256(source_path.read_bytes()).hexdigest().upper(),
                             json.loads(result.stdout)["f11AfterSourceSha256"])
            self.assertEqual(2, subprocess.run(command[:-2], capture_output=True, timeout=20).returncode)
            write_sample(csv_path, source_path, after, "19", "58")
            self.assertEqual(2, subprocess.run(command, capture_output=True, timeout=20).returncode)

    def test_cli_hashes_and_rejects_duplicate_receipt_keys(self):
        """實際命令保留原始位元組雜湊，重複鍵或殘留連線各有明確退出碼。"""
        before, after = fixture()
        with TemporaryDirectory() as folder:
            before_file = Path(folder) / "before.json"
            after_file = Path(folder) / "after.json"
            before_file.write_text(json.dumps(before), encoding="utf-8")
            after_file.write_text(json.dumps(after), encoding="utf-8")
            command = [sys.executable, str(Path(baseline.__file__)), str(before_file), str(after_file)]
            result = subprocess.run(command, capture_output=True, text=True, timeout=20, check=True)
            self.assertEqual(sha256(before_file.read_bytes()).hexdigest().upper(),
                             json.loads(result.stdout)["beforeSha256"])
            after["host"]["activeConnections"] = 2
            after_file.write_text(json.dumps(after), encoding="utf-8")
            self.assertEqual(1, subprocess.run(command, capture_output=True, timeout=20).returncode)
            after_file.write_text('{"runId":"duplicate",' + json.dumps(after)[1:], encoding="utf-8")
            self.assertEqual(2, subprocess.run(command, capture_output=True, timeout=20).returncode)


if __name__ == "__main__":
    unittest.main()
