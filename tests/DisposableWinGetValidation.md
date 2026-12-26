# WI-015 disposable Windows validation plan

**Pending separate authorization. No real provider is wired into this build.** The Debug fixture cannot satisfy this gate. Do not run these checks on the workstation. A manually executed upgrade alone cannot validate SDKChecker.

## Before any changes

1. Obtain approval for a specific disposable VM, isolated test adapter build, approved source, exact package ID, architecture, scope, old and desired versions, installer privileges, network access and allowed setup changes. Keep production registration disabled. Stop if the adapter or independent ownership proof is missing.
2. Use a fresh Windows VM with no personal credentials, host mounts, shared clipboard, production data or project trees. Record Windows and WinGet versions, build revision, account privileges and source configuration. Snapshot before setup. Use only synthetic projects and a fresh database inside the VM.
3. Seed one approved older package through the approved manager in the VM. Retain the installation receipt and independently correlate registration, scope, executable path and file version. WinGet [list](https://learn.microsoft.com/en-us/windows/package-manager/winget/list) can include software installed by other means. Record an unrelated control installation. Snapshot this baseline for each case.

## Cases to run only after approval

- Compare the preview with independent evidence and [WinGet upgrade options](https://learn.microsoft.com/en-us/windows/package-manager/winget/upgrade). Require one exact ID, source, scope and pinned version. Check privilege warnings, synthetic project impact and manual alternatives. Reject fuzzy matches, unknown owners, changed versions and duplicate identities. Dismiss the preview and verify no process starts.
- Change one target attribute between review and execution in the VM. Check fresh validation blocks launch. Try refresh, double confirmation and another update while busy. Require a single operation. Test cancellation before launch, denied elevation and installer failure on separate resets. During installer cancellation account for detached children and possible changes. Never infer rollback. Check the actual state independently.
- Restore baseline and explicitly approve one real upgrade through the isolated adapter. Capture sanitized arguments, exit code, timestamps, prompts and a fresh inventory. Independently verify the expected version at the exact installation, its owner and scope, the unchanged control and unchanged synthetic project files. Compare the saved history and UI after restart. No saved approval or automatic retry.
- Exercise missing or stale post-install evidence and a successful process with a mismatched observation. Require an unverified result. Check cancellation and reboot-required handling. Inspect UI, SQLite and exported evidence for synthetic token, path and credential canaries in diagnostic streams. Keep raw installer logs inside the VM.

## Exit gate

Stop on unexpected prompts, scope changes, unverifiable ownership or sensitive output. Preserve sanitized pass/fail evidence per case, including independent before/after observations and limitations. Destroy the VM and snapshots. Attach evidence to WI-015 for owner review. Keep production disabled until the real end-to-end case passes, failures are resolved and enablement is separately authorized.
