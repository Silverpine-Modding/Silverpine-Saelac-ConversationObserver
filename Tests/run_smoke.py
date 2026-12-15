"""Exercise real Silverpine UI and group turns, with isolated saves and offline model replies."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time

project = Path(__file__).resolve().parents[1]
root = project.parents[1]
output = Path("bin/Release/netstandard2.1")
isolation = project.parent / "QuitToMainMenu/Tests/Isolation"


def exercise(folder, impersonation, instant=False):
    for name in ("Silverpine.exe", "UnityPlayer.dll", "doorstop_config.ini", "winhttp.dll"):
        shutil.copy2(root / name, folder)
    for name in ("MonoBleedingEdge", "Silverpine_Data/Managed", "Silverpine_Data/Resources",
                 "Silverpine_Data/Plugins", "BepInEx/core"):
        shutil.copytree(root / name, folder / name)
    for asset in (root / "Silverpine_Data").iterdir():
        if asset.is_file():
            target = folder / "Silverpine_Data" / asset.name
            try:
                os.link(asset, target)
            except OSError:
                shutil.copy2(asset, target)
    (folder / "Silverpine_Data/StreamingAssets").mkdir()
    (folder / "quit-to-menu-test.instance").touch()
    (folder / "observer-test.instance").touch()
    plugins = folder / "BepInEx/plugins"
    patchers = folder / "BepInEx/patchers"
    plugins.mkdir()
    patchers.mkdir()
    shutil.copy2(isolation / output / "QuitToMenuTestIsolation.dll", patchers)
    for name in ("ModdingTools.dll", "Newtonsoft.Json.dll"):
        shutil.copy2(root / "BepInEx/plugins/ModdingTools" / name, plugins)
    shutil.copy2(project / output / "ConversationObserver.dll", plugins)
    shutil.copy2(project / "Tests" / output / "ConversationObserver.Checks.dll", plugins)
    if impersonation:
        shutil.copy2(root / "BepInEx/plugins/SaltDialogueImpersonator.dll", plugins)
        (folder / "test-actor").touch()
    if instant:
        shutil.copy2(root / "BepInEx/patchers/InstantDialoguePatcher.dll", patchers)

    result = folder / "result.txt"
    log = folder / "unity.log"
    args = [folder / "Silverpine.exe", "-batchmode", "-screen-width", "960",
            "-screen-height", "640", "-logFile", log]
    with subprocess.Popen(args, cwd=folder, creationflags=subprocess.CREATE_NO_WINDOW) as game:
        try:
            until = time.monotonic() + 100
            while game.poll() is None and not result.exists() and time.monotonic() < until:
                time.sleep(0.2)
        finally:
            if game.poll() is None:
                game.kill()
            game.wait()
    report = result.read_text(encoding="utf-8-sig") if result.exists() else "No result"
    bep = folder / "BepInEx/LogOutput.log"
    if not report.startswith("PASS ") or not bep.exists() or "[Error" in bep.read_text(errors="replace"):
        for path in (log, bep, folder / "progress.txt"):
            if path.exists():
                print(path.read_text(encoding="utf-8", errors="replace")[-3200:])
        raise RuntimeError(report if not report.startswith("PASS ") else "Check plugin errors")
    print(f"Impersonator = {impersonation}, Instant Dialogue = {instant} | {report}", flush=True)


if __name__ == "__main__":
    for path in (project / "ConversationObserver.csproj", project / "Tests/Checks.csproj",
                 isolation / "Isolation.csproj"):
        subprocess.run(["dotnet", "build", path, "-c", "Release", "--nologo", "-v:q",
                        "-p:NuGetAudit=false", "-p:UseSharedCompilation=false"]
                       + (["--no-restore"] if "--no-restore" in sys.argv else []), check=True)
    artifacts = root / "artifacts"
    artifacts.mkdir(exist_ok=True)
    modes = [(False, False)]
    if "--with-impersonator" in sys.argv:
        modes.extend([(True, False), (True, True)])
    for actors, instant in modes:
        with tempfile.TemporaryDirectory(prefix="Observer-", dir=artifacts) as tmp:
            exercise(Path(tmp), actors, instant)
