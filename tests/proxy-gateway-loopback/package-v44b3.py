"""Build and independently verify one fresh experimental candidate offline."""
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import subprocess
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[2]
OLD_ZIP = ROOT / "artifacts/AegisBrowser-V44A2-development-20261130-r4.zip"
OLD_HASH = "E7BE605A1352674559C6AD906365F5BDF3EED779E4AEFBEA04DE4C510B508ECC"


def digest(path):
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest().upper()


def sources():
    paths = []
    for folder in ("AegisBrowser", "AegisBrowser.Core", "AegisBrowser.GatewayDev"):
        paths.extend(p for p in (ROOT / folder).rglob("*")
                     if p.is_file() and not {"bin", "obj"}.intersection(p.relative_to(ROOT).parts)
                     and p.suffix.lower() in {".cs", ".csproj", ".resx", ".html"})
    paths.append(ROOT / "scripts/webview2-v42/storage-probe.js")
    paths.extend(ROOT / p for p in (
        "tests/containment/WfpV44bDenyOnlyPolicy.hpp",
        "tests/containment/WfpSupervisorPolicy.hpp",
        "tests/containment/WfpProcessSupervisor.cpp",
        "tests/containment/WfpTestProcess.hpp",
        "tests/containment/WfpSupervisorGate.hpp",
        "tests/containment/WfpDecisionObserver.cpp",
        "tests/containment/WfpV44b3Controller.cpp",
        "tests/containment/WfpV44b3Fixture.cpp",
        "tests/containment/WfpV44b3FixtureLaunch.hpp",
        "tests/containment/WfpV44b3LauncherCheck.cpp",
        "tests/network-enforcement-mock/EXECUTION-EVIDENCE.md",
        "tests/enforcement-journal/Program.cs",
        "tests/journaled-research-backend/Program.cs",
        "tests/enforcement-journal-path/Program.cs",
        "tests/webview2-v4-lifecycle/Program.cs",
        "tests/webview2-v42-storage-helper/Program.cs",
        "tests/webview2-v42/storage-probe.test.cjs",
        "tests/proxy-two-profile-auth/Program.cs",
        "tests/webview2-v44b-auth-ipc/Program.cs",
        "tests/webview2-v44b-auth-ipc/EVIDENCE.md",
        "tests/proxy-gateway-loopback/Program.cs",
        "tests/proxy-gateway-loopback/README.md",
        "AegisBrowser.GatewayDev/README.md",
        "docs/security/webview2-v44b2-functional-observations.md",
        "docs/security/webview2-v44b2-native-build.md",
        "docs/security/webview2-v44b2-ownership-journal.md",
        "docs/security/webview2-v44b3-native-controller.md",
        "docs/security/webview2-v44b3-native-fixture.md",
        "docs/security/webview2-v44b3-journal-path.md",
        "docs/security/webview2-v44b3-native-review.md",
        "docs/security/webview2-v44b3-activation-request.md",
        "docs/security/webview2-v44b3-two-profile-auth.md",
        "docs/security/webview2-v44b3-storage-investigation.md",
        "docs/security/webview2-v44b3-launcher-primitive.md",
        "docs/security/webview2-v44b-network-enforcement.md",
        "docs/security/webview2-v44b-wfp-native-research.md",
        "docs/security/webview2-v44b-application-control-investigation.md"))
    paths.extend(p for p in (ROOT / "global.json", ROOT / "Directory.Build.props", ROOT / "Directory.Build.targets") if p.is_file())
    return {p.relative_to(ROOT).as_posix(): {"size": p.stat().st_size, "sha256": digest(p)} for p in sorted(paths)}


