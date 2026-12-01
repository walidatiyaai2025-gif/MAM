# MAM 0.12.19-p12.54 — Server Setup pre-upgrade manifest compatibility

## Production report (2026-12-01)
Server Setup stopped before replacing files with:
`setup-manifest.json does not contain this Server Setup exactly once.`

The previous version's protection engine compared the **current on-disk filename** of the downloaded EXE with the canonical `setup-manifest.json` artifact name. Windows browsers often append ` (1)` or similar when the same installer is downloaded again, causing a false failure even if bytes are unchanged. The report confirms the pre-upgrade guard stopped before copying release binaries.

## Correction
- Match the canonical artifact identity `DiwanMAM-Server-Setup-<release>-x64.exe` in the same-release manifest, **not the downloaded EXE basename**.
- Verify the manifest version, unique canonical Server Setup entry, actual installer SHA-256, and byte length.
- If provided, also verify the build commit identity.
- Continue to reject stale/wrong manifests, modified EXEs, duplicate canonical artifact entries, and mismatched file sizes.
- Run Windows PowerShell 5.1 functional acceptance for canonical name, browser-renamed file, and negative cases before building the setup.

## Upgrade
Use the official `DiwanMAM-Server-Setup-0.12.19-p12.54-x64.exe` on top of the existing installation. Keep `setup-manifest.json` from the **same release** in the same directory. Do not uninstall the previous release or disable pre-upgrade protection.

The setup must still create a protected safety copy, run SQL Server COPY_ONLY backup, perform RESTORE VERIFYONLY, and check service/health preservation before updating installed binaries. This release does not change SQL schema, source media, DPAPI storage, or runtime processing logic from p12.53.

## Validation
- Windows rename/tamper acceptance on the exact PR head;
- normal Setup and Upgrade CI contracts;
- Server Setup built from the merged and checked commit;
- real production upgrade and queue movement remain site acceptance and are not claimed by CI.
