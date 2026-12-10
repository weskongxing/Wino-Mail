# Linux build driver

Requires Git and Python 3.10 or newer. Run from a checkout of `weskongxing/Wino-Mail`:

```sh
python3 scripts/automation/wino-build.py --dry-run
```

Set `WINO_GITHUB_TOKEN` through the server's secret configuration before a real run. Use a token restricted to this fork with Contents and Actions write access. If upstream introduces changes under `.github/workflows`, GitHub can also require workflow write access to push those changes. Keep the token outside the checkout.

```sh
python3 scripts/automation/wino-build.py --output ./wino-artifacts
```

The driver merges the requested upstream commit into the current fork main snapshot and checks the account-limit patch. It creates a candidate branch for that upstream and fork revision, then invokes the Windows Release workflow for the exact candidate SHA. An existing successful run with an active artifact is reused. Files are saved under the output directory in a subdirectory named for the Actions run ID. If upstream has changed the account-management code incompatibly, review the merge or patch before retrying.

- `--ref refs/tags/<tag>` merges another upstream ref into the current fork snapshot.
- `--rebuild` starts a new build for an existing candidate.
- `--timeout 75` sets the Actions wait limit in minutes.
- The artifact ZIP is verified against the GitHub SHA-256 digest. The standalone MSIX and Bundle are checked for the original identity and matching x64 payloads.
- The Bundle is the package format used for the tested in-place update. Both packages are unsigned. Sign the required package on Windows with the existing local certificate.