def main():
    if len(sys.argv) != 2 or not sys.argv[1].isalnum():
        raise SystemExit("Supply one fresh alphanumeric candidate identifier.")
    ident = sys.argv[1]
    output = ROOT / "artifacts" / ("webview2-v44b3-development-" + ident)
    archive = ROOT / "artifacts" / ("AegisBrowser-V44B3-development-" + ident + ".zip")
    if output.exists() or archive.exists():
        raise SystemExit("Refusing to overwrite candidate evidence.")
    if digest(OLD_ZIP) != OLD_HASH:
        raise SystemExit("Prior candidate license source hash mismatch.")
    native_sources = {
        "tests/containment/WfpV44b3Controller.cpp": "0361CEE0F0EA9A8A1EB41D1C5E3EDD22E373A5C2E9DA252209103E813A13FC26",
        "tests/containment/WfpV44b3Fixture.cpp": "556F1E8E299DEE93E011EAAC7D3E7E8D15352DE7F2C212D0A55BBD542460D042",
        "tests/containment/WfpV44bDenyOnlyPolicy.hpp": "99899420681FC092CF7C623D5F8A2405592DB0C139D0C4B4D5B076D331716BA0",
        "tests/containment/WfpSupervisorPolicy.hpp": "5975D93AC09AEB84CCC6ABA56B3A415659011F9D941F7B50CB37FCB0F287C505",
        "tests/containment/WfpV44b3FixtureLaunch.hpp": "FDF38B3238C5F10905EC74C06A24DD6076665B9A3CD673461FA698187AA6FDCB",
        "tests/containment/WfpV44b3LauncherCheck.cpp": "F280E71757AB9518E04A79A79AE6BB4B935FBB2BC58E9834F8225CE895814CA3",
        "tests/containment/WfpTestProcess.hpp": "36A8C5CD5865BBEA0AF59E9ED58B52393392880F20D907F54DCE0D0E7ED97BE7",
    }
    for source, expected in native_sources.items():
        if digest(ROOT / source) != expected:
            raise SystemExit("Reviewed native source changed: " + source)
    before = sources()
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    env = os.environ.copy()
    env.update(DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_GENERATE_ASPNET_CERTIFICATE="false",
               DOTNET_ADD_GLOBAL_TOOLS_TO_PATH="false", DOTNET_CLI_HOME=str(ROOT / "artifacts/webview2-v4-cli"))
    sdk = subprocess.check_output(["dotnet", "--version"], cwd=ROOT, text=True, env=env).strip()
    output.mkdir()
    app = output / "app"
    command = ["dotnet", "build", "AegisBrowser/AegisBrowser.csproj", "-c", "Release", "--no-restore", "-o", str(app)]
    subprocess.run(command, cwd=ROOT, env=env, check=True)
    subprocess.run(["dotnet", "build", "AegisBrowser.GatewayDev/AegisBrowser.GatewayDev.csproj",
                    "-c", "Release", "--no-restore", "-o", str(app / "research/GatewayDev")],
                   cwd=ROOT, env=env, check=True)
    if sources() != before:
        raise SystemExit("Source changed while building; retain this incomplete output and use a new candidate identifier.")
    with zipfile.ZipFile(OLD_ZIP) as prior:
        entries = [entry for entry in prior.infolist() if entry.filename.startswith("third-party-licenses/") and not entry.is_dir()]
        if not entries:
            raise SystemExit("No licenses in the verified source archive.")
        for entry in entries:
            name = PurePosixPath(entry.filename)
            if name.is_absolute() or ".." in name.parts or "\\" in entry.filename:
                raise SystemExit("Unsafe prior license path.")
            target = app.joinpath(*name.parts)
            target.parent.mkdir(parents=True, exist_ok=True)
            with target.open("xb") as f:
                f.write(prior.read(entry))
    (app / "V44B3-DEVELOPMENT-README.txt").write_text(
        "Development-only; not production qualified. Protected profiles remain blocked.\n"
        "OS network enforcement and an enforceable kill switch are NOT implemented.\n"
        "Native research supervisor was compiled and self-tested only; activation requires separate authorization.\n"
        "Native fixed-plan controller has no installation or rollback command; real experiment is BLOCKED.\n"
        "Launcher check does not launch a child or prove crash-safe ownership.\n"
        "The controller and fixture are in research/native; supporting records are in research/docs/security.\n"
        "The separate GatewayDev helper is experimental, not a qualified protected gateway.\n"
        "Use only fresh synthetic profiles and authorized loopback fixtures.\n"
        "Explicit MainForm selector: AegisBrowser.exe --engine=webview2-main --qualification-profile=<fresh GUID>\n"
        "The experimental proxy fixture also requires test-owned loopback ports supplied by the observer.\n"
        "Do not use external sites, personal profiles, or infer containment from a health response.\n"
        "Requires Windows x64, compatible WebView2 Runtime and .NET 10 Windows Desktop runtime.\n",
        encoding="utf-8")
    for source in ("tests/containment/WfpV44bDenyOnlyPolicy.hpp",
                   "tests/containment/WfpSupervisorPolicy.hpp",
                   "tests/containment/WfpProcessSupervisor.cpp",
                   "tests/containment/WfpTestProcess.hpp",
                   "tests/containment/WfpSupervisorGate.hpp",
                   "tests/containment/WfpDecisionObserver.cpp",
                   "tests/containment/WfpV44b3Controller.cpp",
                   "tests/containment/WfpV44b3Fixture.cpp",
                   "tests/containment/WfpV44b3FixtureLaunch.hpp",
                   "tests/containment/WfpV44b3LauncherCheck.cpp",
                   "tests/network-enforcement-mock/EXECUTION-EVIDENCE.md",
                   "tests/enforcement-journal/Program.cs",
                   "tests/journaled-research-backend/Program.cs",
                   "tests/enforcement-journal-path/Program.cs",
                   "tests/webview2-v4-lifecycle/Program.cs",
                   "tests/webview2-v42-storage-helper/Program.cs",
                   "tests/webview2-v42/storage-probe.test.cjs",
                   "tests/proxy-two-profile-auth/Program.cs",
                   "tests/webview2-v44b-auth-ipc/Program.cs",
                   "tests/webview2-v44b-auth-ipc/EVIDENCE.md",
                   "tests/proxy-gateway-loopback/Program.cs",
                   "tests/proxy-gateway-loopback/README.md",
                   "AegisBrowser.GatewayDev/README.md",
                   "docs/security/webview2-v44b2-functional-observations.md",
                   "docs/security/webview2-v44b2-native-build.md",
                   "docs/security/webview2-v44b2-ownership-journal.md",
                   "docs/security/webview2-v44b3-native-controller.md",
                   "docs/security/webview2-v44b3-native-fixture.md",
                   "docs/security/webview2-v44b3-journal-path.md",
                   "docs/security/webview2-v44b3-native-review.md",
                   "docs/security/webview2-v44b3-activation-request.md",
                   "docs/security/webview2-v44b3-two-profile-auth.md",
                   "docs/security/webview2-v44b3-storage-investigation.md",
                   "docs/security/webview2-v44b3-launcher-primitive.md",
                   "docs/security/webview2-v44b-network-enforcement.md",
                   "docs/security/webview2-v44b-wfp-native-research.md",
                   "docs/security/webview2-v44b-application-control-investigation.md"):
        target = app / "research" / source
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes((ROOT / source).read_bytes())
    native = ROOT / "artifacts/native-v44b2-review-20261201/WfpProcessSupervisor.exe"
    if digest(native) != "64069AD8626F1A6670D433D5B30D3ADF67E67BFB2F5BFD2F3E69DEC1989E660E":
        raise SystemExit("The reviewed native research executable has changed.")
    target = app / "research/native/WfpProcessSupervisor.exe"
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_bytes(native.read_bytes())
    native_inputs = (
        ("artifacts/v44b3-native-controller-20261202-r3/WfpV44b3Controller.exe", "WfpV44b3Controller.exe", "713319D77B07D920B346ED8457FBC4A76912C7CA2B9BD18BBD4BB37D5E55F327"),
        ("artifacts/v44b3-fixture-20261202-r3/WfpV44b3Fixture.exe", "WfpV44b3Fixture.exe", "1379B568523EA27F836CE8C9BDACFEC3277F793D45A19C5B2BD651A67BD750A5"),
        ("artifacts/v44b3-launcher-check-20261202-r3/WfpV44b3LauncherCheck.exe", "WfpV44b3LauncherCheck.exe", "09C8F41D5A39D4E66F6060FC3F44D4CADDDD46EB25A518E6AFB188CCE9080887"),
    )
    for source, name, expected in native_inputs:
        binary = ROOT / source
        if digest(binary) != expected:
            raise SystemExit("Reviewed native artifact changed: " + name)
        (app / "research/native" / name).write_bytes(binary.read_bytes())
    for source, name in (("docs/security/webview2-v44a2-credential-binding.md", "CREDENTIAL-BOUNDARY.md"),
                         ("docs/security/webview2-v44a3-proxy-health-observations.md", "DEVELOPMENT-STATUS.md")):
        with (app / name).open("xb") as target:
            target.write((ROOT / source).read_bytes())
    if sources() != before:
        raise SystemExit("Source changed during candidate assembly.")
    files = sorted(p for p in app.rglob("*") if p.is_file())
    for required in ("AegisBrowser.exe", "AegisBrowser.dll", "AegisBrowser.Core.dll", "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll", "WebView2Loader.dll"):
        if not (app / required).is_file():
            raise SystemExit("Missing application dependency: " + required)
    members = {p.relative_to(app).as_posix(): {"size": p.stat().st_size, "sha256": digest(p)} for p in files}
    manifest = {"format": "aegis-development-artifact-v1", "developmentOnly": True, "runtimeQualified": False,
                "head": head, "sdk": sdk, "sourceFiles": before, "files": members,
                "licenseSourceZipSha256": OLD_HASH}
    manifest_path = app / "ARTIFACT-MANIFEST.json"
    manifest_path.write_text(json.dumps(manifest, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    with zipfile.ZipFile(archive, "x", compression=zipfile.ZIP_DEFLATED, compresslevel=6, allowZip64=True) as z:
        for p in files + [manifest_path]:
            z.write(p, p.relative_to(app).as_posix())
    # Reopen the archive and independently validate every member against both
    # the manifest and the assembled candidate; duplicate/unsafe names fail.
    with zipfile.ZipFile(archive) as z:
        names = z.namelist()
        if len(names) != len(set(n.lower() for n in names)) or set(names) != set(members) | {"ARTIFACT-MANIFEST.json"}:
            raise SystemExit("Unexpected or duplicate archive members.")
        if z.read("ARTIFACT-MANIFEST.json") != manifest_path.read_bytes():
            raise SystemExit("Manifest differs from packaged copy.")
        for name, item in members.items():
            path = PurePosixPath(name)
            if path.is_absolute() or ".." in path.parts or "\\" in name:
                raise SystemExit("Unsafe archive path: " + name)
            data = z.read(name)
            if len(data) != item["size"] or hashlib.sha256(data).hexdigest().upper() != item["sha256"]:
                raise SystemExit("Archive member mismatch: " + name)
            if digest(app.joinpath(*path.parts)) != item["sha256"]:
                raise SystemExit("Candidate directory mismatch: " + name)
    if sources() != before:
        raise SystemExit("Source changed before final verification; candidate is not reproducible from current workspace.")
    print(json.dumps({"archive": str(archive), "bytes": archive.stat().st_size, "sha256": digest(archive),
                      "manifestSha256": digest(manifest_path), "executableSha256": digest(app / "AegisBrowser.exe"),
                      "members": len(members), "sourceFiles": len(before), "head": head}, indent=2))


if __name__ == "__main__":
    main()
