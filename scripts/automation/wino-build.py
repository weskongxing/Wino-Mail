#!/usr/bin/env python3
"""Build the maintained Wino Mail fork from Linux. Python 3.10+, Git."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import io
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
import xml.etree.ElementTree as ET
import zipfile

FORK = "weskongxing/Wino-Mail"
UPSTREAM = "https://github.com/bkaankose/Wino-Mail.git"
ORIGIN = f"https://github.com/{FORK}.git"
API = f"https://api.github.com/repos/{FORK}"
WORKFLOW = "build-windows-msix.yml"
ARTIFACT = "Wino-Mail-windows-x64"
PACKAGE = "58272BurakKSE.WinoMailPreview"
PUBLISHER = "CN=51FBDAF3-E212-4149-89A2-A2636B3BC911"
VM = "src/Wino.Mail.ViewModels/AccountManagementViewModel.cs"
BASE = "src/Wino.Mail.ViewModels/Common/AccountManagementPageViewModelBase.cs"
PATCH = Path(__file__).with_name("unlimited-accounts.patch").resolve()


def git(repo, *args, check=True, token=None):
    env = {**os.environ, "GIT_TERMINAL_PROMPT": "0"}
    if token:
        import base64
        auth = base64.b64encode(f"x-access-token:{token}".encode()).decode()
        env.update(GIT_CONFIG_COUNT="1", GIT_CONFIG_KEY_0=f"http.{ORIGIN}.extraHeader",
                   GIT_CONFIG_VALUE_0=f"Authorization: Basic {auth}")
    proc = subprocess.run(["git", "-C", str(repo), *args], capture_output=True,
                          text=True, encoding="utf-8", errors="replace", env=env)
    if check and proc.returncode:
        raise RuntimeError(f"git {args[0]} failed:\n{proc.stdout}{proc.stderr}".rstrip())
    return proc


def check_patch(repo):
    # Reverse applicability checks the full change, including both command paths
    # and the state feeding the upgrade UI. Additional searches catch reintroduced gates.
    git(repo, "apply", "--reverse", "--check", str(PATCH))
    for path in (VM, BASE):
        text = (repo / path).read_text(encoding="utf-8-sig")
        if re.search(r"IsFreeAccountLimitEnforced|if\s*\(\s*IsAccountCreationBlocked\b"
                     r"|IsAccountCreationBlocked\s*=", text):
            raise RuntimeError(f"An account creation gate remains in {path}")


def prepare(repo, ref):
    print("Fetching fork and upstream...", flush=True)
    git(repo, "init", "--quiet")
    # Register the promisor explicitly since fetch is performed into an empty repo.
    git(repo, "remote", "add", "origin", ORIGIN)
    git(repo, "config", "remote.origin.promisor", "true")
    git(repo, "config", "remote.origin.partialclonefilter", "blob:none")
    git(repo, "config", "user.name", "Wino Mail build automation")
    git(repo, "config", "user.email", "wino-build@users.noreply.github.com")
    git(repo, "fetch", "--quiet", "--filter=blob:none", "--no-tags", "origin",
        "refs/heads/main:refs/remotes/origin/main")
    git(repo, "remote", "add", "upstream", UPSTREAM)
    git(repo, "config", "remote.upstream.promisor", "true")
    git(repo, "config", "remote.upstream.partialclonefilter", "blob:none")
    git(repo, "fetch", "--quiet", "--filter=blob:none", "--no-tags", "upstream", ref)
    upstream = git(repo, "rev-parse", "FETCH_HEAD^{commit}").stdout.strip()
    base = git(repo, "rev-parse", "origin/main").stdout.strip()
    branch = f"build/wino-{upstream[:12]}-{base[:12]}"
    git(repo, "sparse-checkout", "set", "--no-cone", "--", f"/{VM}", f"/{BASE}")
    git(repo, "switch", "--quiet", "--detach", base)
    print(f"Upstream {upstream}\nFork base {base}\nCandidate {branch}", flush=True)

    git(repo, "merge", "--no-edit", upstream)
    if git(repo, "apply", "--reverse", "--check", str(PATCH), check=False).returncode:
        git(repo, "apply", "--check", str(PATCH))
        git(repo, "apply", "--index", str(PATCH))
        git(repo, "commit", "--quiet", "-m", "Allow adding and importing mail accounts without a local limit")
    check_patch(repo)
    git(repo, "cat-file", "-e", f"HEAD:.github/workflows/{WORKFLOW}")
    print("Account limit patch and workflow verified.", flush=True)
    return branch


def publish_candidate(repo, branch, token):
    existing = git(repo, "ls-remote", "--heads", "origin", f"refs/heads/{branch}").stdout.split()
    if existing:
        git(repo, "fetch", "--quiet", "--filter=blob:none", "--no-tags", "origin", branch)
        git(repo, "diff", "--exit-code", "HEAD", "FETCH_HEAD", "--")
        return existing[0]
    git(repo, "push", "origin", f"HEAD:refs/heads/{branch}", token=token)
    return git(repo, "rev-parse", "HEAD").stdout.strip()


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def github(token, path, payload=None, redirect=False):
    url = API + path
    headers = {"Authorization": f"Bearer {token}", "Accept": "application/vnd.github+json",
               "X-GitHub-Api-Version": "2022-11-28"}
    data = None if payload is None else json.dumps(payload).encode()
    if data:
        headers["Content-Type"] = "application/json"
    req = urllib.request.Request(url, data=data, headers=headers)
    try:
        with urllib.request.build_opener(NoRedirect()).open(req, timeout=30) as response:
            raw = response.read()
            return json.loads(raw) if raw else None
    except urllib.error.HTTPError as error:
        if redirect and error.code in (301, 302, 303, 307, 308):
            return error.headers["Location"]
        body = error.read(1200).decode("utf-8", errors="replace")
        raise RuntimeError(f"GitHub {req.get_method()} {path}: HTTP {error.code}: {body}") from None


def wait_for_run(token, branch, sha, deadline, rebuild):
    route = f"/actions/workflows/{WORKFLOW}"
    query = urllib.parse.urlencode({"branch": branch, "head_sha": sha, "per_page": 50})

    def runs():
        return github(token, f"{route}/runs?{query}")["workflow_runs"]

    if not rebuild:
        for run in runs():
            if run["conclusion"] == "success":
                artifacts = github(token, f"/actions/runs/{run['id']}/artifacts")["artifacts"]
                if any(a["name"] == ARTIFACT and not a["expired"] for a in artifacts):
                    return run

    request_id = uuid.uuid4().hex
    result = github(token, f"{route}/dispatches", {
        "ref": branch, "inputs": {"request_id": request_id, "expected_sha": sha},
    })
    run_id = (result or {}).get("workflow_run_id")
    while time.monotonic() < deadline:
        if run_id:
            run = github(token, f"/actions/runs/{run_id}")
        else:
            run = next((r for r in runs() if r["display_title"] == f"Wino Mail Windows x64 {request_id}"), None)
            if not run:
                time.sleep(10)
                continue
            run_id = run["id"]
        if run["head_sha"] != sha:
            raise RuntimeError(f"GitHub built an unexpected commit: {run['html_url']}")
        if run["status"] == "completed":
            if run["conclusion"] != "success":
                raise RuntimeError(f"Windows build {run['conclusion']}: {run['html_url']}")
            return run
        if "last_reported" not in locals() or last_reported != run["status"]:
            print(f"Build {run['status']}: {run['html_url']}", flush=True)
            last_reported = run["status"]
        time.sleep(15)
    raise RuntimeError(f"Timed out waiting for GitHub Actions ({run_id or request_id})")


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def download(token, artifact, target):
    digest = artifact["digest"]
    if not re.fullmatch(r"sha256:[0-9a-f]{64}", digest or ""):
        raise RuntimeError("Missing GitHub artifact SHA-256 digest")
    url = github(token, f"/actions/artifacts/{artifact['id']}/zip", redirect=True)
    if urllib.parse.urlsplit(url).scheme != "https":
        raise RuntimeError("GitHub did not return an HTTPS download URL")
    size = artifact["size_in_bytes"]
    chunk = 8 * 1024 * 1024

    def part(start):
        end = min(start + chunk, size) - 1
        file = target.with_name(f"part-{start}")
        for attempt in range(3):
            try:
                req = urllib.request.Request(url, headers={"Range": f"bytes={start}-{end}"})
                with urllib.request.urlopen(req, timeout=40) as response, file.open("wb") as dest:
                    if response.status != 206 or response.headers["Content-Range"] != f"bytes {start}-{end}/{size}":
                        raise RuntimeError("Unexpected artifact byte range")
                    shutil.copyfileobj(response, dest, length=256 * 1024)
                if file.stat().st_size != end - start + 1:
                    raise RuntimeError("Incomplete artifact byte range")
                return file
            except (OSError, RuntimeError):
                if attempt == 2:
                    raise
                time.sleep(attempt + 1)

    with ThreadPoolExecutor(max_workers=6) as pool:
        parts = list(pool.map(part, range(0, size, chunk)))
    with target.open("wb") as joined:
        for file in parts:
            with file.open("rb") as source:
                shutil.copyfileobj(source, joined)
            file.unlink()
    if sha256(target) != digest.split(":", 1)[1]:
        raise RuntimeError("GitHub artifact checksum mismatch")
    print(f"Actions artifact verified: {digest}", flush=True)


def read_identity(archive, path):
    manifest = ET.fromstring(archive.read(path))
    identity = manifest.find("{*}Identity")
    if identity is None or identity.get("Name") != PACKAGE or identity.get("Publisher") != PUBLISHER:
        raise RuntimeError(f"Unexpected MSIX identity in {path}")
    return manifest, identity


def verify_and_export(archive_path, output):
    with zipfile.ZipFile(archive_path) as archive:
        candidates = [name for name in archive.namelist() if re.fullmatch(
            r"Wino\.Mail\.WinUI_\d+\.\d+\.\d+\.\d+_x64\.msix", name)]
        if len(candidates) != 1:
            raise RuntimeError("Expected one Windows x64 MSIX")
        msix = candidates[0]
        bundle = msix + "bundle"
        main_bytes = archive.read(msix)
        bundle_bytes = archive.read(bundle)
        with zipfile.ZipFile(io.BytesIO(main_bytes)) as main:
            manifest, identity = read_identity(main, "AppxManifest.xml")
            version = identity.get("Version")
            if (identity.get("ProcessorArchitecture") != "x64"
                    or msix != f"Wino.Mail.WinUI_{version}_x64.msix"
                    or manifest.findtext("{*}Properties/{*}DisplayName") != "Wino Mail"):
                raise RuntimeError("Standalone MSIX metadata mismatch")
        with zipfile.ZipFile(io.BytesIO(bundle_bytes)) as wrapped:
            manifest, identity = read_identity(wrapped, "AppxMetadata/AppxBundleManifest.xml")
            inner = [p for p in manifest.findall("{*}Packages/{*}Package")
                     if p.get("Type") == "application" and p.get("Architecture") == "x64"]
            if identity.get("Version") != version or len(inner) != 1:
                raise RuntimeError("Bundle version or x64 payload mismatch")
            if wrapped.read(inner[0].get("FileName")) != main_bytes:
                raise RuntimeError("Bundle does not contain the standalone MSIX payload")
        output.mkdir(parents=True, exist_ok=True)
        for name, data in ((msix, main_bytes), (bundle, bundle_bytes)):
            (output / name).write_bytes(data)
        for entry in archive.infolist():
            path = PurePosixPath(entry.filename)
            if (len(path.parts) == 2 and path.parts[0] == "Dependencies"
                    and re.fullmatch(r"[\w.-]+\.(appx|msix|appxbundle|msixbundle)", path.name)):
                dest = output / "Dependencies" / path.name
                dest.parent.mkdir(exist_ok=True)
                dest.write_bytes(archive.read(entry))
        return msix, bundle


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ref", default="refs/heads/main", help="Upstream branch, tag or full SHA")
    parser.add_argument("--dry-run", action="store_true", help="Resolve and validate without pushing or starting Actions")
    parser.add_argument("--rebuild", action="store_true", help="Trigger a fresh build instead of reusing an existing run")
    parser.add_argument("--output", type=Path, default=Path("wino-artifacts"))
    parser.add_argument("--timeout", type=int, default=75, help="Minutes to wait for Actions")
    args = parser.parse_args()
    if args.timeout < 1 or args.ref.startswith("-"):
        parser.error("Use a positive timeout and a valid upstream ref")
    token = os.environ.get("WINO_GITHUB_TOKEN")
    if not args.dry_run and not token:
        parser.error("Set WINO_GITHUB_TOKEN for pushing and running GitHub Actions")

    with tempfile.TemporaryDirectory(prefix="wino-sync-") as temp:
        work = Path(temp)
        branch = prepare(work, args.ref)
        if args.dry_run:
            print("Dry run completed. Nothing was pushed or built.")
            return
        sha = publish_candidate(work, branch, token)
        run = wait_for_run(token, branch, sha, time.monotonic() + args.timeout * 60, args.rebuild)
        artifacts = github(token, f"/actions/runs/{run['id']}/artifacts")["artifacts"]
        matches = [a for a in artifacts if a["name"] == ARTIFACT and not a["expired"]]
        if len(matches) != 1:
            raise RuntimeError(f"Expected one active {ARTIFACT} artifact: {run['html_url']}")
        zip_path = work / "artifact.zip"
        download(token, matches[0], zip_path)
        output = args.output.resolve() / str(run["id"])
        msix, bundle = verify_and_export(zip_path, output)
        print(f"Build: {run['html_url']}\nCandidate commit: {sha}")
        for filename in (msix, bundle):
            path = output / filename
            print(f"{sha256(path)}  {path}")


if __name__ == "__main__":
    try:
        main()
    except (RuntimeError, OSError, KeyError, ValueError, ET.ParseError, zipfile.BadZipFile) as error:
        sys.exit(f"Error: {error}")
