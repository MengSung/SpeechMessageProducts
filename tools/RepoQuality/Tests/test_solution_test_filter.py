"""檔案整體說明

目的與定位：用暫存空方案與僅列舉測試的部署專案驗證 dotnet test 真實 VSTest 入口，同一組參數走與產品方案相同的 MSBuild solution target。逐項移除核定排除條件或插入覆寫，斷言子程序拒絕並帶固定錯誤代碼。
測試範圍：空方案沒有產品或外部連線；部署專案一律只列舉，即使守門失效也不執行測試本文。驗證退出碼、固定診斷及定向選擇，保留核定 LiveGS2 工作包。
生命週期：每次進程由 unittest 直接擁有，限時結束。TemporaryDirectory 持有唯一合成輸入，完成或例外後都回收，無共享組態、秘密或產品資料。
"""

import pathlib
import re
import shutil
import subprocess
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[3]
TARGETS = ROOT / "Directory.Solution.targets"
DEPLOYMENT = ROOT / "SpeechMessage.Dynamics.Deployment.Tests/SpeechMessage.Dynamics.Deployment.Tests.csproj"
PLAN = ROOT / "文件/規劃設計書/產品規劃書/好牧人2.0/實作計畫-好牧人2.0-1.0/02_三條線操作說明.md"


class SolutionTestFilterTests(unittest.TestCase):
    """確認一般與實機選擇在啟動入口得到核定行為。"""

    def setUp(self):
        """建空方案，覆製 repository target，讓 red 測試也可執行。"""
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = pathlib.Path(temp.name)
        self.solution = self.root / "SpeechMessageProducts.sln"
        self.solution.write_text(
            "Microsoft Visual Studio Solution File, Format Version 12.00\nGlobal\nEndGlobal\n",
            encoding="utf-8",
        )
        if TARGETS.is_file():
            shutil.copyfile(TARGETS, self.root / TARGETS.name)
        self.filter = re.search(
            r'dotnet test .* -c Release --filter "(Category!=[^"]+)"',
            PLAN.read_text(encoding="utf-8-sig"),
        ).group(1)

    def run_filter(self, *arguments, project=None):
        """命令只列舉，不執行本文。逾時時 subprocess 回收直接擁有的進程。"""
        return subprocess.run(
            ["dotnet", "test", str(project or self.solution), "--no-build", "--list-tests", *arguments],
            cwd=self.root,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=45,
            check=False,
        )

    def test_all_required_categories_are_excluded(self):
        """逐項移除排除項，並驗遺漏及 OR 擴張，各回非零與固定診斷。"""
        conditions = self.filter.split("&")
        for arguments in [(), ("--filter", self.filter + "|Category=P7Live")] + [
            ("--filter", "&".join(item for item in conditions if item != missing))
            for missing in conditions
        ]:
            with self.subTest(arguments=arguments):
                result = self.run_filter(*arguments)
                self.assertNotEqual(0, result.returncode)
                self.assertIn("GS2TEST001", result.stdout)

    def test_deployment_project_refuses_misnamed_and_incomplete_filters(self):
        """重播誤用 TestCategory、缺一類、單獨定向及覆寫；守門須先於測試派送。"""
        for value in (self.filter.replace("Category", "TestCategory"),
                      self.filter.replace("&Category!=Live3P", ""),
                      "FullyQualifiedName~SchemaAddOnlyScopeTests",
                      self.filter + "|Category=Live3P"):
            with self.subTest(value=value):
                result = self.run_filter("--filter", value, project=DEPLOYMENT)
                self.assertNotEqual(0, result.returncode)
                self.assertIn("GS2TEST002", result.stdout)
        result = self.run_filter("--filter", self.filter, "--", "RunConfiguration.TestCaseFilter=Category=Live3P",
                                 project=DEPLOYMENT)
        self.assertNotEqual(0, result.returncode)
        self.assertIn("GS2TEST002", result.stdout)
        settings = self.root / "override.runsettings"
        settings.write_text("<RunSettings><RunConfiguration><TestCaseFilter>Category=Live3P</TestCaseFilter>"
                            "</RunConfiguration></RunSettings>", encoding="utf-8")
        result = self.run_filter("--filter", self.filter, "--settings", str(settings), project=DEPLOYMENT)
        self.assertNotEqual(0, result.returncode)
        self.assertIn("GS2TEST002", result.stdout)

    def test_deployment_project_admits_scoped_offline_and_readback_selection(self):
        """只列舉單一合成案例或單一工作包，確保新版守門保留正式可用入口。"""
        for value in ("FullyQualifiedName~SchemaAddOnlyScopeTests&" + self.filter,
                      "Category=LiveGS2&Kind=D365Readback&WP=G3-0"):
            with self.subTest(value=value):
                result = self.run_filter("--filter", value, project=DEPLOYMENT)
                self.assertEqual(0, result.returncode, result.stdout)
                self.assertNotIn("GS2TEST002", result.stdout)

    def test_plan_offline_and_explicit_package_filters_are_allowed(self):
        """保留 02 §4 的離線模式和只含單一工作包的 LiveGS2 模式。"""
        for value in (self.filter, "Category=LiveGS2&WP=G3-0"):
            with self.subTest(value=value):
                result = self.run_filter("--filter", value)
                self.assertEqual(0, result.returncode, result.stdout)

    def test_runsettings_filter_override_is_rejected(self):
        """額外 runsettings 參數不能換成會選取舊實機的篩選。"""
        result = self.run_filter("--filter", self.filter, "--", "RunConfiguration.TestCaseFilter=Category=P7Live")
        self.assertNotEqual(0, result.returncode)
        self.assertIn("GS2TEST001", result.stdout)


if __name__ == "__main__":
    unittest.main()
