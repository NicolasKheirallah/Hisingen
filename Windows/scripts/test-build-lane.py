#!/usr/bin/env python3
"""Exercise the PowerShell Windows build lane with a temporary lock path."""

import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import unittest


ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "Windows/scripts/build-lane.ps1"
POWERSHELL = shutil.which("pwsh") or shutil.which("powershell")


@unittest.skipUnless(POWERSHELL, "PowerShell is required for the Windows build-lane check")
class WindowsBuildLaneTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="hisingen-windows-lane-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.lock = self.root / "lane.lock"
        self.owner = Path(f"{self.lock}.owner")
        self.environment = {**os.environ, "HISINGEN_WINDOWS_BUILD_LANE_PATH": str(self.lock)}

    def lane(self, *arguments, timeout=30):
        return subprocess.run(
            [POWERSHELL, "-NoProfile", "-File", str(SCRIPT), *arguments],
            capture_output=True,
            text=True,
            env=self.environment,
            timeout=timeout,
        )

    @staticmethod
    def python_lane(code, wait=0):
        def quoted(value):
            return "'" + str(value).replace("'", "''") + "'"

        invocation = (
            f"& {quoted(SCRIPT)} -Command {quoted(sys.executable)} "
            f"-CommandArguments @('-c', {quoted(code)}) -WaitSeconds {wait}"
        )
        return [POWERSHELL, "-NoProfile", "-Command", invocation]

    def test_status_records_owner_and_waiter_retries_after_release(self):
        self.assertIn("free", self.lane("-Status").stdout)
        holder = subprocess.Popen(
            self.python_lane("import time; time.sleep(12)", wait=20),
            env=self.environment,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
        )
        self.addCleanup(self._finish, holder)
        for _ in range(100):
            if self.owner.exists() and "childPid=starting" not in self.owner.read_text(encoding="utf-8"):
                break
            if holder.poll() is not None:
                stdout, stderr = holder.communicate()
                self.fail(f"holder exited before recording the child ({holder.returncode}): {stdout}{stderr}")
            time.sleep(0.05)
        else:
            self.fail("build lane did not record its child process")

        self.assertIsNone(holder.poll(), "holder command ended before the status check")
        self.assertTrue(self.owner.exists(), "holder did not retain its owner record")
        status = self.lane("-Status")
        self.assertEqual(status.returncode, 0, status.stderr)
        self.assertIn("live claim", status.stdout)
        self.assertIn("childPid=", status.stdout)
        waiter = subprocess.run(
            self.python_lane("import sys; sys.exit(0)", wait=25),
            capture_output=True, text=True, env=self.environment, timeout=30
        )
        self.assertEqual(waiter.returncode, 0, waiter.stdout + waiter.stderr)
        self.assertEqual(holder.wait(timeout=20), 0)
        holder.communicate()
        self.assertIn("free", self.lane("-Status").stdout)

    def test_unknown_owner_is_not_reclaimed(self):
        self.owner.write_text("manual claim without process metadata\n", encoding="utf-8")
        status = self.lane("-Status")
        self.assertIn("unknown claim", status.stdout)
        result = self.lane("-Command", "cmd.exe", "-CommandArguments", "/c exit 0")
        self.assertEqual(result.returncode, 75, result.stdout + result.stderr)
        self.assertTrue(self.owner.exists())

    def test_unstartable_command_releases_the_claim(self):
        result = self.lane("-Command", str(self.root / "missing-dotnet.exe"))
        self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
        self.assertNotIn("cannot be retrieved", result.stderr)
        self.assertFalse(self.owner.exists())
        self.assertIn("free", self.lane("-Status").stdout)

    @staticmethod
    def _finish(process):
        if process.poll() is None:
            process.kill()
        process.wait(timeout=10)
        process.communicate()


if __name__ == "__main__":
    unittest.main(verbosity=2)
